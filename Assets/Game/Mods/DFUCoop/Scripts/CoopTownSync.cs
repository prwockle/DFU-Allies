using System.Collections.Generic;
using System.IO;
using Mirror;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.Utility;
using DaggerfallWorkshop.Utility;

namespace CoopMod
{
    // Townspeople sync: same street crowd for every player in a town.
    //
    // DFU keeps a small recycled crowd of random townspeople around each player; each game still does that
    // for its own player. Each game also reports its crowd several times a second and shows others' crowds
    // as following stand-ins. Players in the same street see the same people, places, names and faces; a
    // player across town has their own crowd the first can walk over to.
    //
    // No roster: each report lists the whole crowd, so unlisted stand-ins (recycled, nightfall, owner left
    // town) are removed. Host only relays.
    //
    // Works within one outdoor map pixel (town size; coordinates agree there).
    // Host toggle: "Enable Town Sync" on CoopWorldState.
    public static partial class CoopTownSync
    {
        const float SendInterval = 0.25f;       // crowd report interval
        const float IdentityInterval = 2f;      // identity resend interval, for new arrivals
        const float SilenceTimeout = 3f;        // silent this long = player left
        const float StopDistance = 2.5f;        // townspeople stop for players this close, as in DFU
        const float SharedCrowdDistance = 60f;  // players this close share one crowd

        // Townsperson identity
        struct Identity
        {
            public byte Race;
            public byte Gender;
            public byte Outfit;
            public bool IsGuard;
            public int FaceRecordId;
            public string Name;
        }

        static string area = "";
        static float nextSend;
        static float nextIdentity;

        // This game's crowd
        static readonly Dictionary<MobilePersonNPC, uint> myIds = new Dictionary<MobilePersonNPC, uint>();
        static HashSet<MobilePersonNPC> activeLast = new HashSet<MobilePersonNPC>();
        static HashSet<MobilePersonNPC> activeNow = new HashSet<MobilePersonNPC>();
        static uint nextId = 1;

        // Other players' crowds, keyed by owner and their id for the person
        static readonly Dictionary<ulong, CoopTownNpc> standIns = new Dictionary<ulong, CoopTownNpc>();
        static readonly Dictionary<ulong, Identity> identities = new Dictionary<ulong, Identity>();
        static readonly HashSet<ulong> killed = new HashSet<ulong>();
        static readonly Dictionary<uint, float> lastHeard = new Dictionary<uint, float>();
        static readonly HashSet<ulong> scratchSeen = new HashSet<ulong>();
        static readonly List<ulong> scratchKeys = new List<ulong>();
        static readonly List<Vector3> neighbours = new List<Vector3>();

        static bool SyncOn
        {
            get
            {
                return CoopWorldState.Instance != null
                    && CoopWorldState.Instance.TownSyncEnabled
                    && NetworkClient.isConnected
                    && NetworkClient.localPlayer != null;
            }
        }

        static ulong Key(uint owner, uint id)
        {
            return ((ulong)owner << 32) | id;
        }

        // Every frame (from CoopEnemySync)
        public static void ClientTick()
        {
            string key = SyncOn ? CoopEnemySync.ComputeAreaKey() : "";
            if (!CoopEnemySync.IsExteriorKey(key))
                key = "";

            if (key != area)
            {
                area = key;
                Clear();
            }

            if (area == "" || Time.unscaledTime < nextSend)
                return;
            nextSend = Time.unscaledTime + SendInterval;

            DropSilentPlayers();

            DaggerfallLocation location = GameManager.Instance.StreamingWorld.CurrentPlayerLocationObject;
            PopulationManager population = location != null ? location.GetComponent<PopulationManager>() : null;

            FindNeighbours();
            ApplyNeighbours(population);
            SendCrowd(population);
        }

