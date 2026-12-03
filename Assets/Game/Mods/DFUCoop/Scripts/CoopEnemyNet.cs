using System.Collections.Generic;
using System.IO;
using Mirror;
using UnityEngine;

namespace CoopMod
{
    // Enemy sync: wire format and transport.
    //
    // Overview (see also CoopEnemyServer, CoopEnemySync, CoopEnemy):
    //  - Every game runs its own world copy. DFU enemy AI assumes ONE local player, so each enemy is
    //    simulated by exactly one game - its owner, normally the nearest player - and others see a puppet
    //    following the owner's updates.
    //  - Enemies are shared only within an area: same dungeon, same building, or same outdoor map pixel
    //    (where world coordinates line up).
    //  - Host keeps a roster per area and decides ownership. It never needs the area loaded, so players
    //    can be in different places.
    //
    // Messages are hand-serialised byte arrays sent through one Command and one ClientRpc on
    // CoopWorldState, chunked to fit the transport's message limit.
    public enum EnemyMsg : byte
    {
        // client -> host
        EnterArea = 1,      // area key, ids of enemies brought from the previous (outdoor) area
        Seed = 2,           // area key, records: first player in describes the area's enemies
        Spawn = 3,          // area key, records: enemies that appeared later in this game
        State = 4,          // area key, state entries for enemies this player owns
        Damage = 5,         // area key, id, amount: damage to an enemy someone else owns
        Death = 6,          // area key, id, corpse: an owned enemy died
        Despawn = 7,        // area key, ids: owned enemies vanished without dying

        // host -> client(s)
        SeedRequest = 20,   // area key: "first here, send your enemies"
        Roster = 21,        // area key, records: area's current enemies
        Spawned = 22,       // area key, records
        StateRelay = 23,    // area key, sender, state entries
        DamageRelay = 24,   // area key, id, amount (owner only)
        DeathRelay = 25,    // area key, id, owner, corpse
        Despawned = 26,     // area key, ids
        Owner = 27,         // area key, new owner, ids
        Reset = 28,         // all cleared (host loaded a save): re-enter your area

        // Players' effects on each other's enemies
        Missile = 8,        // client -> host: area key, enemy id (0 = player), kind, start, direction
        Effect = 9,         // client -> host: area key, enemy id, spell on an enemy someone else owns
        MissileRelay = 29,  // host -> clients: sender, then the Missile as sent
        EffectRelay = 30,   // host -> owner: area key, enemy id, spell

        // Enemy calmed by a player who doesn't own it (language skill, mod dialogue)
        Pacify = 10,        // client -> host: area key, enemy id
        PacifyRelay = 31,   // host -> owner: area key, enemy id

        // Enemy possessed by an Ancestor familiar: removed for everyone, whoever ran it
        // (see CoopFamiliar.Possession)
        Possess = 11,       // client -> host: area key, enemy id
        PossessRelay = 32,  // host -> clients: area key, ids

        // Shop sync shares this channel (see CoopShopSync)
        ShopEnter = 40,     // client -> host: shop key
        ShopShelf = 41,     // client -> host: shop key, one shelf
        ShopShelves = 60,   // host -> client(s): shop key, shelves

        // Townspeople sync too (see CoopTownSync); host only relays
        TownState = 42,     // client -> host: area key, this player's crowd and positions
        TownKill = 43,      // client -> host: area key, owner, id
        TownStateRelay = 61,    // host -> clients: sender, then the TownState as sent
        TownKillRelay = 62,     // host -> clients: sender, then the TownKill as sent

        // Quest progress (see CoopQuestSync); relayed the same way
        QuestTasks = 44,        // client -> host: quest UID, quest name, newly set tasks
        QuestTasksRelay = 63,   // host -> clients: sender, then the QuestTasks as sent

        // Locked Loot Containers chests (see CoopChests)
        ChestClient = 45,       // client -> host: sub-message, area key, payload
        ChestHost = 64,         // host -> client(s): sub-message, area key, sender, payload

        // Host's settings for shared mods (see CoopModSettings)
        ModSettingsAsk = 47,    // client -> host: empty
        ModSettingsTell = 66,   // host -> one client: all shared mod settings, packed

        // Decorator furniture (see CoopDecor)
        DecorClient = 48,       // client -> host: sub-message, building key, payload
        DecorHost = 67,         // host -> client(s): sub-message, building key, sender, payload
    }

    // One enemy in the host's roster
    public class EnemyRecord
    {
        public ulong Id;
        public int Type;            // MobileTypes
        public byte Gender;         // MobileGender
        public Vector3 Position;
        public float Yaw;
        public int Health;
        public int MaxHealth;
        public uint Owner;          // owning player's netId, 0 = none
        public bool Pinned;         // never changes owner (quest foes stay with their quest holder)
        public bool Hostile;
        public bool Dead;
        public byte State;          // MobileStates
        public byte Seq;            // bumps on each one-shot animation start (attack, hurt...)
        public ulong QuestUid;      // quest foe: its quest (0 = ordinary enemy)
        public string FoeSymbol = "";   // ... and which foe of that quest

