using System.Collections.Generic;
using System.IO;
using Mirror;
using UnityEngine;
using DaggerfallConnect.Utility;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.MagicAndEffects;
using DaggerfallWorkshop.Game.Questing;
using DaggerfallWorkshop.Game.Serialization;
using DaggerfallWorkshop.Utility;

namespace CoopMod
{
    // Enemy sync, client side (host's game runs it too). Tracks this player's area, keeps local enemies
    // matched to the host's roster for it, reports enemies this game owns, moves puppets it doesn't.
    // Overview: CoopEnemyNet.
    //
    // Host toggle: "Enable Enemy Sync" on CoopWorldState. Off = every game keeps private enemies.
    public class CoopEnemySync : MonoBehaviour
    {
        const float ScanInterval = 0.5f;        // scanning for enemies new to this game
        const float SendInterval = 0.1f;        // reporting owned enemies
        const float DespawnDelay = 0.5f;        // see OnEnemyGone
        const float EnterRetryInterval = 5f;    // re-ask if the host never answered
        const int MaxStatesPerMessage = 200;
        const float SimultaneousSpawnWindow = 5f;   // see YieldQuestFoesTo

        // Local ids carry this bit so they never clash with DFU LoadIDs.
        // Bit 62, not 63: ids become LoadIDs, which saves store as signed Int64 (bit 63 = OverflowException).
        const ulong LocalIdBit = 1UL << 62;

        public static CoopEnemySync Instance { get; private set; }

        // Look for new enemies on the next frame instead of the next half second (guards called on a crime can
        // arrest their man before the regular look comes round: the others must see them first)
        public static void ScanSoon()
        {
            if (Instance != null)
                Instance.nextScan = 0f;
        }

        enum Phase
        {
            Idle,       // not in a shared area
            Waiting,    // told host our area, waiting for its roster
            Active,     // matched to host
        }

        string area = "";
        Phase phase = Phase.Idle;
        float enterSentAt;

        readonly Dictionary<ulong, CoopEnemy> tracked = new Dictionary<ulong, CoopEnemy>();
        readonly List<KeyValuePair<ulong, float>> pendingDespawns = new List<KeyValuePair<ulong, float>>();
        readonly List<ulong> scratchIds = new List<ulong>();
        uint nextLocalId = 1;
        float nextScan;
        float nextSend;

        // Created on first session start; lives for the rest of the run
        public static void EnsureExists()
        {
            if (Instance != null)
                return;

            GameObject go = new GameObject("CoopEnemySync");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<CoopEnemySync>();
        }

        void Awake()
        {
            EnemyEntity.CoopSetHealthOverride = HandleEnemySetHealth;
            EnemyDeath.OnEnemyDeath += HandleEnemyDeath;
            DaggerfallMissile.CoopOnLaunched = HandleMissileLaunched;
            EntityEffectManager.CoopOnAssignBundle = HandleAssignBundle;
        }

        void OnDestroy()
        {
            EnemyEntity.CoopSetHealthOverride = null;
            EnemyDeath.OnEnemyDeath -= HandleEnemyDeath;
            DaggerfallMissile.CoopOnLaunched = null;
            EntityEffectManager.CoopOnAssignBundle = null;
            if (Instance == this)
                Instance = null;
        }

        static bool SyncOn
        {
            get
            {
                return CoopWorldState.Instance != null
                    && CoopWorldState.Instance.EnemySyncEnabled
                    && NetworkClient.isConnected
                    && NetworkClient.localPlayer != null;
            }
        }

        static uint Me
        {
            get { return CoopEnemyNet.LocalNetId; }
        }

        void Update()
        {
            if (NetworkServer.active)
                CoopEnemyServer.Tick();

            // Shop sync has its own switch; only borrows this Update
            CoopShopSync.ClientTick();
            CoopTownSync.ClientTick();
            CoopQuestSync.ClientTick();
            CoopChests.ClientTick();
            CoopGuards.Tick();
            CoopModSettings.ClientTick();
            CoopDecor.ClientTick();

            string key = SyncOn ? ComputeAreaKey() : "";
            if (key != area)
                ChangeArea(key);

            if (phase == Phase.Waiting && Time.unscaledTime > enterSentAt + EnterRetryInterval)
                SendEnterArea(null);

            if (phase != Phase.Active)
                return;

            if (Time.unscaledTime >= nextScan)
            {
                nextScan = Time.unscaledTime + ScanInterval;
                ScanForNewEnemies();
            }

            if (Time.unscaledTime >= nextSend)
            {
                nextSend = Time.unscaledTime + SendInterval;
                SendStates();
                SendDespawns();
            }
        }

        // ------------------------------------------------------------------
        // Areas
        // ------------------------------------------------------------------

