using System.Collections.Generic;
using System.IO;
using Mirror;
using UnityEngine;

namespace CoopMod
{
    // Enemy sync, host side. Roster of enemies for every area players have visited; decides who owns
    // (simulates) each. The host's own game is just another client here; areas needn't be loaded on the host.
    public static class CoopEnemyServer
    {
        // Ownership moves only when another player is clearly nearer: nearer by this factor plus this many
        // metres, to avoid flip-flopping.
        const float TransferRatio = 1.25f;
        const float TransferMargin = 2f;
        const float TickInterval = 1f;

        class Area
        {
            public string Key;
            public bool Exterior;
            public bool Seeded;                 // someone reported this area's enemies
            public uint Seeder;                 // player asked to report, while we wait
            public readonly HashSet<uint> Members = new HashSet<uint>();
            public readonly List<uint> Waiting = new List<uint>();   // members waiting for the roster
            public readonly Dictionary<ulong, EnemyRecord> Enemies = new Dictionary<ulong, EnemyRecord>();
        }

        static readonly Dictionary<string, Area> areas = new Dictionary<string, Area>();
        static readonly Dictionary<uint, string> playerArea = new Dictionary<uint, string>();
        static readonly List<ulong> noIds = new List<ulong>();
        static float nextTick;

        // Forget everything silently (host starting or stopping)
        public static void Clear()
        {
            areas.Clear();
            playerArea.Clear();
            CoopEnemyNet.Clear();
        }

        // Forget everything and have every player report again (host loaded a save; the roster's dead/positions
        // no longer match anyone's world)
        public static void Reset()
        {
            areas.Clear();
            playerArea.Clear();
            CoopEnemyNet.ServerSend(0, EnemyMsg.Reset, new MemoryStream());
            Debug.Log("[CoopEnemyServer] Rosters reset.");
        }

        // ------------------------------------------------------------------
        // Messages from clients
        // ------------------------------------------------------------------

        public static void OnMessage(uint sender, EnemyMsg kind, byte[] payload)
        {
            using (BinaryReader r = new BinaryReader(new MemoryStream(payload)))
            {
                switch (kind)
                {
                    case EnemyMsg.EnterArea: OnEnterArea(sender, r); break;
                    case EnemyMsg.Seed: OnSeed(sender, r); break;
                    case EnemyMsg.Spawn: OnSpawn(sender, r); break;
                    case EnemyMsg.State: OnState(sender, r); break;
                    case EnemyMsg.Damage: OnDamage(sender, r); break;
                    case EnemyMsg.Death: OnDeath(sender, r); break;
                    case EnemyMsg.Despawn: OnDespawn(sender, r); break;
                    case EnemyMsg.Effect: OnEffect(sender, r); break;
                    case EnemyMsg.Pacify: OnPacify(sender, r); break;
                    case EnemyMsg.Possess: OnPossess(sender, r); break;
                    case EnemyMsg.Missile: CoopTownSync.ServerRelay(sender, EnemyMsg.MissileRelay, payload); break;
                    case EnemyMsg.ShopEnter: CoopShopSync.ServerOnEnter(sender, r); break;
                    case EnemyMsg.ShopShelf: CoopShopSync.ServerOnShelf(sender, r); break;
                    case EnemyMsg.TownState: CoopTownSync.ServerRelay(sender, EnemyMsg.TownStateRelay, payload); break;
                    case EnemyMsg.TownKill: CoopTownSync.ServerRelay(sender, EnemyMsg.TownKillRelay, payload); break;
                    case EnemyMsg.QuestTasks: CoopTownSync.ServerRelay(sender, EnemyMsg.QuestTasksRelay, payload); break;
                    case EnemyMsg.ChestClient: CoopChests.ServerMessage(sender, r); break;
                    case EnemyMsg.ModSettingsAsk: CoopModSettings.ServerOnAsk(sender); break;
                    case EnemyMsg.DecorClient: CoopDecor.ServerMessage(sender, r); break;
                }
            }
        }

        static void OnEnterArea(uint sender, BinaryReader r)
        {
            string key = r.ReadString();
            List<ulong> taken = CoopEnemyNet.ReadIds(r);

            Leave(sender, taken);
            if (string.IsNullOrEmpty(key))
                return;

            Area area;
            if (!areas.TryGetValue(key, out area))
            {
                area = new Area { Key = key, Exterior = CoopEnemySync.IsExteriorKey(key) };
                areas.Add(key, area);
            }

            area.Members.Add(sender);
            playerArea[sender] = key;

            if (area.Seeded)
            {
                SendRoster(sender, area);
            }
            else if (area.Seeder == 0)
            {
                area.Seeder = sender;
                SendSeedRequest(sender, area);
            }
            else
            {
                area.Waiting.Add(sender);
            }
        }