        public void Write(BinaryWriter w)
        {
            w.Write(Id);
            w.Write(Type);
            w.Write(Gender);
            CoopEnemyNet.Write(w, Position);
            w.Write(Yaw);
            w.Write(Health);
            w.Write(MaxHealth);
            w.Write(Owner);
            w.Write(Pinned);
            w.Write(Hostile);
            w.Write(Dead);
            w.Write(State);
            w.Write(Seq);
            w.Write(QuestUid);
            w.Write(FoeSymbol ?? "");
        }

        public static EnemyRecord Read(BinaryReader r)
        {
            EnemyRecord rec = new EnemyRecord();
            rec.Id = r.ReadUInt64();
            rec.Type = r.ReadInt32();
            rec.Gender = r.ReadByte();
            rec.Position = CoopEnemyNet.ReadVector3(r);
            rec.Yaw = r.ReadSingle();
            rec.Health = r.ReadInt32();
            rec.MaxHealth = r.ReadInt32();
            rec.Owner = r.ReadUInt32();
            rec.Pinned = r.ReadBoolean();
            rec.Hostile = r.ReadBoolean();
            rec.Dead = r.ReadBoolean();
            rec.State = r.ReadByte();
            rec.Seq = r.ReadByte();
            rec.QuestUid = r.ReadUInt64();
            rec.FoeSymbol = r.ReadString();
            return rec;
        }
    }

    // Per-moment enemy state
    public struct EnemyState
    {
        public ulong Id;
        public Vector3 Position;
        public float Yaw;
        public byte State;
        public byte Seq;
        public int Health;
        public bool Hostile;

        public void Write(BinaryWriter w)
        {
            w.Write(Id);
            CoopEnemyNet.Write(w, Position);
            w.Write(Yaw);
            w.Write(State);
            w.Write(Seq);
            w.Write(Health);
            w.Write(Hostile);
        }

        public static EnemyState Read(BinaryReader r)
        {
            EnemyState s = new EnemyState();
            s.Id = r.ReadUInt64();
            s.Position = CoopEnemyNet.ReadVector3(r);
            s.Yaw = r.ReadSingle();
            s.State = r.ReadByte();
            s.Seq = r.ReadByte();
            s.Health = r.ReadInt32();
            s.Hostile = r.ReadBoolean();
            return s;
        }
    }

    public static class CoopEnemyNet
    {
        // Well under the transport's message limit
        const int ChunkSize = 8000;
        const int MaxChunks = 512;

        static int nextClientMsgId;
        static int nextServerMsgId;

        class Partial
        {
            public byte[][] chunks;
            public int received;
        }

        // Messages in progress, keyed "sender:message id"
        static readonly Dictionary<string, Partial> serverPartials = new Dictionary<string, Partial>();
        static readonly Dictionary<string, Partial> clientPartials = new Dictionary<string, Partial>();

        public static uint LocalNetId
        {
            get { return NetworkClient.localPlayer != null ? NetworkClient.localPlayer.netId : 0; }
        }

        public static void Clear()
        {
            serverPartials.Clear();
            clientPartials.Clear();
        }

        // ---- building and reading payloads ----

        public static void Write(BinaryWriter w, Vector3 v)
        {
            w.Write(v.x);
            w.Write(v.y);
            w.Write(v.z);
        }

        public static Vector3 ReadVector3(BinaryReader r)
        {
            float x = r.ReadSingle();
            float y = r.ReadSingle();
            float z = r.ReadSingle();
            return new Vector3(x, y, z);
        }

        public static void WriteIds(BinaryWriter w, List<ulong> ids)
        {
            w.Write(ids.Count);
            for (int i = 0; i < ids.Count; i++)
                w.Write(ids[i]);
        }

        public static List<ulong> ReadIds(BinaryReader r)
        {
            int count = r.ReadInt32();
            List<ulong> ids = new List<ulong>(Mathf.Clamp(count, 0, 4096));
            for (int i = 0; i < count; i++)
                ids.Add(r.ReadUInt64());
            return ids;
        }

        public static void WriteRecords(BinaryWriter w, List<EnemyRecord> records)
        {
            w.Write(records.Count);
            for (int i = 0; i < records.Count; i++)
                records[i].Write(w);
        }

        public static List<EnemyRecord> ReadRecords(BinaryReader r)
        {
            int count = r.ReadInt32();
            List<EnemyRecord> records = new List<EnemyRecord>(Mathf.Clamp(count, 0, 4096));
            for (int i = 0; i < count; i++)
                records.Add(EnemyRecord.Read(r));
            return records;
        }