        // Same key = shared enemies: same dungeon, same building, or same map pixel outdoors.
        // Empty key = not in a shared place.
        public static string ComputeAreaKey()
        {
            if (!GameManager.HasInstance || !SaveLoadManager.HasInstance || SaveLoadManager.Instance.LoadInProgress)
                return "";

            GameManager gameManager = GameManager.Instance;
            PlayerEnterExit enterExit = gameManager.PlayerEnterExit;
            PlayerGPS gps = gameManager.PlayerGPS;
            if (enterExit == null || gps == null || !gameManager.StateManager.GameInProgress)
                return "";

            // Purgatory isn't part of the world (and a save made there briefly shows the dungeon it was left
            // from around the room: that must not become the dungeon's roster - it has no enemies)
            if (CoopSpawnRedirect.InPurgatory || CoopSpawnRedirect.NearRoom)
                return "";

            // The same place gives the same string again: a dozen callers ask every frame, so the text is only
            // made when the place changes (nothing is allocated otherwise)
            int kind, a, b = 0;
            if (enterExit.IsPlayerInsideDungeon)
            {
                kind = 0;
                a = gps.CurrentMapID;
            }
            else if (enterExit.IsPlayerInsideBuilding)
            {
                kind = 1;
                a = gps.CurrentMapID;
                b = enterExit.BuildingDiscoveryData.buildingKey;
            }
            else
            {
                DFPosition pixel = gps.CurrentMapPixel;
                kind = 2;
                a = pixel.X;
                b = pixel.Y;
            }

            if (kind != madeKind || a != madeA || b != madeB)
            {
                madeKind = kind;
                madeA = a;
                madeB = b;
                madeKey = kind == 0 ? "D:" + a : kind == 1 ? "B:" + a + ":" + b : "X:" + a + "," + b;
            }
            return madeKey;
        }

        // What the last key was made from
        static int madeKind = -1, madeA, madeB;
        static string madeKey = "";

        // Kinds of key, by their first two characters (ordinal: no culture rules, no allocation)
        public static bool IsExteriorKey(string key) { return key != null && key.Length >= 2 && key[0] == 'X' && key[1] == ':'; }
        public static bool IsBuildingKey(string key) { return key != null && key.Length >= 2 && key[0] == 'B' && key[1] == ':'; }
        public static bool IsDungeonKey(string key) { return key != null && key.Length >= 2 && key[0] == 'D' && key[1] == ':'; }

        // Close enough to share ground items? Same dungeon/building, or outdoors within one map pixel
        // (players side by side are often a pixel apart). Empty key = nowhere.
        public static bool SameArea(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
                return false;
            if (a == b)
                return true;

            int ax, ay, bx, by;
            return TryParsePixel(a, out ax, out ay) && TryParsePixel(b, out bx, out by)
                && Mathf.Abs(ax - bx) <= 1 && Mathf.Abs(ay - by) <= 1;
        }

        // "X:12,34" -> 12, 34, read in place (this runs for every other player, every time anything asks)
        static bool TryParsePixel(string key, out int x, out int y)
        {
            x = y = 0;
            if (!IsExteriorKey(key))
                return false;

            int i = 2;
            if (!ReadInt(key, ref i, out x) || i >= key.Length || key[i] != ',')
                return false;
            i++;
            return ReadInt(key, ref i, out y) && i == key.Length;
        }

        static bool ReadInt(string text, ref int i, out int value)
        {
            value = 0;
            bool negative = i < text.Length && text[i] == '-';
            if (negative)
                i++;

            int start = i;
            while (i < text.Length && text[i] >= '0' && text[i] <= '9')
            {
                value = value * 10 + (text[i] - '0');
                i++;
            }
            if (i == start)
                return false;

            if (negative)
                value = -value;
            return true;
        }

        static string PlaceName()
        {
            PlayerGPS gps = GameManager.HasInstance ? GameManager.Instance.PlayerGPS : null;
            if (gps == null)
                return "";
            string name = gps.HasCurrentLocation ? gps.CurrentLocation.Name + ", " : "";
            return " (" + name + "map " + gps.CurrentMapPixel.X + "," + gps.CurrentMapPixel.Y + ")";
        }

        void ChangeArea(string newKey)
        {
            // Outdoors, crossing a map pixel keeps enemies: ours come along (re-announced in the new area);
            // other players' stay with them.
            bool wasExterior = IsExteriorKey(area);
            List<ulong> taken = new List<ulong>();

            foreach (KeyValuePair<ulong, CoopEnemy> entry in tracked)
            {
                CoopEnemy enemy = entry.Value;
                if (enemy == null)
                    continue;   // destroyed with the dungeon/building just left

                if (wasExterior && !enemy.IsOwner && newKey != "")
                {
                    enemy.Finished = true;
                    enemy.gameObject.SetActive(false);
                    Destroy(enemy.gameObject);
                }
                else
                {
                    if (wasExterior && enemy.IsOwner)
                        taken.Add(enemy.Id);
                    enemy.Release();
                }
            }

            tracked.Clear();
            pendingDespawns.Clear();

            // (With the place's name and map square: the last such line in a log says where a crash happened)
            if (area != "" || newKey != "")
                Debug.Log($"[CoopEnemySync] Area '{area}' -> '{newKey}'{PlaceName()}.");

            area = newKey;
            phase = newKey == "" ? Phase.Idle : Phase.Waiting;
            SendEnterArea(taken);
        }

        void SendEnterArea(List<ulong> taken)
        {
            enterSentAt = Time.unscaledTime;

            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(area);
            CoopEnemyNet.WriteIds(w, taken ?? new List<ulong>());
            CoopEnemyNet.SendToServer(EnemyMsg.EnterArea, ms);
        }

        // ------------------------------------------------------------------
        // Messages from the host
        // ------------------------------------------------------------------