        static void Clear()
        {
            foreach (CoopTownNpc standIn in standIns.Values)
                Remove(standIn);
            standIns.Clear();
            identities.Clear();
            killed.Clear();
            lastHeard.Clear();
            myIds.Clear();
            activeLast.Clear();
            activeNow.Clear();
            PopulationManager.CoopPopulationScale = 1f;
        }

        static void Remove(CoopTownNpc standIn)
        {
            if (standIn == null)
                return;
            standIn.Removing = true;
            Object.Destroy(standIn.gameObject);
        }

        // ------------------------------------------------------------------
        // This game's crowd
        // ------------------------------------------------------------------

        // Other players in this town, as far as this game can see
        static void FindNeighbours()
        {
            neighbours.Clear();
            foreach (PlayerProxySync proxy in PlayerProxySync.AllPlayers)
            {
                if (proxy != null && !proxy.isLocalPlayer && lastHeard.ContainsKey(proxy.netId))
                    neighbours.Add(proxy.transform.position);
            }
        }

        static int currentSharing = 1;      // players standing together here, incl. this one

        static void ApplyNeighbours(PopulationManager population)
        {
            // Grouped players each bring a smaller crowd
            Vector3 me = GameManager.Instance.PlayerObject.transform.position;
            int sharing = 1;
            foreach (Vector3 position in neighbours)
            {
                if (Vector3.Distance(position, me) < SharedCrowdDistance)
                    sharing++;
            }
            PopulationManager.CoopPopulationScale = 1f / sharing;
            currentSharing = sharing;

            // Local townspeople stop for other players like for this one
            if (population == null)
                return;
            foreach (PopulationManager.PoolItem item in population.PopulationPool)
            {
                if (item.npc == null || item.npc.Motor == null)
                    continue;

                bool stop = false;
                if (item.active)
                {
                    Vector3 position = item.npc.Motor.transform.position;
                    foreach (Vector3 neighbour in neighbours)
                    {
                        if (Vector3.Distance(neighbour, position) < StopDistance)
                        {
                            stop = true;
                            break;
                        }
                    }
                }
                item.npc.Motor.CoopForceIdle = stop;
            }
        }

        static void SendCrowd(PopulationManager population)
        {
            bool repeatIdentities = Time.unscaledTime >= nextIdentity;
            if (repeatIdentities)
                nextIdentity = Time.unscaledTime + IdentityInterval;

            MemoryStream identityStream = new MemoryStream();
            BinaryWriter identityWriter = new BinaryWriter(identityStream);
            MemoryStream stateStream = new MemoryStream();
            BinaryWriter stateWriter = new BinaryWriter(stateStream);
            int identityCount = 0;
            int stateCount = 0;

            activeNow.Clear();
            if (population != null)
            {
                foreach (PopulationManager.PoolItem item in population.PopulationPool)
                {
                    MobilePersonNPC npc = item.npc;
                    if (!item.active || item.scheduleEnable || npc == null || npc.Motor == null || npc.Asset == null)
                        continue;

                    // DFU hides new arrivals until their first step; same here
                    if (!npc.Motor.gameObject.activeSelf || npc.Motor.MoveCount <= 0)
                        continue;

                    // Recycled pool slot = new person
                    uint id;
                    bool isNew = !activeLast.Contains(npc) || !myIds.TryGetValue(npc, out id);
                    if (isNew)
                    {
                        id = nextId++;
                        myIds[npc] = id;
                    }
                    else
                    {
                        id = myIds[npc];
                    }
                    activeNow.Add(npc);

                    if (isNew || repeatIdentities)
                    {
                        identityWriter.Write(id);
                        identityWriter.Write((byte)npc.Race);
                        identityWriter.Write((byte)npc.Gender);
                        identityWriter.Write((byte)npc.PersonOutfitVariant);
                        identityWriter.Write(npc.IsGuard);
                        identityWriter.Write(npc.PersonFaceRecordId);
                        identityWriter.Write(npc.NameNPC ?? "");
                        identityCount++;
                    }

                    Transform transform = npc.Motor.transform;
                    stateWriter.Write(id);
                    CoopEnemyNet.Write(stateWriter, transform.position);
                    stateWriter.Write(transform.eulerAngles.y);
                    stateWriter.Write(npc.Asset.IsIdle);
                    stateCount++;
                }
            }

            // Road travellers, where a mod adds them (see CoopTownSync.Wanderers.cs)
            AddWanderers(repeatIdentities, identityWriter, ref identityCount, stateWriter, ref stateCount, currentSharing);

            HashSet<MobilePersonNPC> swap = activeLast;
            activeLast = activeNow;
            activeNow = swap;

            // Sent even when empty: also signals this player is in town
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(area);
            w.Write(identityCount);
            w.Write(identityStream.ToArray());
            w.Write(stateCount);
            w.Write(stateStream.ToArray());
            CoopEnemyNet.SendToServer(EnemyMsg.TownState, ms);
        }