        // Remove a player from their area
        static void Leave(uint player, List<ulong> taken)
        {
            string key;
            if (!playerArea.TryGetValue(player, out key))
                return;
            playerArea.Remove(player);

            Area area;
            if (!areas.TryGetValue(key, out area))
                return;

            area.Members.Remove(player);
            area.Waiting.Remove(player);

            // Was supposed to report this area but left first: ask the next one
            if (!area.Seeded && area.Seeder == player)
            {
                area.Seeder = 0;
                if (area.Waiting.Count > 0)
                {
                    area.Seeder = area.Waiting[0];
                    area.Waiting.RemoveAt(0);
                    SendSeedRequest(area.Seeder, area);
                }
            }

            // Their enemies: quest foes and carried-along ones leave with them; the rest need a new owner
            List<ulong> removed = new List<ulong>();
            foreach (EnemyRecord rec in area.Enemies.Values)
            {
                if (rec.Owner != player)
                    continue;

                if (rec.Dead)
                    rec.Owner = 0;
                else if (rec.Pinned || taken.Contains(rec.Id))
                    removed.Add(rec.Id);
                else
                    rec.Owner = 0;
            }

            foreach (ulong id in removed)
                area.Enemies.Remove(id);

            if (area.Members.Count == 0)
            {
                // Area empty. Dungeons and buildings are remembered for returns; the open world isn't (its enemies
                // wander off after whoever they chased).
                if (area.Exterior || !area.Seeded)
                    areas.Remove(key);
                return;
            }

            if (removed.Count > 0)
                SendIds(EnemyMsg.Despawned, area, removed);

            Arbitrate(area);
        }

        static void OnSeed(uint sender, BinaryReader r)
        {
            string key = r.ReadString();
            List<EnemyRecord> records = CoopEnemyNet.ReadRecords(r);

            Area area;
            if (!areas.TryGetValue(key, out area) || area.Seeded || area.Seeder != sender)
                return;

            foreach (EnemyRecord rec in records)
            {
                rec.Owner = sender;
                area.Enemies[rec.Id] = rec;
            }

            area.Seeded = true;
            area.Seeder = 0;
            Debug.Log($"[CoopEnemyServer] Area {key} seeded by player {sender} with {records.Count} enemies.");

            foreach (uint waiting in area.Waiting)
                SendRoster(waiting, area);
            area.Waiting.Clear();
        }

        static void OnSpawn(uint sender, BinaryReader r)
        {
            string key = r.ReadString();
            List<EnemyRecord> records = CoopEnemyNet.ReadRecords(r);

            Area area;
            if (!IsMemberOfSeeded(sender, key, out area))
                return;

            List<EnemyRecord> added = new List<EnemyRecord>();
            foreach (EnemyRecord rec in records)
            {
                if (area.Enemies.ContainsKey(rec.Id))
                    continue;
                rec.Owner = sender;
                area.Enemies.Add(rec.Id, rec);
                added.Add(rec);
            }

            if (added.Count == 0)
                return;

            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(key);
            CoopEnemyNet.WriteRecords(w, added);
            CoopEnemyNet.ServerSend(0, EnemyMsg.Spawned, ms);
        }

        static void OnState(uint sender, BinaryReader r)
        {
            string key = r.ReadString();
            List<EnemyState> states = CoopEnemyNet.ReadStates(r);

            Area area;
            if (!IsMemberOfSeeded(sender, key, out area))
                return;

            // Only the current owner's updates count; drop updates from a player who just lost the enemy
            List<EnemyState> accepted = new List<EnemyState>(states.Count);
            foreach (EnemyState state in states)
            {
                EnemyRecord rec;
                if (!area.Enemies.TryGetValue(state.Id, out rec) || rec.Owner != sender || rec.Dead)
                    continue;

                rec.Position = state.Position;
                rec.Yaw = state.Yaw;
                rec.State = state.State;
                rec.Seq = state.Seq;
                rec.Health = state.Health;
                rec.Hostile = state.Hostile;
                accepted.Add(state);
            }

            if (accepted.Count == 0 || area.Members.Count < 2)
                return;

            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(key);
            w.Write(sender);
            CoopEnemyNet.WriteStates(w, accepted);
            CoopEnemyNet.ServerSend(0, EnemyMsg.StateRelay, ms);
        }