        public void OnMessage(EnemyMsg kind, byte[] payload)
        {
            using (BinaryReader r = new BinaryReader(new MemoryStream(payload)))
            {
                if (kind == EnemyMsg.Reset)
                {
                    OnReset();
                    return;
                }

                // Shop sync shares the channel; not area-based
                if (kind == EnemyMsg.ShopShelves)
                {
                    CoopShopSync.ClientOnShelves(r);
                    return;
                }

                // Townspeople sync too
                if (kind == EnemyMsg.TownStateRelay)
                {
                    CoopTownSync.ClientOnState(r);
                    return;
                }
                if (kind == EnemyMsg.TownKillRelay)
                {
                    CoopTownSync.ClientOnKill(r);
                    return;
                }

                if (kind == EnemyMsg.QuestTasksRelay)
                {
                    CoopQuestSync.ClientOnTasks(r);
                    return;
                }

                if (kind == EnemyMsg.ChestHost)
                {
                    CoopChests.ClientMessage(r);
                    return;
                }

                if (kind == EnemyMsg.ModSettingsTell)
                {
                    CoopModSettings.ClientOnTell(r);
                    return;
                }

                if (kind == EnemyMsg.DecorHost)
                {
                    CoopDecor.ClientMessage(r);
                    return;
                }

                // Relayed as-is: starts with the sender, not the area
                if (kind == EnemyMsg.MissileRelay)
                {
                    OnMissileRelay(r);
                    return;
                }

                // Everything else is per area; ignore other areas
                string key = r.ReadString();
                if (key != area || area == "")
                    return;

                switch (kind)
                {
                    case EnemyMsg.SeedRequest: OnSeedRequest(); break;
                    case EnemyMsg.Roster: OnRoster(r); break;
                    case EnemyMsg.Spawned: OnSpawned(r); break;
                    case EnemyMsg.StateRelay: OnStateRelay(r); break;
                    case EnemyMsg.DamageRelay: OnDamageRelay(r); break;
                    case EnemyMsg.DeathRelay: OnDeathRelay(r); break;
                    case EnemyMsg.Despawned: OnDespawned(r); break;
                    case EnemyMsg.Owner: OnOwner(r); break;
                    case EnemyMsg.EffectRelay: OnEffectRelay(r); break;
                    case EnemyMsg.PacifyRelay: OnPacifyRelay(r); break;
                    case EnemyMsg.PossessRelay: OnPossessRelay(r); break;
                }
            }
        }

        // Host reset (loaded a save). Drop everything and report in again;
        // Update treats the area as new next pass.
        void OnReset()
        {
            foreach (CoopEnemy enemy in tracked.Values)
            {
                if (enemy != null)
                    enemy.Release();
            }
            tracked.Clear();
            pendingDespawns.Clear();
            area = "";
            phase = Phase.Idle;
        }

        // First player here: our game's enemies become everyone's
        void OnSeedRequest()
        {
            if (phase != Phase.Waiting)
                return;

            // Not from a place we have already left (the request can arrive a few frames late): what is here now
            // is not what the host asked about, and it would be remembered as that place's enemies
            if (ComputeAreaKey() != area)
                return;

            List<EnemyRecord> records = new List<EnemyRecord>();
            foreach (GameObject go in new List<GameObject>(ActiveGameObjectDatabase.GetActiveEnemyObjects()))
            {
                CoopEnemy enemy = Track(go, true);
                if (enemy != null)
                    records.Add(enemy.MakeRecord(Me));
            }

            // Matched from here. Set before sending: on the host the reply can arrive during the send.
            phase = Phase.Active;
            nextScan = Time.unscaledTime + ScanInterval;
            Debug.Log($"[CoopEnemySync] First into '{area}': shared {records.Count} enemies.");

            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(area);
            CoopEnemyNet.WriteRecords(w, records);
            CoopEnemyNet.SendToServer(EnemyMsg.Seed, ms);
        }

        // Someone got here first: their enemies replace ours
        void OnRoster(BinaryReader r)
        {
            if (phase != Phase.Waiting)
                return;

            List<EnemyRecord> records = CoopEnemyNet.ReadRecords(r);

            // Quest foes other players already have here
            HashSet<string> othersQuestFoes = new HashSet<string>();
            foreach (EnemyRecord rec in records)
            {
                if (!rec.Dead && rec.Owner != Me && rec.QuestUid != 0 && !string.IsNullOrEmpty(rec.FoeSymbol))
                    othersQuestFoes.Add(rec.QuestUid + ":" + new Symbol(rec.FoeSymbol).Name);
            }

            int removed = 0;
            foreach (GameObject go in new List<GameObject>(ActiveGameObjectDatabase.GetActiveEnemyObjects()))
            {
                if (go == null)
                    continue;

                // Our quest foes stay and get announced next scan -
                // unless a player with the same quest got here first and theirs is already in place
                if (IsQuestFoe(go))
                {
                    string questKey = QuestKeyOf(go);
                    if (questKey == null || !othersQuestFoes.Contains(questKey))
                        continue;
                }

                RemoveLocalEnemy(go);
                removed++;
            }

            int spawned = 0;
            foreach (EnemyRecord rec in records)
            {
                if (!rec.Dead && SpawnFromRecord(rec))
                    spawned++;
            }

            phase = Phase.Active;
            nextScan = Time.unscaledTime + ScanInterval;
            Debug.Log($"[CoopEnemySync] Joined '{area}': replaced {removed} local enemies with {spawned} shared ones.");
        }