        // ------------------------------------------------------------------
        // Other players' crowds
        // ------------------------------------------------------------------

        // Host relay: a player's whole current crowd
        public static void ClientOnState(BinaryReader r)
        {
            uint sender = r.ReadUInt32();
            string senderArea = r.ReadString();
            if (sender == CoopEnemyNet.LocalNetId || area == "" || senderArea != area)
                return;

            lastHeard[sender] = Time.unscaledTime;

            int identityCount = r.ReadInt32();
            for (int i = 0; i < identityCount; i++)
            {
                uint id = r.ReadUInt32();
                Identity identity = new Identity();
                identity.Race = r.ReadByte();
                identity.Gender = r.ReadByte();
                identity.Outfit = r.ReadByte();
                identity.IsGuard = r.ReadBoolean();
                identity.FaceRecordId = r.ReadInt32();
                identity.Name = r.ReadString();
                identities[Key(sender, id)] = identity;
            }

            scratchSeen.Clear();
            int stateCount = r.ReadInt32();
            for (int i = 0; i < stateCount; i++)
            {
                uint id = r.ReadUInt32();
                Vector3 position = CoopEnemyNet.ReadVector3(r);
                float yaw = r.ReadSingle();
                bool idle = r.ReadBoolean();

                ulong key = Key(sender, id);
                scratchSeen.Add(key);
                if (killed.Contains(key))
                    continue;

                CoopTownNpc standIn;
                if (!standIns.TryGetValue(key, out standIn) || standIn == null)
                {
                    // Can't show someone until their identity arrives (a couple of seconds at most)
                    Identity identity;
                    if (!identities.TryGetValue(key, out identity))
                        continue;

                    standIn = CreateStandIn(sender, id, identity, position, yaw);
                    if (standIn == null)
                        continue;
                    standIns[key] = standIn;
                }

                standIn.SetTarget(position, yaw, idle);
            }

            ForgetUnlisted(sender, scratchSeen);
        }

        // Missing from their latest report = gone
        static void ForgetUnlisted(uint owner, HashSet<ulong> listed)
        {
            scratchKeys.Clear();
            foreach (ulong key in standIns.Keys)
            {
                if ((uint)(key >> 32) == owner && !listed.Contains(key))
                    scratchKeys.Add(key);
            }
            foreach (ulong key in scratchKeys)
            {
                Remove(standIns[key]);
                standIns.Remove(key);
            }

            scratchKeys.Clear();
            foreach (ulong key in identities.Keys)
            {
                if ((uint)(key >> 32) == owner && !listed.Contains(key))
                    scratchKeys.Add(key);
            }
            foreach (ulong key in scratchKeys)
            {
                identities.Remove(key);
                killed.Remove(key);
            }
        }

        // Players who stopped reporting left town (or the session); remove their crowd
        static void DropSilentPlayers()
        {
            List<uint> silent = null;
            foreach (KeyValuePair<uint, float> entry in lastHeard)
            {
                if (Time.unscaledTime > entry.Value + SilenceTimeout)
                {
                    if (silent == null)
                        silent = new List<uint>();
                    silent.Add(entry.Key);
                }
            }
            if (silent == null)
                return;

            scratchSeen.Clear();
            foreach (uint owner in silent)
            {
                lastHeard.Remove(owner);
                ForgetUnlisted(owner, scratchSeen);
            }
        }

