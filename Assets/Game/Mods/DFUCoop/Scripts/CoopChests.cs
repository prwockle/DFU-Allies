using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Mirror;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Items;
using DaggerfallWorkshop.Game.Questing;
using DaggerfallWorkshop.Game.Serialization;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    // Locked Loot Containers: same chests for every player in a dungeon.
    //
    // Alone, the mod rolls chests (which piles, material, contents) per game, and opening one makes a
    // container only that game knows. Mod files untouched; three hooks from outside:
    //
    //  - Its "add chests" step on dungeon entry is held back (PlayerEnterExit.CoopDungeonHandlerFilter).
    //    First player in runs it and reports the chests; later players rebuild them via the mod's own
    //    save-restore routines.
    //  - Bash/pick damage is shared; opened, smashed or disintegrated chests become the same opened
    //    chest everywhere, with the same contents.
    //  - Opened chest contents sync like any container (CoopShopSync): the opened chest gets the
    //    locked chest's LoadID in every game.
    //
    // Host keeps each dungeon's chests for late arrivals. Inspection knowledge stays per player.
    public static class CoopChests
    {
        // First byte of every message (EnemyMsg.ChestClient / ChestHost), then the area key
        const byte SubEnter = 1;        // client -> host: in this dungeon
        const byte SubSeed = 2;         // host -> client: first here, make chests; client -> host: here they are
        const byte SubWait = 3;         // host -> client: someone else is making them, ask again
        const byte SubState = 4;        // host -> client: current chests
        const byte SubUpdate = 5;       // both ways: locked chest damage and lock state
        const byte SubOpened = 6;       // both ways: chest opened; the opened chest
        const byte SubGone = 7;         // both ways: chest destroyed, nothing left

        const byte StateClosed = 0;
        const byte StateOpen = 1;
        const byte StateGone = 2;

        const int VitalCount = 6;       // jammed, bashed, chest HP, lock HP, picks attempted, mechanism HP

        // Mod graphics: sprite archives and model IDs for closed, open full, open empty, smashed,
        // disintegrated (in that order)
        const int FirstSprite = 4733;
        const int FirstModel = 47330;
        const int KindFull = 1;
        const int KindEmpty = 2;

        class Rec
        {
            public ulong Id;
            public byte State;
            public byte[] Blob = new byte[0];       // packed JSON of the mod's chest record, closed or open
            public int[] Vitals = new int[VitalCount];

            public void Write(BinaryWriter w)
            {
                w.Write(Id);
                w.Write(State);
                CoopEnemyNet.WriteBytes(w, Blob);
                for (int i = 0; i < VitalCount; i++)
                    w.Write(Vitals[i]);
            }

            public static Rec Read(BinaryReader r)
            {
                Rec rec = new Rec();
                rec.Id = r.ReadUInt64();
                rec.State = r.ReadByte();
                rec.Blob = CoopEnemyNet.ReadBytes(r);
                for (int i = 0; i < VitalCount; i++)
                    rec.Vitals[i] = r.ReadInt32();
                return rec;
            }
        }

        // ------------------------------------------------------------------
        // Host
        // ------------------------------------------------------------------

        class Area
        {
            public bool Seeded;
            public uint Seeder;
            public float SeederSince;
            public readonly Dictionary<ulong, Rec> Chests = new Dictionary<ulong, Rec>();
        }

        static readonly Dictionary<string, Area> serverAreas = new Dictionary<string, Area>();

        public static void ServerClear()
        {
            serverAreas.Clear();
        }

        public static void ServerMessage(uint sender, BinaryReader r)
        {
            byte sub = r.ReadByte();
            string key = r.ReadString();
            if (string.IsNullOrEmpty(key))
                return;

            Area area;
            if (!serverAreas.TryGetValue(key, out area))
                serverAreas[key] = area = new Area();

            switch (sub)
            {
                case SubEnter:
                    if (area.Seeded)
                        ServerSendState(sender, key, area);
                    else if (area.Seeder != 0 && area.Seeder != sender && Time.unscaledTime - area.SeederSince < 30f)
                        ServerSend(sender, SubWait, key, 0, null);
                    else
                    {
                        area.Seeder = sender;
                        area.SeederSince = Time.unscaledTime;
                        ServerSend(sender, SubSeed, key, 0, null);
                    }
                    break;

                case SubSeed:
                {
                    // Someone else's chests exist: use those
                    if (area.Seeded)
                    {
                        ServerSendState(sender, key, area);
                        break;
                    }

                    int count = r.ReadInt32();
                    for (int i = 0; i < count; i++)
                    {
                        Rec rec = Rec.Read(r);
                        area.Chests[rec.Id] = rec;
                    }
                    area.Seeded = true;
                    area.Seeder = 0;
                    Debug.Log("[CoopChests] Dungeon " + key + ": " + count + " chests, as player " + sender + " found them.");
                    break;
                }

                case SubUpdate:
                {
                    Rec update = Rec.Read(r);
                    Rec rec;
                    if (!area.Chests.TryGetValue(update.Id, out rec) || rec.State != StateClosed)
                        break;
                    rec.Vitals = update.Vitals;
                    ServerSend(0, SubUpdate, key, sender, w => update.Write(w));
                    break;
                }

                case SubOpened:
                {
                    Rec opened = Rec.Read(r);
                    Rec rec;
                    if (area.Chests.TryGetValue(opened.Id, out rec) && rec.State != StateClosed)
                        break;      // two at once: first one wins
                    opened.State = StateOpen;
                    area.Chests[opened.Id] = opened;
                    ServerSend(0, SubOpened, key, sender, w => opened.Write(w));
                    break;
                }

                case SubGone:
                {
                    Rec gone = Rec.Read(r);
                    gone.State = StateGone;
                    gone.Blob = new byte[0];
                    area.Chests[gone.Id] = gone;
                    ServerSend(0, SubGone, key, sender, w => gone.Write(w));
                    break;
                }
            }
        }

        static void ServerSendState(uint target, string key, Area area)
        {
            ServerSend(target, SubState, key, 0, w =>
            {
                w.Write(area.Chests.Count);
                foreach (Rec rec in area.Chests.Values)
                    rec.Write(w);
            });
        }

        static void ServerSend(uint target, byte sub, string key, uint sender, Action<BinaryWriter> write)
        {
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(sub);
            w.Write(key);
            w.Write(sender);
            if (write != null)
                write(w);
            w.Flush();
            CoopEnemyNet.ServerSend(target, EnemyMsg.ChestHost, ms);
        }

        // ------------------------------------------------------------------
        // The mod, reached from outside
        // ------------------------------------------------------------------

        static bool hooked;
        static bool searched;
        static bool found;

        static Type chestType;              // LLCObject, the locked chest component
        static Type closedType, openType;   // mod's save records
        static PropertyInfo chestId;
        static PropertyInfo[] chestVitals;
        static PropertyInfo graphicType;
        static MethodInfo addClosed, addOpen;
        static FieldInfo openId, openPosition, openRotation, openArchive, openRecord, openItems;

        static readonly string[] vitalNames = { "IsLockJammed", "HasBeenBashed", "ChestCurrentHP", "LockCurrentHP", "PicksAttempted", "LockMechCurrentHP" };

        static void FindMod()
        {
            if (searched)
                return;
            searched = true;

            try
            {
                Type mainType = null, saveType = null;
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    mainType = assembly.GetType("LockedLootContainers.LockedLootContainersMain", false);
                    if (mainType == null)
                        continue;
                    chestType = assembly.GetType("LockedLootContainers.LLCObject", false);
                    closedType = assembly.GetType("LockedLootContainers.ClosedChestData", false);
                    openType = assembly.GetType("LockedLootContainers.OpenChestData", false);
                    saveType = assembly.GetType("LockedLootContainers.LLCSaveData", false);
                    break;
                }
                if (mainType == null)
                    return;

                const BindingFlags any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                bool complete = chestType != null && closedType != null && openType != null && saveType != null;
                if (complete)
                {
                    chestId = chestType.GetProperty("LoadID", any);
                    chestVitals = new PropertyInfo[VitalCount];
                    for (int i = 0; i < VitalCount; i++)
                    {
                        chestVitals[i] = chestType.GetProperty(vitalNames[i], any);
                        complete &= chestVitals[i] != null;
                    }
                    graphicType = mainType.GetProperty("ChestGraphicType", any);
                    addClosed = saveType.GetMethod("AddClosedChestToSceneFromSave", any);
                    addOpen = saveType.GetMethod("AddOpenChestToSceneFromSave", any);
                    openId = openType.GetField("loadID", any);
                    openPosition = openType.GetField("currentPosition", any);
                    openRotation = openType.GetField("currentRotation", any);
                    openArchive = openType.GetField("textureArchive", any);
                    openRecord = openType.GetField("textureRecord", any);
                    openItems = openType.GetField("items", any);
                    complete &= chestId != null && graphicType != null && addClosed != null && addOpen != null
                        && openId != null && openPosition != null && openRotation != null && openArchive != null && openRecord != null && openItems != null;
                }

                found = complete;
                Debug.Log("[CoopChests] Locked Loot Containers " + (found ? "found: its chests are shared." : "found, but not in a form this build knows: its chests stay each player's own."));
            }
            catch (Exception e)
            {
                found = false;
                Debug.LogWarning("[CoopChests] Locked Loot Containers: " + e.Message);
            }
        }

        static bool Connected
        {
            get { return CoopWorldState.Instance != null && NetworkClient.isConnected && NetworkClient.localPlayer != null; }
        }

        // ------------------------------------------------------------------
        // Every player
        // ------------------------------------------------------------------

        enum Phase
        {
            Off,        // not in a dungeon (or no mod)
            Waiting,    // arriving; will ask the host
            Asked,
            Seeding,    // first here: mod just made chests, about to report
            Baseline,   // took others' chests, about to record their state
            Synced,
            Alone,      // host never answered: chests are local only
        }

        static Phase phase = Phase.Off;
        static float phaseTime;
        static float retryAt;
        static float nextPoll;
        static float lastTransition = -100f;
        static string area = "";

        // Mod's listener and its call arguments, held back from arrival
        static Delegate heldHandler;
        static PlayerEnterExit.TransitionEventArgs heldArgs;

        class Closed
        {
            public Component Chest;
            public Vector3 Position;
            public int[] Vitals;
        }

        static readonly Dictionary<ulong, Closed> knownClosed = new Dictionary<ulong, Closed>();
        static readonly HashSet<ulong> knownOpen = new HashSet<ulong>();
        static readonly List<ulong> scratchIds = new List<ulong>();

        static void Hook()
        {
            if (hooked)
                return;
            hooked = true;

            PlayerEnterExit.CoopDungeonHandlerFilter = HoldBack;
            PlayerEnterExit.CoopListenerSeed = SeedFor;
            PlayerEnterExit.OnTransitionDungeonInterior += args => Arriving();
            PlayerEnterExit.OnTransitionInterior += args => Leave();
            PlayerEnterExit.OnTransitionExterior += args => Leave();
            PlayerEnterExit.OnTransitionDungeonExterior += args => Leave();
            SaveLoadManager.OnStartLoad += saveData => Leave();
            SaveLoadManager.OnLoad += saveData => { Leave(); lastTransition = Time.unscaledTime; };
        }

        // Per-mod arrival seed (see PlayerEnterExit.CoopListenerSeed): from the place and the mod being
        // called, so identical for every player entering
        static int SeedFor(Delegate listener, PlayerEnterExit.TransitionEventArgs args)
        {
            try
            {
                if (!Connected)
                    return 0;

                GameManager game = GameManager.Instance;
                string text = game.PlayerEnterExit.IsPlayerInsideBuilding
                    ? "B:" + game.PlayerGPS.CurrentMapID + ":" + game.PlayerEnterExit.BuildingDiscoveryData.buildingKey
                    : "D:" + game.PlayerGPS.CurrentMapID;
                MethodInfo method = listener.Method;
                text += "|" + (method.DeclaringType != null ? method.DeclaringType.FullName : "") + "." + method.Name;

                unchecked
                {
                    uint hash = 2166136261;
                    for (int i = 0; i < text.Length; i++)
                        hash = (hash ^ text[i]) * 16777619;
                    int seed = (int)hash;
                    return seed != 0 ? seed : 1;
                }
            }
            catch (Exception)
            {
                return 0;
            }
        }

        // Asked per listener on dungeon entry: ours to call later?
        static bool HoldBack(Delegate listener, PlayerEnterExit.TransitionEventArgs args)
        {
            // Whatever fails here, every other listener must still run
            try
            {
                return ShouldHoldBack(listener, args);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[CoopChests] " + e.Message);
                return false;
            }
        }

        static bool ShouldHoldBack(Delegate listener, PlayerEnterExit.TransitionEventArgs args)
        {
            MethodInfo method = listener.Method;
            if (method == null || method.Name != "AddChests_OnTransitionDungeonInterior"
                || method.DeclaringType == null || method.DeclaringType.Namespace != "LockedLootContainers")
                return false;

            // Alone, or loading a save (mod restores its own chests): run as normal
            if (!Connected || SaveLoadManager.Instance.LoadInProgress)
                return false;

            FindMod();
            if (!found)
                return false;

            heldHandler = listener;
            heldArgs = args;
            return true;
        }

        static void Arriving()
        {
            lastTransition = Time.unscaledTime;
            knownClosed.Clear();
            knownOpen.Clear();
            area = "";
            phase = Connected ? Phase.Waiting : Phase.Off;
            phaseTime = Time.unscaledTime;
            retryAt = 0f;
        }

        static void Leave()
        {
            heldHandler = null;
            heldArgs = null;
            knownClosed.Clear();
            knownOpen.Clear();
            area = "";
            phase = Phase.Off;
        }

        public static void ClientReset()
        {
            Leave();
        }

        // Run the mod's step now
        static void RunHeld()
        {
            Delegate handler = heldHandler;
            PlayerEnterExit.TransitionEventArgs args = heldArgs;
            heldHandler = null;
            heldArgs = null;
            if (handler == null)
                return;

            try
            {
                ((PlayerEnterExit.OnTransitionDungeonInteriorEventHandler)handler)(args);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[CoopChests] The mod failed making its chests: " + e);
            }
        }

        // Opened chest with the same LoadID in every game? (Asked by CoopShopSync, which then shares contents.)
        public static bool IsSharedOpenChest(DaggerfallLoot loot)
        {
            return loot != null && knownOpen.Count > 0 && IsOpenChest(loot) && knownOpen.Contains(loot.LoadID);
        }

        // The mod's own test for its opened chests
        static bool IsOpenChest(DaggerfallLoot loot)
        {
            return loot.ContainerType == LootContainerTypes.Nothing && loot.ContainerImage == InventoryContainerImages.Chest
                && !loot.customDrop && loot.LoadID != 0;
        }

        // Every frame (from CoopEnemySync)
        public static void ClientTick()
        {
            Hook();

            if (!Connected)
            {
                // Session ended with chests still held back: let the mod make them
                if (heldHandler != null)
                    RunHeld();
                if (phase != Phase.Off)
                    Leave();
                return;
            }

            string key = CoopEnemySync.ComputeAreaKey();
            bool inDungeon = CoopEnemySync.IsDungeonKey(key);
            float now = Time.unscaledTime;

            if (phase == Phase.Off)
            {
                // In a dungeon without an observed arrival (e.g. after a load)
                if (!inDungeon)
                    return;
                FindMod();
                if (!found)
                    return;
                phase = Phase.Waiting;
                phaseTime = now;
            }

            if (!inDungeon)
            {
                // Still arriving is fine; anything else = left
                if (phase != Phase.Waiting)
                    Leave();
                else if (now - phaseTime > 30f)
                    RunHeldAlone();
                return;
            }

            try
            {
                switch (phase)
                {
                    case Phase.Waiting:
                        if (now - lastTransition < 1.5f || now < retryAt || !Settled())
                            break;
                        area = key;
                        Send(SubEnter, null);
                        phase = Phase.Asked;
                        phaseTime = now;
                        break;

                    case Phase.Asked:
                        // Generous: host may be mid long load
                        if (now - phaseTime > 45f)
                            RunHeldAlone();
                        break;

                    case Phase.Seeding:
                        if (now - phaseTime < 0.5f)
                            break;
                        SendSeed();
                        phase = Phase.Synced;
                        nextPoll = now + 0.5f;
                        break;

                    case Phase.Baseline:
                        if (now - phaseTime < 0.5f)
                            break;
                        TakeBaseline();
                        phase = Phase.Synced;
                        nextPoll = now + 0.5f;
                        break;

                    case Phase.Synced:
                        if (key != area)
                        {
                            Leave();    // different dungeon with no transition; restart
                            break;
                        }
                        if (now < nextPoll)
                            break;
                        nextPoll = now + 0.4f;
                        Poll();
                        break;
                }
            }
            catch (Exception e)
            {
                // Unrecognised mod build: stop touching its chests
                Debug.LogWarning("[CoopChests] Sharing chests stopped: " + e);
                RunHeld();
                found = false;
                phase = Phase.Off;
            }
        }

        static bool Settled()
        {
            return !SaveLoadManager.Instance.LoadInProgress
                && !GameManager.Instance.PlayerEnterExit.IsRespawning
                && GameManager.Instance.PlayerEnterExit.Dungeon != null;
        }

        // No host answer: local chests as if alone
        static void RunHeldAlone()
        {
            RunHeld();
            phase = Phase.Alone;
        }

        public static void ClientMessage(BinaryReader r)
        {
            byte sub = r.ReadByte();
            string key = r.ReadString();
            uint sender = r.ReadUInt32();
            if (!found || key != area || area.Length == 0 || phase == Phase.Off || phase == Phase.Alone)
                return;

            uint me = CoopEnemyNet.LocalNetId;
            try
            {
                switch (sub)
                {
                    case SubSeed:
                        if (phase != Phase.Asked)
                            break;
                        // First here: mod makes its chests now (unless a load restored them)
                        RunHeld();
                        phase = Phase.Seeding;
                        phaseTime = Time.unscaledTime;
                        break;

                    case SubWait:
                        if (phase != Phase.Asked)
                            break;
                        phase = Phase.Waiting;
                        retryAt = Time.unscaledTime + 1f;
                        break;

                    case SubState:
                    {
                        if (phase != Phase.Asked && phase != Phase.Seeding && phase != Phase.Synced)
                            break;

                        List<Rec> chests = new List<Rec>();
                        int count = r.ReadInt32();
                        for (int i = 0; i < count; i++)
                            chests.Add(Rec.Read(r));

                        Adopt(chests);
                        phase = Phase.Baseline;
                        phaseTime = Time.unscaledTime;
                        break;
                    }

                    case SubUpdate:
                    {
                        Rec update = Rec.Read(r);
                        if (sender == me || phase < Phase.Baseline)
                            break;

                        Component chest = FindClosed(update.Id);
                        if (chest == null)
                            break;
                        SetVitals(chest, update.Vitals);

                        Closed known;
                        if (knownClosed.TryGetValue(update.Id, out known))
                            known.Vitals = update.Vitals;
                        break;
                    }

                    case SubOpened:
                    {
                        Rec opened = Rec.Read(r);
                        if (sender == me || phase < Phase.Baseline)
                            break;

                        DestroyClosed(opened.Id);
                        knownClosed.Remove(opened.Id);
                        if (FindOpen(opened.Id) == null)
                            BuildOpen(opened);
                        knownOpen.Add(opened.Id);
                        break;
                    }

                    case SubGone:
                    {
                        Rec gone = Rec.Read(r);
                        if (sender == me || phase < Phase.Baseline)
                            break;
                        DestroyClosed(gone.Id);
                        knownClosed.Remove(gone.Id);
                        break;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[CoopChests] Could not handle message " + sub + ": " + e);
            }
        }

        // ------------------------------------------------------------------
        // First into a dungeon
        // ------------------------------------------------------------------

        static void SendSeed()
        {
            TakeBaseline();

            List<Rec> chests = new List<Rec>();
            foreach (KeyValuePair<ulong, Closed> closed in knownClosed)
            {
                Rec rec = new Rec { Id = closed.Key, State = StateClosed, Vitals = closed.Value.Vitals };
                rec.Blob = PackClosed(closed.Value.Chest);
                if (rec.Blob.Length > 0)
                    chests.Add(rec);
            }

            // Opened chests only exist already after loading a save inside the dungeon
            foreach (DaggerfallLoot loot in DaggerfallWorkshop.ActiveGameObjectDatabase.GetActiveLoot())
            {
                if (!IsOpenChest(loot) || knownClosed.ContainsKey(loot.LoadID))
                    continue;
                knownOpen.Add(loot.LoadID);
                chests.Add(new Rec { Id = loot.LoadID, State = StateOpen, Blob = PackOpen(loot) });
            }

            Send(SubSeed, w =>
            {
                w.Write(chests.Count);
                foreach (Rec rec in chests)
                    rec.Write(w);
            });
            closedRecords = null;
            Debug.Log("[CoopChests] First into " + area + ": shared " + chests.Count + " chests.");
        }

        // Mod's save record of a locked chest as packed JSON. Its save routine builds all records at once;
        // pick the wanted one.
        static IDictionary closedRecords;

        static byte[] PackClosed(Component chest)
        {
            if (closedRecords == null)
            {
                const BindingFlags any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                Type saveType = addClosed.DeclaringType;
                object saver = Activator.CreateInstance(saveType);
                object saved = saveType.GetMethod("GetSaveData", any).Invoke(saver, null);
                closedRecords = saveType.GetField("ClosedChests", any).GetValue(saved) as IDictionary;
                if (closedRecords == null)
                    return new byte[0];
            }

            object key = chestId.GetValue(chest, null);
            if (!closedRecords.Contains(key))
                return new byte[0];
            return CoopQuestSync.Compress(SaveLoadManager.Serialize(closedType, closedRecords[key], false));
        }

        static byte[] PackOpen(DaggerfallLoot loot)
        {
            object record = Activator.CreateInstance(openType);
            openId.SetValue(record, loot.LoadID);
            openPosition.SetValue(record, loot.transform.position);
            openRotation.SetValue(record, loot.transform.rotation);
            openArchive.SetValue(record, loot.TextureArchive);
            openRecord.SetValue(record, loot.TextureRecord);
            openItems.SetValue(record, loot.Items.SerializeItems());
            return CoopQuestSync.Compress(SaveLoadManager.Serialize(openType, record, false));
        }

        // ------------------------------------------------------------------
        // Arriving later
        // ------------------------------------------------------------------

        static void Adopt(List<Rec> chests)
        {
            // Mod never rolls its own here
            heldHandler = null;
            heldArgs = null;

            // Unless it already did (save loaded inside): remove those
            foreach (UnityEngine.Object each in UnityEngine.Object.FindObjectsOfType(chestType))
            {
                Component chest = each as Component;
                if (chest != null && (ulong)chestId.GetValue(chest, null) != 0)
                    UnityEngine.Object.Destroy(chest.gameObject);
            }
            HashSet<ulong> ids = new HashSet<ulong>();
            foreach (Rec rec in chests)
                ids.Add(rec.Id);
            foreach (DaggerfallLoot loot in DaggerfallWorkshop.ActiveGameObjectDatabase.GetActiveLoot())
            {
                if (IsOpenChest(loot) && (ids.Contains(loot.LoadID) || knownOpen.Contains(loot.LoadID)))
                    UnityEngine.Object.Destroy(loot.gameObject);
            }
            knownClosed.Clear();
            knownOpen.Clear();

            List<Vector3> spots = new List<Vector3>();
            int closedCount = 0, openCount = 0;
            foreach (Rec rec in chests)
            {
                if (rec.State == StateClosed && rec.Blob.Length > 0)
                {
                    object record = SaveLoadManager.Deserialize(closedType, CoopQuestSync.Decompress(rec.Blob));
                    addClosed.Invoke(null, new[] { record });
                    spots.Add((Vector3)closedType.GetField("currentPosition").GetValue(record));
                    closedCount++;
                }
                else if (rec.State == StateOpen && rec.Blob.Length > 0)
                {
                    DaggerfallLoot open = BuildOpen(rec);
                    if (open != null)
                        spots.Add(open.transform.position);
                    knownOpen.Add(rec.Id);
                    openCount++;
                }
            }

            // Damage done since first reported
            foreach (Rec rec in chests)
            {
                if (rec.State != StateClosed)
                    continue;
                Component chest = FindClosed(rec.Id);
                if (chest != null)
                    SetVitals(chest, rec.Vitals);
            }

            ClearSpots(spots);

            // Opened chest contents come from the host (CoopShopSync)
            if (openCount > 0)
                CoopShopSync.RequestAgain();

            Debug.Log("[CoopChests] " + area + ": took the others' chests, " + closedCount + " locked and " + openCount + " opened.");
        }

        // Where a chest is (or was) there's no treasure pile or stock chest model: the chest replaced it in
        // the game that made it.
        static void ClearSpots(List<Vector3> spots)
        {
            foreach (DaggerfallLoot loot in DaggerfallWorkshop.ActiveGameObjectDatabase.GetActiveLoot())
            {
                if (loot.ContainerType != LootContainerTypes.RandomTreasure || loot.ContainerImage != InventoryContainerImages.Chest)
                    continue;
                if (loot.GetComponent<DaggerfallAction>() != null || loot.GetComponent<QuestResourceBehaviour>() != null)
                    continue;
                if (NearAny(loot.transform.position, spots))
                    UnityEngine.Object.Destroy(loot.gameObject);
            }

            foreach (MeshFilter model in UnityEngine.Object.FindObjectsOfType<MeshFilter>())
            {
                if (model.sharedMesh == null || model.GetComponent(chestType) != null || model.GetComponent<DaggerfallLoot>() != null)
                    continue;

                // DFU names a model mesh by its ID (Unity adds " Instance" to copies)
                string name = model.sharedMesh.name;
                int space = name.IndexOf(' ');
                if (space > 0)
                    name = name.Substring(0, space);
                int id;
                if (!int.TryParse(name, out id) || id < 41811 || id > 41813)
                    continue;
                if (model.GetComponent<DaggerfallAction>() != null || model.GetComponent<QuestResourceBehaviour>() != null)
                    continue;

                if (NearAny(model.transform.position, spots))
                    UnityEngine.Object.Destroy(model.gameObject);
            }
        }

        static bool NearAny(Vector3 position, List<Vector3> spots)
        {
            foreach (Vector3 spot in spots)
            {
                if (Mathf.Abs(spot.x - position.x) <= 0.3f && Mathf.Abs(spot.z - position.z) <= 0.3f && Mathf.Abs(spot.y - position.y) <= 2.5f)
                    return true;
            }
            return false;
        }

        // Opened chest built by the mod's own routine from its record, in this player's chosen chest graphics
        static DaggerfallLoot BuildOpen(Rec rec)
        {
            object record = SaveLoadManager.Deserialize(openType, CoopQuestSync.Decompress(rec.Blob));
            openId.SetValue(record, rec.Id);
            return BuildOpen(record, rec.Id);
        }

        static DaggerfallLoot BuildOpen(object record, ulong id)
        {
            int archive = (int)openArchive.GetValue(record);
            int model = (int)openRecord.GetValue(record);
            Array items = openItems.GetValue(record) as Array;
            if (items == null)
                openItems.SetValue(record, new ItemData_v1[0]);

            int kind = KindFull;
            if (archive > FirstSprite && archive <= FirstSprite + 4)
                kind = archive - FirstSprite;
            else if (model > FirstModel && model <= FirstModel + 4)
                kind = model - FirstModel;
            if (kind == KindFull && (items == null || items.Length == 0))
                kind = KindEmpty;

            bool sprites = (int)graphicType.GetValue(null, null) == 0;
            openArchive.SetValue(record, sprites ? FirstSprite + kind : 0);
            openRecord.SetValue(record, sprites ? 0 : FirstModel + kind);

            addOpen.Invoke(null, new[] { record });

            DaggerfallLoot open = FindOpen(id);
            if (open != null)
                CoopShopSync.MarkInStep(open);
            return open;
        }

        // ------------------------------------------------------------------
        // Keeping in step
        // ------------------------------------------------------------------

        static void TakeBaseline()
        {
            knownClosed.Clear();
            closedRecords = null;
            foreach (UnityEngine.Object each in UnityEngine.Object.FindObjectsOfType(chestType))
            {
                Component chest = each as Component;
                if (chest == null)
                    continue;
                ulong id = (ulong)chestId.GetValue(chest, null);
                if (id != 0)
                    knownClosed[id] = new Closed { Chest = chest, Position = chest.transform.position, Vitals = GetVitals(chest) };
            }
        }

        // Searching for chests means going through every object in the scene (the mod's chests are in none of the
        // game's lists), so that is done every few seconds; between searches the chests already known are
        // checked, which is a null test each. Chests that appear later are only tracked, never shared, so a
        // short delay in noticing them changes nothing.
        const float chestSearchSeconds = 2.5f;
        static float nextChestSearch;
        static readonly Dictionary<ulong, Component> presentScratch = new Dictionary<ulong, Component>();

        static void Poll()
        {
            // Current locked chests
            Dictionary<ulong, Component> present = presentScratch;
            present.Clear();
            if (Time.unscaledTime >= nextChestSearch)
            {
                nextChestSearch = Time.unscaledTime + chestSearchSeconds;
                foreach (UnityEngine.Object each in UnityEngine.Object.FindObjectsOfType(chestType))
                {
                    Component chest = each as Component;
                    if (chest == null)
                        continue;
                    ulong id = (ulong)chestId.GetValue(chest, null);
                    if (id != 0)
                        present[id] = chest;
                }
            }
            else
            {
                foreach (KeyValuePair<ulong, Closed> known in knownClosed)
                {
                    if (known.Value.Chest != null)
                        present[known.Key] = known.Value.Chest;
                }
            }

            // Gone since last check: opened, smashed, disintegrated
            scratchIds.Clear();
            foreach (ulong id in knownClosed.Keys)
            {
                if (!present.ContainsKey(id))
                    scratchIds.Add(id);
            }
            foreach (ulong id in scratchIds)
            {
                Vector3 position = knownClosed[id].Position;
                knownClosed.Remove(id);

                // Mod leaves the opened chest under a locally made LoadID; give it the locked chest's, which all games know.
                DaggerfallLoot opened = null;
                foreach (DaggerfallLoot loot in DaggerfallWorkshop.ActiveGameObjectDatabase.GetActiveLoot())
                {
                    if (!IsOpenChest(loot) || knownOpen.Contains(loot.LoadID) || present.ContainsKey(loot.LoadID))
                        continue;
                    Vector3 at = loot.transform.position;
                    if (Mathf.Abs(at.x - position.x) <= 0.6f && Mathf.Abs(at.z - position.z) <= 0.6f && Mathf.Abs(at.y - position.y) <= 2.5f)
                    {
                        opened = loot;
                        break;
                    }
                }

                Rec rec = new Rec { Id = id };
                if (opened != null)
                {
                    opened.LoadID = id;
                    knownOpen.Add(id);
                    rec.State = StateOpen;
                    rec.Blob = PackOpen(opened);
                    Send(SubOpened, w => rec.Write(w));
                }
                else
                {
                    rec.State = StateGone;
                    Send(SubGone, w => rec.Write(w));
                }
            }

            // Bashed, picked, jammed
            foreach (KeyValuePair<ulong, Component> chest in present)
            {
                int[] vitals = GetVitals(chest.Value);
                Closed known;
                if (!knownClosed.TryGetValue(chest.Key, out known))
                {
                    // Not shared (e.g. console-spawned): local only
                    knownClosed[chest.Key] = new Closed { Chest = chest.Value, Position = chest.Value.transform.position, Vitals = vitals };
                    continue;
                }

                known.Chest = chest.Value;
                known.Position = chest.Value.transform.position;

                bool same = true;
                for (int i = 0; i < VitalCount; i++)
                    same &= vitals[i] == known.Vitals[i];
                if (same)
                    continue;

                known.Vitals = vitals;
                Rec rec = new Rec { Id = chest.Key, State = StateClosed, Vitals = vitals };
                Send(SubUpdate, w => rec.Write(w));
            }

            ShowEmptied();
        }

        // Opened chest emptied by someone else still looks full here (the mod only updates on local close).
        // Swap in the mod's empty opened chest.
        static void ShowEmptied()
        {
            if (knownOpen.Count == 0 || !(DaggerfallUI.UIManager.TopWindow is DaggerfallHUD))
                return;

            foreach (DaggerfallLoot loot in DaggerfallWorkshop.ActiveGameObjectDatabase.GetActiveLoot())
            {
                if (!IsOpenChest(loot) || !knownOpen.Contains(loot.LoadID) || loot.Items.Count > 0)
                    continue;
                if (loot.TextureArchive != FirstSprite + KindFull && loot.TextureRecord != FirstModel + KindFull)
                    continue;

                object record = Activator.CreateInstance(openType);
                openId.SetValue(record, loot.LoadID);
                openPosition.SetValue(record, loot.transform.position);
                openRotation.SetValue(record, loot.transform.rotation);
                openArchive.SetValue(record, FirstSprite + KindEmpty);
                openRecord.SetValue(record, 0);
                openItems.SetValue(record, new ItemData_v1[0]);

                ulong id = loot.LoadID;
                loot.LoadID = 0;    // so the new one is found under this ID
                UnityEngine.Object.Destroy(loot.gameObject);
                BuildOpen(record, id);
                return;             // one check is enough
            }
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        static Component FindClosed(ulong id)
        {
            Closed known;
            if (knownClosed.TryGetValue(id, out known) && known.Chest != null)
                return known.Chest;

            foreach (UnityEngine.Object each in UnityEngine.Object.FindObjectsOfType(chestType))
            {
                Component chest = each as Component;
                if (chest != null && (ulong)chestId.GetValue(chest, null) == id)
                    return chest;
            }
            return null;
        }

        static DaggerfallLoot FindOpen(ulong id)
        {
            foreach (DaggerfallLoot loot in DaggerfallWorkshop.ActiveGameObjectDatabase.GetActiveLoot())
            {
                if (loot.LoadID == id && IsOpenChest(loot))
                    return loot;
            }
            return null;
        }

        static void DestroyClosed(ulong id)
        {
            Component chest = FindClosed(id);
            if (chest != null)
                UnityEngine.Object.Destroy(chest.gameObject);
        }

        static int[] GetVitals(Component chest)
        {
            int[] vitals = new int[VitalCount];
            for (int i = 0; i < VitalCount; i++)
            {
                object value = chestVitals[i].GetValue(chest, null);
                vitals[i] = value is bool ? ((bool)value ? 1 : 0) : (int)value;
            }
            return vitals;
        }

        static void SetVitals(Component chest, int[] vitals)
        {
            for (int i = 0; i < VitalCount; i++)
            {
                if (chestVitals[i].PropertyType == typeof(bool))
                    chestVitals[i].SetValue(chest, vitals[i] != 0, null);
                else
                    chestVitals[i].SetValue(chest, vitals[i], null);
            }
        }

        static void Send(byte sub, Action<BinaryWriter> write)
        {
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(sub);
            w.Write(area);
            if (write != null)
                write(w);
            w.Flush();
            CoopEnemyNet.SendToServer(EnemyMsg.ChestClient, ms);
        }
    }
}