        void OnSpawned(BinaryReader r)
        {
            if (phase != Phase.Active)
                return;     // waiting for the roster, which includes these

            foreach (EnemyRecord rec in CoopEnemyNet.ReadRecords(r))
            {
                if (rec.Owner == Me)
                    continue;

                if (rec.QuestUid != 0 && !string.IsNullOrEmpty(rec.FoeSymbol))
                    YieldQuestFoesTo(rec);

                SpawnFromRecord(rec);
            }
        }

        // Same quest foe spawned in two games at once, before either knew. One goes: lower player id keeps theirs.
        void YieldQuestFoesTo(EnemyRecord theirs)
        {
            if (Me < theirs.Owner)
                return;

            string questKey = theirs.QuestUid + ":" + new Symbol(theirs.FoeSymbol).Name;
            List<CoopEnemy> mine = null;
            foreach (CoopEnemy enemy in tracked.Values)
            {
                if (enemy != null && enemy.IsOwner && enemy.QuestKey == questKey
                    && Time.unscaledTime - enemy.TrackedAt < SimultaneousSpawnWindow)
                {
                    if (mine == null)
                        mine = new List<CoopEnemy>();
                    mine.Add(enemy);
                }
            }

            if (mine == null)
                return;

            foreach (CoopEnemy enemy in mine)
            {
                tracked.Remove(enemy.Id);
                pendingDespawns.Add(new KeyValuePair<ulong, float>(enemy.Id, Time.unscaledTime));
                RemoveLocalEnemy(enemy.gameObject);
            }
        }

        void OnStateRelay(BinaryReader r)
        {
            uint sender = r.ReadUInt32();
            if (phase != Phase.Active || sender == Me)
                return;

            foreach (EnemyState state in CoopEnemyNet.ReadStates(r))
            {
                CoopEnemy enemy;
                if (tracked.TryGetValue(state.Id, out enemy) && enemy != null)
                    enemy.ApplyState(state);
            }
        }

        void OnDamageRelay(BinaryReader r)
        {
            ulong id = r.ReadUInt64();
            int amount = r.ReadInt32();

            CoopEnemy enemy;
            if (tracked.TryGetValue(id, out enemy) && enemy != null && enemy.IsOwner)
                enemy.ApplyRemoteDamage(amount);
        }

        void OnDeathRelay(BinaryReader r)
        {
            ulong id = r.ReadUInt64();
            uint owner = r.ReadUInt32();
            byte[] corpse = CoopEnemyNet.ReadBytes(r);

            // Owner's game already handled this normally
            if (owner == Me)
                return;

            CoopEnemy enemy;
            if (tracked.TryGetValue(id, out enemy))
            {
                tracked.Remove(id);
                if (enemy != null)
                {
                    // Foe of a quest this player holds: kill counts for their copy too.
                    // (DFU would notice the death, but the stand-in is disabled before it can.)
                    QuestResourceBehaviour questBehaviour = enemy.GetComponent<QuestResourceBehaviour>();
                    Foe foe = questBehaviour != null ? FindFoe(questBehaviour) : null;
                    if (foe != null)
                        foe.IncrementKills();

                    enemy.DieAsPuppet();
                }
            }

            CreateCorpse(corpse);
        }

        void OnDespawned(BinaryReader r)
        {
            foreach (ulong id in CoopEnemyNet.ReadIds(r))
            {
                CoopEnemy enemy;
                if (!tracked.TryGetValue(id, out enemy))
                    continue;

                if (enemy != null && enemy.IsOwner)
                    continue;   // ours; host just echoing

                tracked.Remove(id);
                if (enemy != null)
                {
                    enemy.Finished = true;
                    enemy.gameObject.SetActive(false);
                    Destroy(enemy.gameObject);
                }
            }
        }

        // ---- possession ----

        // This player possesses an enemy: remove it here and tell the others
        public void Possessed(CoopEnemy enemy)
        {
            if (enemy == null)
                return;
            CoopEnemy current;
            if (tracked.TryGetValue(enemy.Id, out current) && ReferenceEquals(current, enemy))
                tracked.Remove(enemy.Id);
            enemy.Finished = true;

            if (phase != Phase.Active)
                return;
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(area);
            w.Write(enemy.Id);
            CoopEnemyNet.SendToServer(EnemyMsg.Possess, ms);
        }

        // Someone possessed an enemy: remove it here too, owner or not
        void OnPossessRelay(BinaryReader r)
        {
            foreach (ulong id in CoopEnemyNet.ReadIds(r))
            {
                CoopEnemy enemy;
                if (!tracked.TryGetValue(id, out enemy))
                    continue;
                tracked.Remove(id);
                if (enemy != null)
                {
                    enemy.Finished = true;
                    enemy.gameObject.SetActive(false);
                    Destroy(enemy.gameObject);
                }
            }
        }

        void OnOwner(BinaryReader r)
        {
            uint newOwner = r.ReadUInt32();
            bool mine = newOwner == Me;

            foreach (ulong id in CoopEnemyNet.ReadIds(r))
            {
                CoopEnemy enemy;
                if (tracked.TryGetValue(id, out enemy) && enemy != null && enemy.IsOwner != mine && !enemy.Pinned)
                    enemy.SetOwner(mine);
            }
        }

        // ------------------------------------------------------------------
        // Local enemies
        // ------------------------------------------------------------------

        static bool IsQuestFoe(GameObject go)
        {
            DaggerfallEnemy enemy = go.GetComponent<DaggerfallEnemy>();
            return (enemy != null && enemy.QuestSpawn) || go.GetComponent<QuestResourceBehaviour>() != null;
        }