        public static void WriteStates(BinaryWriter w, List<EnemyState> states)
        {
            w.Write(states.Count);
            for (int i = 0; i < states.Count; i++)
                states[i].Write(w);
        }

        public static List<EnemyState> ReadStates(BinaryReader r)
        {
            int count = r.ReadInt32();
            List<EnemyState> states = new List<EnemyState>(Mathf.Clamp(count, 0, 4096));
            for (int i = 0; i < count; i++)
                states.Add(EnemyState.Read(r));
            return states;
        }

        public static void WriteBytes(BinaryWriter w, byte[] bytes)
        {
            w.Write(bytes != null ? bytes.Length : 0);
            if (bytes != null && bytes.Length > 0)
                w.Write(bytes);
        }

        public static byte[] ReadBytes(BinaryReader r)
        {
            int length = r.ReadInt32();
            return length > 0 ? r.ReadBytes(length) : new byte[0];
        }

        // ---- client -> host ----

        public static void SendToServer(EnemyMsg kind, MemoryStream payload)
        {
            CoopWorldState world = CoopWorldState.Instance;
            uint sender = LocalNetId;
            if (world == null || sender == 0 || !NetworkClient.isConnected)
                return;

            byte[] data = payload.ToArray();
            int msgId = nextClientMsgId++;
            int count = ChunkCount(data.Length);
            for (int i = 0; i < count; i++)
                world.CmdEnemyMsg(sender, msgId, i, count, (byte)kind, Chunk(data, i));
        }

        // Host: every chunk a client sends
        public static void ServerReceive(uint sender, int msgId, int index, int count, byte kind, byte[] chunk)
        {
            byte[] data = Assemble(serverPartials, sender + ":" + msgId, index, count, chunk);
            if (data == null)
                return;

            try
            {
                CoopEnemyServer.OnMessage(sender, (EnemyMsg)kind, data);
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[CoopEnemyServer] Error handling {(EnemyMsg)kind} from player {sender}: {e}");
            }
        }

        // ---- host -> client(s) ----

        // target 0 = everyone; uninvolved clients drop it
        public static void ServerSend(uint target, EnemyMsg kind, MemoryStream payload)
        {
            CoopWorldState world = CoopWorldState.Instance;
            if (world == null || !NetworkServer.active || !world.isServer)
                return;

            byte[] data = payload.ToArray();
            int msgId = nextServerMsgId++;
            int count = ChunkCount(data.Length);
            for (int i = 0; i < count; i++)
                world.RpcEnemyMsg(target, msgId, i, count, (byte)kind, Chunk(data, i));
        }

        // Every client: every chunk the host sends
        public static void ClientReceive(uint target, int msgId, int index, int count, byte kind, byte[] chunk)
        {
            if (target != 0 && target != LocalNetId)
                return;

            byte[] data = Assemble(clientPartials, "h:" + msgId, index, count, chunk);
            if (data == null)
                return;

            CoopEnemySync sync = CoopEnemySync.Instance;
            if (sync == null)
                return;

            try
            {
                sync.OnMessage((EnemyMsg)kind, data);
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[CoopEnemySync] Error handling {(EnemyMsg)kind}: {e}");
            }
        }

        // ---- chunking ----

        static int ChunkCount(int length)
        {
            return Mathf.Max(1, (length + ChunkSize - 1) / ChunkSize);
        }

        static byte[] Chunk(byte[] data, int index)
        {
            int start = index * ChunkSize;
            int length = Mathf.Clamp(data.Length - start, 0, ChunkSize);
            if (start == 0 && length == data.Length)
                return data;

            byte[] chunk = new byte[length];
            System.Buffer.BlockCopy(data, start, chunk, 0, length);
            return chunk;
        }

        // Whole message once the last chunk arrives, else null
        static byte[] Assemble(Dictionary<string, Partial> partials, string key, int index, int count, byte[] chunk)
        {
            if (chunk == null)
                chunk = new byte[0];
            if (count == 1)
                return chunk;
            if (count < 1 || count > MaxChunks || index < 0 || index >= count)
                return null;

            Partial partial;
            if (!partials.TryGetValue(key, out partial) || partial.chunks.Length != count)
            {
                partial = new Partial { chunks = new byte[count][] };
                partials[key] = partial;
            }

            if (partial.chunks[index] == null)
                partial.received++;
            partial.chunks[index] = chunk;

            if (partial.received < count)
                return null;

            partials.Remove(key);

            int total = 0;
            for (int i = 0; i < count; i++)
                total += partial.chunks[i].Length;

            byte[] data = new byte[total];
            int offset = 0;
            for (int i = 0; i < count; i++)
            {
                System.Buffer.BlockCopy(partial.chunks[i], 0, data, offset, partial.chunks[i].Length);
                offset += partial.chunks[i].Length;
            }
            return data;
        }
    }
}
