using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Mirror;
using UnityEngine;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Questing;
using DaggerfallWorkshop.Game.Serialization;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    // Quest sync, stage 1: when a player accepts a quest from a giver, every other player is asked whether
    // they want it too. Yes = the SAME quest (same UID, same random people, places, items, foes) is added to
    // their quest machine, in its state at acceptance.
    //
    // Sent as normal save data (Quest.QuestSaveData_v1), gzipped and chunked to fit the transport's
    // message limit. Network hop lives in CoopWorldState.
    public static class CoopQuestSync
    {
        // Well under the transport's 16KB message limit
        const int ChunkSize = 8000;
        const int MaxChunks = 256;

        class Incoming
        {
            public byte[][] chunks;
            public int received;
        }

        static int nextTransferId;
        static readonly Dictionary<string, Incoming> incoming = new Dictionary<string, Incoming>();

        // Accepting player's game, right after the quest starts.
        public static void ShareAcceptedQuest(Quest quest)
        {
            if (quest == null || CoopWorldState.Instance == null || !NetworkClient.isConnected || NetworkClient.localPlayer == null)
                return;

            try
            {
                string json = SaveLoadManager.Serialize(typeof(Quest.QuestSaveData_v1), quest.GetSaveData(), false);
                byte[] packed = Compress(json);

                int count = Mathf.Max(1, (packed.Length + ChunkSize - 1) / ChunkSize);
                if (count > MaxChunks)
                {
                    Debug.LogWarning($"[CoopQuestSync] Quest '{quest.QuestName}' is too large to share ({packed.Length} bytes).");
                    return;
                }

                uint senderNetId = NetworkClient.localPlayer.netId;
                string senderName = GameManager.Instance.PlayerEntity.Name ?? "";
                int transferId = nextTransferId++;

                for (int i = 0; i < count; i++)
                {
                    int start = i * ChunkSize;
                    byte[] chunk = new byte[Mathf.Min(ChunkSize, packed.Length - start)];
                    Buffer.BlockCopy(packed, start, chunk, 0, chunk.Length);
                    CoopWorldState.Instance.CmdQuestOfferChunk(senderNetId, senderName, transferId, i, count, chunk);
                }

                Debug.Log($"[CoopQuestSync] Shared quest '{quest.QuestName}' (UID {quest.UID}) with the other players: {json.Length} chars, {packed.Length} bytes, {count} chunk(s).");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[CoopQuestSync] Could not share quest '{quest.QuestName}': {ex}");
            }
        }

        // Every client, per chunk of a quest another player accepted.
        public static void ReceiveChunk(uint senderNetId, string senderName, int transferId, int index, int count, byte[] data)
        {
            if (NetworkClient.localPlayer == null || NetworkClient.localPlayer.netId == senderNetId)
                return;
            if (count < 1 || count > MaxChunks || index < 0 || index >= count || data == null)
                return;

            string key = senderNetId + ":" + transferId;
            Incoming transfer;
            if (!incoming.TryGetValue(key, out transfer) || transfer.chunks.Length != count)
            {
                transfer = new Incoming { chunks = new byte[count][] };
                incoming[key] = transfer;
            }

            if (transfer.chunks[index] == null)
                transfer.received++;
            transfer.chunks[index] = data;

            if (transfer.received < count)
                return;

            incoming.Remove(key);

            try
            {
                int total = 0;
                for (int i = 0; i < count; i++)
                    total += transfer.chunks[i].Length;

                byte[] packed = new byte[total];
                int offset = 0;
                for (int i = 0; i < count; i++)
                {
                    Buffer.BlockCopy(transfer.chunks[i], 0, packed, offset, transfer.chunks[i].Length);
                    offset += transfer.chunks[i].Length;
                }

                string json = Decompress(packed);
                var questData = (Quest.QuestSaveData_v1)SaveLoadManager.Deserialize(typeof(Quest.QuestSaveData_v1), json);
                PromptToJoin(senderName, questData);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[CoopQuestSync] Could not read a quest shared by '{senderName}': {ex}");
            }
        }

        static void PromptToJoin(string senderName, Quest.QuestSaveData_v1 questData)
        {
            if (QuestMachine.Instance.GetQuest(questData.uid) != null || CoopFamiliar.Active)
                return;

            string who = string.IsNullOrEmpty(senderName) ? "ANOTHER PLAYER" : senderName.ToUpper();
            string text = who + " HAS ACCEPTED A QUEST: " + GetDisplayName(questData).ToUpper() + ". TAKE IT ON TOO?";

            var uiManager = DaggerfallUI.UIManager;
            var messageBox = new DaggerfallMessageBox(uiManager, DaggerfallMessageBox.CommonMessageBoxButtons.YesNo, text, uiManager.TopWindow);
            messageBox.OnButtonClick += (sender, button) =>
            {
                sender.CloseWindow();
                if (button == DaggerfallMessageBox.MessageBoxButtons.Yes)
                    Join(questData);
            };
            messageBox.Show();
        }

        static void Join(Quest.QuestSaveData_v1 questData)
        {
            try
            {
                Quest quest = QuestMachine.Instance.AddSharedQuest(questData);
                if (quest == null)
                {
                    // Quest UIDs come from per-game counters, so two different quests can share one
                    DaggerfallUI.AddHUDText("Could not join that quest - it clashes with one you already have.");
                    Debug.LogWarning($"[CoopQuestSync] Quest UID {questData.uid} ('{questData.questName}') already exists locally, not joining.");
                    return;
                }

                DaggerfallUI.AddHUDText("Quest added to your journal.");
                Debug.Log($"[CoopQuestSync] Joined shared quest '{questData.questName}' (UID {questData.uid}).");
            }
            catch (Exception ex)
            {
                DaggerfallUI.AddHUDText("Could not join that quest.");
                Debug.LogError($"[CoopQuestSync] Could not join shared quest '{questData.questName}': {ex}");
            }
        }

        // ------------------------------------------------------------------
        // Stage 2: shared progress
        // ------------------------------------------------------------------
        //
        // Players holding the same quest (same UID, from sharing above) each run it in their own game. Kept in
        // step by mirroring: when a task becomes set in one game (giver clicked, target killed, item handed
        // over), the same task is set in the others. Each game then runs that task's actions itself:
        // everyone gets the journal entry, reward and ending.
        //
        // Only SET tasks are passed on (clears come from the quest's own actions, which every game runs).
        // Excluded: tasks each game computes itself - "when" triggers (derived from other tasks) and tasks a
        // "pc at" action toggles by that player's position.

        const float TaskPollInterval = 0.5f;

        // Task set more than this many times in the window = flip-flopping between games; stop syncing it.
        const int FlapLimit = 6;
        const float FlapWindow = 20f;

        class TaskTrack
        {
            public bool Set;
            public int Reports;
            public float WindowStart;
            public bool Muted;
        }

        static readonly Dictionary<ulong, Dictionary<string, TaskTrack>> knownTasks = new Dictionary<ulong, Dictionary<string, TaskTrack>>();
        static readonly List<ulong> scratchQuests = new List<ulong>();
        static float nextTaskPoll;

        static bool InSession
        {
            get { return CoopWorldState.Instance != null && NetworkClient.isConnected && NetworkClient.localPlayer != null; }
        }

        // Every frame (from CoopEnemySync)
        public static void ClientTick()
        {
            if (!InSession || QuestMachine.Instance == null)
            {
                knownTasks.Clear();
                return;
            }

            if (Time.unscaledTime < nextTaskPoll)
                return;
            nextTaskPoll = Time.unscaledTime + TaskPollInterval;

            ulong[] active = QuestMachine.Instance.GetAllActiveQuests();

            foreach (ulong uid in active)
            {
                Quest quest = QuestMachine.Instance.GetQuest(uid);
                if (quest == null || QuestMachine.IsProtectedQuest(quest))
                    continue;

                Quest.TaskState[] states = quest.GetTaskStates();

                // First sight of this quest: record its state
                Dictionary<string, TaskTrack> known;
                if (!knownTasks.TryGetValue(uid, out known))
                {
                    known = new Dictionary<string, TaskTrack>();
                    foreach (Quest.TaskState state in states)
                        known[state.symbol.Name] = new TaskTrack { Set = state.set };
                    knownTasks.Add(uid, known);
                    continue;
                }

                List<string> newlySet = null;
                foreach (Quest.TaskState state in states)
                {
                    string name = state.symbol.Name;
                    TaskTrack track;
                    if (!known.TryGetValue(name, out track))
                    {
                        track = new TaskTrack();
                        known.Add(name, track);
                    }

                    bool wasSet = track.Set;
                    track.Set = state.set;
                    if (!state.set || wasSet || track.Muted || !IsSharedTask(quest, state))
                        continue;

                    if (Time.unscaledTime > track.WindowStart + FlapWindow)
                    {
                        track.WindowStart = Time.unscaledTime;
                        track.Reports = 0;
                    }
                    if (++track.Reports > FlapLimit)
                    {
                        track.Muted = true;
                        Debug.LogWarning($"[CoopQuestSync] Task '{name}' of quest '{quest.QuestName}' keeps being set again; no longer sharing it.");
                        continue;
                    }

                    if (newlySet == null)
                        newlySet = new List<string>();
                    newlySet.Add(state.symbol.Original);
                }

                if (newlySet != null)
                    SendTasks(quest, newlySet);
            }

            // Forget finished quests
            scratchQuests.Clear();
            foreach (ulong uid in knownTasks.Keys)
            {
                if (System.Array.IndexOf(active, uid) < 0)
                    scratchQuests.Add(uid);
            }
            foreach (ulong uid in scratchQuests)
                knownTasks.Remove(uid);
        }

        static bool IsSharedTask(Quest quest, Quest.TaskState state)
        {
            if (state.type != Task.TaskType.Standard && state.type != Task.TaskType.Variable)
                return false;

            if (DaggerfallWorkshop.Game.Questing.Actions.PcAt.CoopLocationDrivenTasks.Contains(quest.UID + ":" + state.symbol.Name))
                return false;

            Task task = quest.GetTask(state.symbol);
            if (task == null)
                return false;

            foreach (IQuestAction action in task.Actions)
            {
                if (action.IsAlwaysOnTriggerCondition)
                    return false;
            }
            return true;
        }

        static void SendTasks(Quest quest, List<string> taskNames)
        {
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(quest.UID);
            w.Write(quest.QuestName ?? "");
            w.Write(taskNames.Count);
            foreach (string name in taskNames)
                w.Write(name);
            CoopEnemyNet.SendToServer(EnemyMsg.QuestTasks, ms);

            Debug.Log($"[CoopQuestSync] Quest '{quest.QuestName}' (UID {quest.UID}): told the others about {string.Join(", ", taskNames.ToArray())}.");
        }

        // Host relay: tasks of a quest that became set in another game
        public static void ClientOnTasks(BinaryReader r)
        {
            uint sender = r.ReadUInt32();
            ulong uid = r.ReadUInt64();
            string questName = r.ReadString();
            int count = r.ReadInt32();

            if (sender == CoopEnemyNet.LocalNetId || QuestMachine.Instance == null)
                return;

            // Only for a player holding that exact quest (name checked too: unrelated quests in different games
            // can share a UID)
            Quest quest = QuestMachine.Instance.GetQuest(uid);
            if (quest == null || quest.QuestComplete || quest.QuestName != questName)
                return;

            Dictionary<string, TaskTrack> known;
            knownTasks.TryGetValue(uid, out known);

            for (int i = 0; i < count; i++)
            {
                Symbol symbol = new Symbol(r.ReadString());
                Task task = quest.GetTask(symbol);
                if (task == null || task.IsTriggered)
                    continue;

                task.Start();

                // Now ours too; don't echo it back
                TaskTrack track;
                if (known != null && known.TryGetValue(symbol.Name, out track))
                    track.Set = true;

                Debug.Log($"[CoopQuestSync] Quest '{quest.QuestName}' (UID {uid}): task '{symbol.Name}' set by another player.");
            }
        }

        static string GetDisplayName(Quest.QuestSaveData_v1 questData)
        {
            if (!string.IsNullOrEmpty(questData.displayName))
                return questData.displayName;

            string localized = QuestMachine.Instance.GetLocalizedQuestDisplayName(questData.questName);
            return string.IsNullOrEmpty(localized) ? questData.questName : localized;
        }

        public static byte[] Compress(string text)
        {
            byte[] raw = Encoding.UTF8.GetBytes(text);
            using (var output = new MemoryStream())
            {
                using (var gzip = new GZipStream(output, CompressionMode.Compress))
                    gzip.Write(raw, 0, raw.Length);
                return output.ToArray();
            }
        }

        public static string Decompress(byte[] packed)
        {
            using (var input = new MemoryStream(packed))
            using (var gzip = new GZipStream(input, CompressionMode.Decompress))
            using (var output = new MemoryStream())
            {
                gzip.CopyTo(output);
                return Encoding.UTF8.GetString(output.ToArray());
            }
        }
    }
}