        // Start sharing an existing local enemy, owned by this game.
        // First player in an area keeps the enemy's DFU LoadID where usable.
        CoopEnemy Track(GameObject go, bool keepLoadId)
        {
            if (go == null || go.GetComponent<CoopEnemy>() != null)
                return null;

            DaggerfallEnemy dfEnemy = go.GetComponent<DaggerfallEnemy>();
            if (dfEnemy == null || go.GetComponent<DaggerfallEntityBehaviour>() == null)
                return null;

            ulong id = dfEnemy.LoadID;
            if (!keepLoadId || id == 0 || (id & LocalIdBit) != 0 || tracked.ContainsKey(id))
                id = LocalIdBit | ((ulong)Me << 32) | nextLocalId++;

            CoopEnemy enemy = go.AddComponent<CoopEnemy>();
            // Quest foes change hands like any enemy: every game holding the quest links its stand-in
            // (see CreateShared) and a kill counts for all.
            // A guard of the city watch goes where the player he was called on goes (pinned: never handed to someone
            // else, who has done nothing)
            bool watchman = dfEnemy.MobileUnit != null && dfEnemy.MobileUnit.Enemy.ID == (int)MobileTypes.Knight_CityWatch;
            enemy.Init(id, true, watchman);

            QuestResourceBehaviour questBehaviour = go.GetComponent<QuestResourceBehaviour>();
            if (questBehaviour != null && questBehaviour.QuestUID != 0 && questBehaviour.TargetSymbol != null)
                enemy.SetQuest(questBehaviour.QuestUID, questBehaviour.TargetSymbol.Original, QuestKeyOf(go));

            tracked[id] = enemy;
            return enemy;
        }

        // Quest foes keyed "quest UID:foe name". Players on the same quest (same UID via quest sync)
        // would otherwise each spawn a copy of every foe.
        static string QuestKeyOf(GameObject go)
        {
            QuestResourceBehaviour questBehaviour = go.GetComponent<QuestResourceBehaviour>();
            if (questBehaviour == null || questBehaviour.QuestUID == 0 || questBehaviour.TargetSymbol == null)
                return null;
            return questBehaviour.QuestUID + ":" + questBehaviour.TargetSymbol.Name;
        }

        static Foe FindFoe(QuestResourceBehaviour questBehaviour)
        {
            if (questBehaviour.QuestUID == 0 || questBehaviour.TargetSymbol == null)
                return null;

            Quest quest = QuestMachine.Instance.GetQuest(questBehaviour.QuestUID);
            return quest != null ? quest.GetFoe(questBehaviour.TargetSymbol) : null;
        }

        // Another player's copy of this quest foe already here?
        bool OthersHaveQuestFoe(string questKey)
        {
            if (questKey == null)
                return false;

            foreach (CoopEnemy enemy in tracked.Values)
            {
                if (enemy != null && !enemy.IsOwner && enemy.QuestKey == questKey && enemy.gameObject.activeInHierarchy)
                    return true;
            }
            return false;
        }

        static void RemoveLocalEnemy(GameObject go)
        {
            CoopEnemy enemy = go.GetComponent<CoopEnemy>();
            if (enemy != null)
                enemy.Finished = true;

            // Deactivate first so nothing counts it as an enemy this frame
            go.SetActive(false);
            Destroy(go);
        }

        // Local stand-in for an enemy from the host's roster
        bool SpawnFromRecord(EnemyRecord rec)
        {
            if (tracked.ContainsKey(rec.Id))
                return false;

            try
            {
                GameObject go = GameObjectHelper.CreateEnemy(
                    "CoopEnemy",
                    (MobileTypes)rec.Type,
                    Vector3.zero,
                    (MobileGender)rec.Gender,
                    GameObjectHelper.GetBestParent(),
                    rec.Hostile ? MobileReactions.Hostile : MobileReactions.Passive);

                DaggerfallEnemy dfEnemy = go.GetComponent<DaggerfallEnemy>();
                if (dfEnemy != null)
                    dfEnemy.LoadID = rec.Id;

                CoopEnemy enemy = go.AddComponent<CoopEnemy>();
                enemy.Init(rec.Id, rec.Owner == Me, rec.Pinned);
                enemy.ApplyRecord(rec);
                tracked[rec.Id] = enemy;

                // Another player's quest foe. If this player holds the same quest, the stand-in is their foe too:
                // clicks, damage and death count for their copy.
                if (rec.QuestUid != 0 && !string.IsNullOrEmpty(rec.FoeSymbol))
                {
                    Symbol symbol = new Symbol(rec.FoeSymbol);
                    enemy.SetQuest(rec.QuestUid, rec.FoeSymbol, rec.QuestUid + ":" + symbol.Name);

                    Quest quest = QuestMachine.Instance.GetQuest(rec.QuestUid);
                    Foe foe = quest != null ? quest.GetFoe(symbol) : null;
                    if (foe != null)
                    {
                        QuestResourceBehaviour questBehaviour = go.AddComponent<QuestResourceBehaviour>();
                        questBehaviour.AssignResource(foe);
                        if (dfEnemy != null)
                            dfEnemy.QuestSpawn = true;
                    }
                }

                return true;
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[CoopEnemySync] Could not create shared enemy {rec.Id} of type {rec.Type}: {e.Message}");
                return false;
            }
        }