        static void OnDamage(uint sender, BinaryReader r)
        {
            string key = r.ReadString();
            ulong id = r.ReadUInt64();
            int amount = r.ReadInt32();

            Area area;
            EnemyRecord rec;
            if (amount <= 0 || !IsMemberOfSeeded(sender, key, out area) || !area.Enemies.TryGetValue(id, out rec) || rec.Dead)
                return;

            if (rec.Owner == 0 || !area.Members.Contains(rec.Owner))
            {
                // Nobody simulating it right now; store the damage so it isn't lost
                rec.Health = Mathf.Max(1, rec.Health - amount);
                return;
            }

            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(key);
            w.Write(id);
            w.Write(amount);
            CoopEnemyNet.ServerSend(rec.Owner, EnemyMsg.DamageRelay, ms);
        }

        // Enemy calmed in a non-owner's game: tell the owner; the owner's next report reaches everyone
        static void OnPacify(uint sender, BinaryReader r)
        {
            string key = r.ReadString();
            ulong id = r.ReadUInt64();

            Area area;
            EnemyRecord rec;
            if (!IsMemberOfSeeded(sender, key, out area) || !area.Enemies.TryGetValue(id, out rec) || rec.Dead)
                return;
            if (rec.Owner == 0 || rec.Owner == sender || !area.Members.Contains(rec.Owner))
                return;

            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(key);
            w.Write(id);
            CoopEnemyNet.ServerSend(rec.Owner, EnemyMsg.PacifyRelay, ms);
        }

        // Spell on an enemy by a non-owner: hand it to the owner to apply
        static void OnEffect(uint sender, BinaryReader r)
        {
            string key = r.ReadString();
            ulong id = r.ReadUInt64();
            byte[] spell = CoopEnemyNet.ReadBytes(r);

            Area area;
            EnemyRecord rec;
            if (!IsMemberOfSeeded(sender, key, out area) || !area.Enemies.TryGetValue(id, out rec) || rec.Dead)
                return;
            if (rec.Owner == 0 || rec.Owner == sender || !area.Members.Contains(rec.Owner))
                return;

            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(key);
            w.Write(id);
            CoopEnemyNet.WriteBytes(w, spell);
            CoopEnemyNet.ServerSend(rec.Owner, EnemyMsg.EffectRelay, ms);
        }

        static void OnDeath(uint sender, BinaryReader r)
        {
            string key = r.ReadString();
            ulong id = r.ReadUInt64();
            byte[] corpse = CoopEnemyNet.ReadBytes(r);

            Area area;
            EnemyRecord rec;
            if (!IsMemberOfSeeded(sender, key, out area) || !area.Enemies.TryGetValue(id, out rec) || rec.Owner != sender || rec.Dead)
                return;

            // Remembered dead so it stays dead for anyone (re)entering
            rec.Dead = true;
            rec.Health = 0;
            rec.Owner = 0;
            if (area.Exterior)
                area.Enemies.Remove(id);

            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(key);
            w.Write(id);
            w.Write(sender);
            CoopEnemyNet.WriteBytes(w, corpse);
            CoopEnemyNet.ServerSend(0, EnemyMsg.DeathRelay, ms);
        }

        static void OnDespawn(uint sender, BinaryReader r)
        {
            string key = r.ReadString();
            List<ulong> ids = CoopEnemyNet.ReadIds(r);

            Area area;
            if (!IsMemberOfSeeded(sender, key, out area))
                return;

            List<ulong> removed = new List<ulong>();
            foreach (ulong id in ids)
            {
                EnemyRecord rec;
                if (area.Enemies.TryGetValue(id, out rec) && rec.Owner == sender && !rec.Dead)
                {
                    area.Enemies.Remove(id);
                    removed.Add(id);
                }
            }

            if (removed.Count > 0)
                SendIds(EnemyMsg.Despawned, area, removed);
        }

        // Unlike a despawn, accepted from any player in the area, not just the owner
        static void OnPossess(uint sender, BinaryReader r)
        {
            string key = r.ReadString();
            ulong id = r.ReadUInt64();

            Area area;
            if (!IsMemberOfSeeded(sender, key, out area))
                return;

            EnemyRecord rec;
            if (!area.Enemies.TryGetValue(id, out rec) || rec.Dead)
                return;
            area.Enemies.Remove(id);
            SendIds(EnemyMsg.PossessRelay, area, new List<ulong> { id });
        }

        static bool IsMemberOfSeeded(uint player, string key, out Area area)
        {
            return areas.TryGetValue(key, out area) && area.Seeded && area.Members.Contains(player);
        }

        // ------------------------------------------------------------------
        // Messages to clients
        // ------------------------------------------------------------------

        static void SendSeedRequest(uint target, Area area)
        {
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(area.Key);
            CoopEnemyNet.ServerSend(target, EnemyMsg.SeedRequest, ms);
        }