        static CoopTownNpc CreateStandIn(uint owner, uint id, Identity identity, Vector3 position, float yaw)
        {
            DaggerfallLocation location = GameManager.Instance.StreamingWorld.CurrentPlayerLocationObject;
            CityNavigation navigation = location != null ? location.GetComponent<CityNavigation>() : null;
            if (!DaggerfallUnity.Instance.Option_MobileNPCPrefab)
                return null;

            // In town: parent to the town; on the road (traveller): to the open world
            Transform parent = location != null ? location.transform : GameObjectHelper.GetBestParent();

            try
            {
                // Same prefab as DFU's crowd, set up as PopulationManager does
                GameObject go = GameObjectHelper.InstantiatePrefab(
                    DaggerfallUnity.Instance.Option_MobileNPCPrefab.gameObject, "CoopMobileNPC", parent, Vector3.zero);

                MobilePersonNPC npc = go.GetComponent<MobilePersonNPC>();
                MobilePersonMotor motor = go.GetComponent<MobilePersonMotor>();
                motor.cityNavigation = navigation;
                motor.enabled = false;      // moves where its owner's game says, not by its own AI
                npc.Motor = motor;
                npc.Asset = motor.MobileAsset;

                go.transform.position = position;
                go.transform.rotation = Quaternion.Euler(0f, yaw, 0f);

                npc.CoopSetPerson((Races)identity.Race, (Genders)identity.Gender, identity.Outfit, identity.IsGuard, identity.FaceRecordId, identity.Name);

                // Adjust billboard position for actual size, as PopulationManager does
                Vector2 size = npc.Asset.GetSize();
                if (Mathf.Abs(size.y - 2f) > 0.1f)
                    npc.Asset.transform.Translate(0, (size.y - 2f) * 0.52f, 0);

                CoopTownNpc standIn = go.AddComponent<CoopTownNpc>();
                standIn.Init(owner, id, npc);
                return standIn;
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[CoopTownSync] Could not create a townsperson: {e.Message}");
                return null;
            }
        }

        // ------------------------------------------------------------------
        // Murder
        // ------------------------------------------------------------------

        // Killed another player's townsperson. DFU handled the crime here; the owner's game must remove the
        // person too or they'd keep walking.
        public static void ReportKill(CoopTownNpc standIn)
        {
            ulong key = Key(standIn.Owner, standIn.Id);
            killed.Add(key);
            standIns.Remove(key);
            Remove(standIn);

            if (area == "")
                return;

            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(area);
            w.Write(standIn.Owner);
            w.Write(standIn.Id);
            CoopEnemyNet.SendToServer(EnemyMsg.TownKill, ms);
        }

        public static void ClientOnKill(BinaryReader r)
        {
            r.ReadUInt32();     // killer
            string killArea = r.ReadString();
            uint owner = r.ReadUInt32();
            uint id = r.ReadUInt32();
            if (killArea != area || area == "" || owner != CoopEnemyNet.LocalNetId)
                return;

            // What DFU does to a murdered townsperson: disabled until its pool slot recycles
            foreach (KeyValuePair<MobilePersonNPC, uint> entry in myIds)
            {
                if (entry.Value == id && entry.Key != null && entry.Key.Motor != null)
                {
                    entry.Key.Motor.gameObject.SetActive(false);
                    break;
                }
            }
        }

        // ------------------------------------------------------------------
        // Host side: just pass it on, saying who it came from
        // ------------------------------------------------------------------

        public static void ServerRelay(uint sender, EnemyMsg relayKind, byte[] payload)
        {
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(sender);
            w.Write(payload);
            CoopEnemyNet.ServerSend(0, relayKind, ms);
        }
    }
}