        // Enemies new to this game since matching: encounters, quest foes, summons, mod spawns.
        // Ours now; tell everyone.
        void ScanForNewEnemies()
        {
            List<EnemyRecord> records = null;
            foreach (GameObject go in new List<GameObject>(ActiveGameObjectDatabase.GetActiveEnemyObjects()))
            {
                if (go == null || go.GetComponent<CoopEnemy>() != null)
                    continue;

                // Shared-quest foe already spawned here by another holder's game: theirs is the real one
                if (OthersHaveQuestFoe(QuestKeyOf(go)))
                {
                    RemoveLocalEnemy(go);
                    continue;
                }

                CoopEnemy enemy = Track(go, false);
                if (enemy == null)
                    continue;

                if (records == null)
                    records = new List<EnemyRecord>();
                records.Add(enemy.MakeRecord(Me));
            }

            if (records == null)
                return;

            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(area);
            CoopEnemyNet.WriteRecords(w, records);
            CoopEnemyNet.SendToServer(EnemyMsg.Spawn, ms);
        }

        void SendStates()
        {
            List<EnemyState> states = null;
            foreach (CoopEnemy enemy in tracked.Values)
            {
                if (enemy == null || !enemy.IsOwner || !enemy.gameObject.activeInHierarchy)
                    continue;

                EnemyState state;
                if (!enemy.CollectState(out state))
                    continue;

                if (states == null)
                    states = new List<EnemyState>();
                states.Add(state);

                if (states.Count >= MaxStatesPerMessage)
                {
                    SendStateBatch(states);
                    states = null;
                }
            }

            if (states != null)
                SendStateBatch(states);
        }

        void SendStateBatch(List<EnemyState> states)
        {
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(area);
            CoopEnemyNet.WriteStates(w, states);
            CoopEnemyNet.SendToServer(EnemyMsg.State, ms);
        }

        // Shared enemy's GameObject destroyed without dying or handover. Puppets: just forget.
        // Owned: tell the others, but deferred - leaving a dungeon destroys its enemies a frame before
        // Update sees the area change, and those must not be reported. ChangeArea discards the pending list.
        public void OnEnemyGone(CoopEnemy enemy)
        {
            CoopEnemy current;
            if (!tracked.TryGetValue(enemy.Id, out current) || !ReferenceEquals(current, enemy))
                return;

            tracked.Remove(enemy.Id);
            if (enemy.IsOwner && phase == Phase.Active)
                pendingDespawns.Add(new KeyValuePair<ulong, float>(enemy.Id, Time.unscaledTime + DespawnDelay));
        }

        void SendDespawns()
        {
            if (pendingDespawns.Count == 0)
                return;

            scratchIds.Clear();
            for (int i = pendingDespawns.Count - 1; i >= 0; i--)
            {
                if (Time.unscaledTime >= pendingDespawns[i].Value)
                {
                    scratchIds.Add(pendingDespawns[i].Key);
                    pendingDespawns.RemoveAt(i);
                }
            }

            if (scratchIds.Count == 0)
                return;

            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(area);
            CoopEnemyNet.WriteIds(w, scratchIds);
            CoopEnemyNet.SendToServer(EnemyMsg.Despawn, ms);
        }

        // ------------------------------------------------------------------
        // Projectiles and spells
        // ------------------------------------------------------------------

        // DaggerfallMissile hook: missile launched here by this player or an owned enemy. Others get a
        // harmless visual copy; hits are decided here.
        static void HandleMissileLaunched(DaggerfallMissile missile, Vector3 position, Vector3 direction)
        {
            CoopEnemySync sync = Instance;
            if (sync == null || sync.phase != Phase.Active || missile == null || missile.Caster == null)
                return;

            ulong enemyId = 0;
            if (missile.Caster != GameManager.Instance.PlayerEntityBehaviour)
            {
                CoopEnemy enemy = missile.Caster.GetComponent<CoopEnemy>();
                if (enemy == null || !enemy.IsOwner)
                    return;
                enemyId = enemy.Id;
            }

            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(sync.area);
            w.Write(enemyId);
            w.Write(missile.IsArrow);
            w.Write((byte)missile.ElementType);
            w.Write((byte)missile.TargetType);
            CoopEnemyNet.Write(w, position);
            CoopEnemyNet.Write(w, direction);
            CoopEnemyNet.SendToServer(EnemyMsg.Missile, ms);
        }