        static void SendRoster(uint target, Area area)
        {
            // Alone here: everything is theirs immediately. Otherwise the regular tick assigns ownerless enemies
            // within a second.
            if (area.Members.Count == 1)
            {
                foreach (EnemyRecord rec in area.Enemies.Values)
                {
                    if (!rec.Dead)
                        rec.Owner = target;
                }
            }

            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(area.Key);
            CoopEnemyNet.WriteRecords(w, new List<EnemyRecord>(area.Enemies.Values));
            CoopEnemyNet.ServerSend(target, EnemyMsg.Roster, ms);
        }

        static void SendIds(EnemyMsg kind, Area area, List<ulong> ids)
        {
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(area.Key);
            CoopEnemyNet.WriteIds(w, ids);
            CoopEnemyNet.ServerSend(0, kind, ms);
        }

        static void SendOwner(Area area, uint newOwner, List<ulong> ids)
        {
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(area.Key);
            w.Write(newOwner);
            CoopEnemyNet.WriteIds(w, ids);
            CoopEnemyNet.ServerSend(0, EnemyMsg.Owner, ms);
        }

        // ------------------------------------------------------------------
        // Refereeing
        // ------------------------------------------------------------------

        // Every frame on the host
        public static void Tick()
        {
            if (Time.unscaledTime < nextTick)
                return;
            nextTick = Time.unscaledTime + TickInterval;

            // Disconnected players never said goodbye
            List<uint> gone = null;
            foreach (uint player in playerArea.Keys)
            {
                if (!NetworkIdentity.spawned.ContainsKey(player))
                {
                    if (gone == null)
                        gone = new List<uint>();
                    gone.Add(player);
                }
            }
            if (gone != null)
            {
                foreach (uint player in gone)
                    Leave(player, noIds);
            }

            foreach (Area area in new List<Area>(areas.Values))
            {
                if (area.Seeded && area.Members.Count > 0)
                    Arbitrate(area);
            }
        }

        // Give every living enemy in the area to the nearest member (with stickiness), and ownerless ones
        // to whoever is nearest
        static void Arbitrate(Area area)
        {
            List<uint> members = new List<uint>(area.Members);
            List<Vector3> positions = new List<Vector3>(members.Count);
            for (int i = members.Count - 1; i >= 0; i--)
            {
                NetworkIdentity identity;
                if (!NetworkIdentity.spawned.TryGetValue(members[i], out identity) || identity == null)
                    members.RemoveAt(i);
            }
            // An enemy only fights the player whose game runs it. Spirit familiars and downed players are no
            // opponents (enemies they own would idle), so skip them while anyone else is here.
            List<uint> fighters = new List<uint>();
            foreach (uint member in members)
            {
                PlayerProxySync player = NetworkIdentity.spawned[member].GetComponent<PlayerProxySync>();
                CoopFamiliar.Breed breed = player != null ? CoopFamiliar.Get(player.FamiliarKind) : null;
                bool down = player != null && (player.IsDowned || player.IsAwaitingRespawn);
                if ((breed == null || !breed.Spirit) && !down)
                    fighters.Add(member);
            }
            if (fighters.Count > 0)
                members = fighters;

            foreach (uint member in members)
                positions.Add(NetworkIdentity.spawned[member].transform.position);

            if (members.Count == 0)
                return;

            Dictionary<uint, List<ulong>> changes = null;
            foreach (EnemyRecord rec in area.Enemies.Values)
            {
                if (rec.Dead)
                    continue;

                bool ownerPresent = rec.Owner != 0 && members.Contains(rec.Owner);
                if (rec.Pinned && ownerPresent)
                    continue;

                int nearest = 0;
                float nearestDistance = float.MaxValue;
                float ownerDistance = float.MaxValue;
                for (int i = 0; i < members.Count; i++)
                {
                    float distance = Vector3.Distance(positions[i], rec.Position);
                    if (distance < nearestDistance)
                    {
                        nearestDistance = distance;
                        nearest = i;
                    }
                    if (members[i] == rec.Owner)
                        ownerDistance = distance;
                }

                uint newOwner = members[nearest];
                if (newOwner == rec.Owner)
                    continue;
                if (ownerPresent && ownerDistance <= nearestDistance * TransferRatio + TransferMargin)
                    continue;

                rec.Owner = newOwner;
                if (changes == null)
                    changes = new Dictionary<uint, List<ulong>>();
                List<ulong> ids;
                if (!changes.TryGetValue(newOwner, out ids))
                {
                    ids = new List<ulong>();
                    changes.Add(newOwner, ids);
                }
                ids.Add(rec.Id);
            }

            if (changes == null)
                return;
            foreach (KeyValuePair<uint, List<ulong>> change in changes)
                SendOwner(area, change.Key, change.Value);
        }
    }
}