        // Missile from another game: show it here
        void OnMissileRelay(BinaryReader r)
        {
            uint sender = r.ReadUInt32();
            string key = r.ReadString();
            if (sender == Me || key != area || area == "" || phase != Phase.Active)
                return;

            ulong enemyId = r.ReadUInt64();
            bool isArrow = r.ReadBoolean();
            ElementTypes element = (ElementTypes)r.ReadByte();
            TargetTypes targetType = (TargetTypes)r.ReadByte();
            Vector3 position = CoopEnemyNet.ReadVector3(r);
            Vector3 direction = CoopEnemyNet.ReadVector3(r);

            DaggerfallMissile missile = null;
            DaggerfallEntityBehaviour caster = null;

            if (enemyId != 0)
            {
                // From an enemy: use its local stand-in (same missile prefabs)
                CoopEnemy enemy;
                if (!tracked.TryGetValue(enemyId, out enemy) || enemy == null)
                    return;

                caster = enemy.GetComponent<DaggerfallEntityBehaviour>();
                if (isArrow)
                {
                    EnemyAttack attack = enemy.GetComponent<EnemyAttack>();
                    if (attack != null && attack.ArrowMissilePrefab != null)
                        missile = Instantiate(attack.ArrowMissilePrefab);
                }
                else
                {
                    EntityEffectManager effects = enemy.GetComponent<EntityEffectManager>();
                    if (effects != null)
                        missile = effects.InstantiateSpellMissile(element);
                }
            }
            else
            {
                // From the other player
                if (isArrow)
                {
                    WeaponManager weapons = GameManager.Instance.WeaponManager;
                    if (weapons != null && weapons.ArrowMissilePrefab != null)
                        missile = Instantiate(weapons.ArrowMissilePrefab);
                }
                else if (GameManager.Instance.PlayerEffectManager != null)
                {
                    missile = GameManager.Instance.PlayerEffectManager.InstantiateSpellMissile(element);
                }

                // Start an arm's length out so it doesn't hit the shooter's stand-in
                position += direction.normalized * DaggerfallMissile.ArmLength;
            }

            if (missile == null)
                return;

            missile.CoopCosmetic = true;
            if (enemyId == 0)
                missile.CoopIgnoreRoot = PlayerProxySync.TransformOf(sender);
            missile.Caster = caster;
            missile.TargetType = targetType;
            missile.ElementType = element;
            missile.IsArrow = isArrow;
            missile.CustomAimPosition = position;
            missile.CustomAimDirection = direction;
        }

        // EntityEffectManager.AssignBundle hook: our spell on an enemy another game owns. Damage already
        // reaches the owner via the health hook; other effects (paralysis, slow, charm...) only exist on the
        // owner's copy, so send them over.
        static void HandleAssignBundle(EntityEffectManager manager, EntityEffectBundle bundle)
        {
            CoopEnemySync sync = Instance;
            if (sync == null || sync.phase != Phase.Active || manager == null || bundle == null)
                return;
            if (bundle.CasterEntityBehaviour != GameManager.Instance.PlayerEntityBehaviour)
                return;

            CoopEnemy enemy = manager.GetComponent<CoopEnemy>();
            if (enemy == null || enemy.IsOwner)
                return;

            try
            {
                EffectBundleSettings settings = bundle.Settings;
                if (settings.Effects == null)
                    return;

                List<EffectEntry> forwarded = new List<EffectEntry>();
                foreach (EffectEntry effect in settings.Effects)
                {
                    if (!HandledThroughHealth(effect.Key))
                        forwarded.Add(effect);
                }
                if (forwarded.Count == 0)
                    return;

                settings.Effects = forwarded.ToArray();
                settings.LegacyEffects = null;
                string json = SaveLoadManager.Serialize(typeof(EffectBundleSettings), settings, false);

                MemoryStream ms = new MemoryStream();
                BinaryWriter w = new BinaryWriter(ms);
                w.Write(sync.area);
                w.Write(enemy.Id);
                CoopEnemyNet.WriteBytes(w, CoopQuestSync.Compress(json));
                CoopEnemyNet.SendToServer(EnemyMsg.Effect, ms);
            }
            catch (System.Exception e)
            {
                Debug.LogError("[CoopEnemySync] Could not pass a spell on to an enemy's owner: " + e);
            }
        }

        // Health-only effects (already carried by the health hook). Soul trap excluded: it uses the
        // caster's own soul gems on death.
        static bool HandledThroughHealth(string effectKey)
        {
            return string.IsNullOrEmpty(effectKey)
                || effectKey.Contains("Health")
                || effectKey == "Disintegrate"
                || effectKey == "SoulTrap";
        }

        // Another player's spell on an enemy we own
        void OnEffectRelay(BinaryReader r)
        {
            ulong id = r.ReadUInt64();
            byte[] packed = CoopEnemyNet.ReadBytes(r);

            CoopEnemy enemy;
            if (!tracked.TryGetValue(id, out enemy) || enemy == null || !enemy.IsOwner)
                return;

            EntityEffectManager manager = enemy.GetComponent<EntityEffectManager>();
            if (manager == null)
                return;

            try
            {
                string json = CoopQuestSync.Decompress(packed);
                EffectBundleSettings settings = (EffectBundleSettings)SaveLoadManager.Deserialize(typeof(EffectBundleSettings), json);

                // Local player stands in as caster (the real caster isn't an entity here)
                EntityEffectBundle bundle = new EntityEffectBundle(settings, GameManager.Instance.PlayerEntityBehaviour);
                manager.AssignBundle(bundle, AssignBundleFlags.ShowNonPlayerFailures);
            }
            catch (System.Exception e)
            {
                Debug.LogError("[CoopEnemySync] Could not apply another player's spell to enemy " + id + ": " + e);
            }
        }

        // ------------------------------------------------------------------
        // Damage and death
        // ------------------------------------------------------------------

        // EnemyEntity.SetHealth hook. Puppet health = owner's word: our damage is sent to the owner,
        // and a puppet never dies locally.
        static bool HandleEnemySetHealth(EnemyEntity entity, int amount, bool restoreMode)
        {
            if (restoreMode || Instance == null)
                return false;

            DaggerfallEntityBehaviour behaviour = entity.EntityBehaviour;
            if (!behaviour)
                return false;

            CoopEnemy enemy = behaviour.GetComponent<CoopEnemy>();
            if (enemy == null || enemy.IsOwner)
                return false;

            int current = entity.CurrentHealth;
            if (amount < current)
            {
                Instance.SendDamage(enemy.Id, current - amount);

                // Show the hit now; owner's next report corrects it
                entity.CoopSetHealthSilently(Mathf.Max(1, amount));
            }

            return true;
        }

        // Calmed an enemy another game runs: ask the owner to apply it
        public void SendPacify(ulong id)
        {
            if (phase != Phase.Active)
                return;

            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(area);
            w.Write(id);
            CoopEnemyNet.SendToServer(EnemyMsg.Pacify, ms);
        }

        void OnPacifyRelay(BinaryReader r)
        {
            ulong id = r.ReadUInt64();

            CoopEnemy enemy;
            if (tracked.TryGetValue(id, out enemy) && enemy != null && enemy.IsOwner)
                enemy.ApplyRemotePacify();
        }

        void SendDamage(ulong id, int amount)
        {
            if (phase != Phase.Active)
                return;

            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(area);
            w.Write(id);
            w.Write(amount);
            CoopEnemyNet.SendToServer(EnemyMsg.Damage, ms);
        }

        // Enemy finished dying here. If ours, DFU just made its corpse; send a copy so everyone loots the same body.
        void HandleEnemyDeath(object sender, System.EventArgs e)
        {
            EnemyDeath death = sender as EnemyDeath;
            if (death == null || phase != Phase.Active)
                return;

            CoopEnemy enemy = death.GetComponent<CoopEnemy>();
            if (enemy == null || enemy.Finished)
                return;

            enemy.Finished = true;
            tracked.Remove(enemy.Id);
            if (!enemy.IsOwner)
                return;

            DaggerfallEntityBehaviour behaviour = death.GetComponent<DaggerfallEntityBehaviour>();
            DaggerfallLoot loot = behaviour != null ? behaviour.CorpseLootContainer : null;

            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(area);
            w.Write(enemy.Id);
            CoopEnemyNet.WriteBytes(w, PackCorpse(loot));
            CoopEnemyNet.SendToServer(EnemyMsg.Death, ms);
        }

        static byte[] PackCorpse(DaggerfallLoot loot)
        {
            if (loot == null)
                return new byte[0];

            try
            {
                string itemsJson = SaveLoadManager.Serialize(typeof(ItemData_v1[]), loot.Items.SerializeItems(), false);

                MemoryStream ms = new MemoryStream();
                BinaryWriter w = new BinaryWriter(ms);
                w.Write(loot.LoadID);
                w.Write(loot.TextureArchive);
                w.Write(loot.TextureRecord);
                CoopEnemyNet.Write(w, loot.transform.position);
                w.Write(loot.entityName ?? "");
                w.Write(loot.isEnemyClass);
                CoopEnemyNet.WriteBytes(w, CoopQuestSync.Compress(itemsJson));
                return ms.ToArray();
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[CoopEnemySync] Could not pack a corpse: {e}");
                return new byte[0];
            }
        }

        // Rebuild the corpse DFU makes on death, from another player's copy.
        // Same LoadID as the original, so loot-pile sync keeps contents matched.
        static void CreateCorpse(byte[] corpse)
        {
            if (corpse == null || corpse.Length == 0)
                return;

            try
            {
                using (BinaryReader r = new BinaryReader(new MemoryStream(corpse)))
                {
                    ulong loadId = r.ReadUInt64();
                    int archive = r.ReadInt32();
                    int record = r.ReadInt32();
                    Vector3 position = CoopEnemyNet.ReadVector3(r);
                    string entityName = r.ReadString();
                    bool isEnemyClass = r.ReadBoolean();
                    string itemsJson = CoopQuestSync.Decompress(CoopEnemyNet.ReadBytes(r));

                    PlayerEnterExit enterExit = GameManager.Instance.PlayerEnterExit;
                    Transform parent;
                    if (enterExit.IsPlayerInsideDungeon)
                        parent = enterExit.Dungeon.transform;
                    else if (enterExit.IsPlayerInsideBuilding)
                        parent = enterExit.Interior.transform;
                    else
                        parent = GameManager.Instance.StreamingTarget.transform;

                    // Position is already the original's final one
                    DaggerfallLoot loot = GameObjectHelper.CreateLootContainer(
                        LootContainerTypes.CorpseMarker,
                        InventoryContainerImages.Corpse2,
                        position,
                        parent,
                        archive,
                        record,
                        loadId,
                        null,
                        false);

                    loot.customDrop = true;
                    loot.playerOwned = false;
                    loot.entityName = entityName;
                    loot.isEnemyClass = isEnemyClass;
                    loot.WorldContext = enterExit.WorldContext;

                    ItemData_v1[] items = (ItemData_v1[])SaveLoadManager.Deserialize(typeof(ItemData_v1[]), itemsJson);
                    if (items != null)
                        loot.Items.DeserializeItems(items);

                    if (!GameManager.Instance.IsPlayerInside)
                        GameManager.Instance.StreamingWorld.TrackLooseObject(loot.gameObject, true);

                    // Body-fall sound, as the owner's game played it
                    if (DaggerfallUI.Instance.DaggerfallAudioSource)
                        DaggerfallUI.Instance.DaggerfallAudioSource.PlayClipAtPoint(SoundClips.BodyFall, loot.transform.position, 1f);
                }
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[CoopEnemySync] Could not create a shared corpse: {e}");
            }
        }
    }
}
