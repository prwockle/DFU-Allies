using System.Collections.Generic;
using System.IO;
using Mirror;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Items;
using DaggerfallWorkshop.Game.Serialization;
using DaggerfallWorkshop.Game.UserInterfaceWindows;
using DaggerfallWorkshop.Utility;

namespace CoopMod
{
    // Container sync: fixed loot containers hold the same items for every player, and what one takes is
    // gone for all. Covers shop shelves, house containers and dungeon treasure piles (incl. pile sprite).
    // Started as shop sync, hence the name.
    //
    // DFU fills these randomly per game (shelves on first open each day, piles at dungeon layout). Here the
    // first game to report a container sets it for everyone. Host remembers every reported container per
    // place and sends them to arriving players; later changes (item taken, daily restock) are reported
    // the same way.
    //
    // No DFU loot/shop code is hooked. Inside a building or dungeon, each container is compared once a
    // second with its last synced state. Matched by LoadID (derived from block and position, so identical
    // in every game). Corpses and player-dropped piles are included so late arrivals find earlier ones
    // (live sync for those is elsewhere).
    //
    // Host toggle: "Enable Shop Sync" on CoopWorldState.
    public static class CoopShopSync
    {
        const float CheckInterval = 1f;
        const float ReplyTimeout = 3f;

        // Fingerprint of an empty container with no stock date
        const int EmptySignature = 0;

        class Shelf
        {
            public ulong LoadId;
            public int StockedDate;
            public int Signature;       // contents fingerprint, see Signature()
            public int TextureArchive;  // treasure piles only: sprite
            public int TextureRecord;
            public byte[] Items;        // gzipped JSON of ItemData_v1[]; empty = nothing left

            // Corpses and dropped piles aren't part of the place: late arrivals must build them from scratch
            public byte Kind;
            public Vector3 Position;
            public string EntityName = "";
            public bool IsEnemyClass;
        }

        const byte KindFixed = 0;       // shelf, house container or treasure pile: every game has it
        const byte KindCorpse = 1;
        const byte KindDropped = 2;
        const byte KindPlayerCorpse = 3;    // dead player's body: shared whether or not enemies are

        // LoadIDs of local corpses that are dead players (see CoopWorldState.RpcSpawnCorpse)
        public static readonly HashSet<ulong> PlayerCorpses = new HashSet<ulong>();

        // ---- host side ----

        static readonly Dictionary<string, Dictionary<ulong, Shelf>> serverPlaces = new Dictionary<string, Dictionary<ulong, Shelf>>();

        public static void ServerClear()
        {
            serverPlaces.Clear();
        }

        // Player entered a place: send all known containers for it.
        // Always answer, even if empty - the player waits for this before reporting their own.
        public static void ServerOnEnter(uint sender, BinaryReader r)
        {
            string place = r.ReadString();

            Dictionary<ulong, Shelf> shelves;
            List<Shelf> known = serverPlaces.TryGetValue(place, out shelves) ? new List<Shelf>(shelves.Values) : new List<Shelf>();
            ServerSendShelves(sender, place, true, known);
        }

        // A game filled or changed a container: store it and pass it on
        public static void ServerOnShelf(uint sender, BinaryReader r)
        {
            string place = r.ReadString();
            Shelf shelf = ReadShelf(r);

            Dictionary<ulong, Shelf> shelves;
            if (!serverPlaces.TryGetValue(place, out shelves))
            {
                shelves = new Dictionary<ulong, Shelf>();
                serverPlaces.Add(place, shelves);
            }

            // Older day's stock never replaces newer
            Shelf known;
            if (shelves.TryGetValue(shelf.LoadId, out known) && known.StockedDate > shelf.StockedDate)
                return;

            shelves[shelf.LoadId] = shelf;
            ServerSendShelves(0, place, false, new List<Shelf> { shelf });
        }

        static void ServerSendShelves(uint target, string place, bool isEnterReply, List<Shelf> shelves)
        {
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(place);
            w.Write(isEnterReply);
            w.Write(shelves.Count);
            foreach (Shelf shelf in shelves)
                WriteShelf(w, shelf);
            CoopEnemyNet.ServerSend(target, EnemyMsg.ShopShelves, ms);
        }

        // ---- client side ----

        static string currentPlace = "";
        static bool gotReply;
        static float enteredAt;
        static float nextCheck;

        // Each container's state when last synced with the host
        static readonly Dictionary<ulong, int> syncedSignatures = new Dictionary<ulong, int>();
        static readonly HashSet<ulong> seenThisPass = new HashSet<ulong>();
        static readonly HashSet<ulong> seenHere = new HashSet<ulong>();     // since entering
        static readonly List<ulong> scratchIds = new List<ulong>();

        static bool SyncOn
        {
            get
            {
                return CoopWorldState.Instance != null
                    && CoopWorldState.Instance.ShopSyncEnabled
                    && NetworkClient.isConnected
                    && NetworkClient.localPlayer != null;
            }
        }

        // Every frame (from CoopEnemySync)
        public static void ClientTick()
        {
            string place = SyncOn ? ComputePlaceKey() : "";
            if (place != currentPlace)
            {
                currentPlace = place;
                syncedSignatures.Clear();
                seenHere.Clear();
                gotReply = false;
                enteredAt = Time.unscaledTime;
                nextCheck = Time.unscaledTime;

                if (place != "")
                {
                    MemoryStream ms = new MemoryStream();
                    BinaryWriter w = new BinaryWriter(ms);
                    w.Write(place);
                    CoopEnemyNet.SendToServer(EnemyMsg.ShopEnter, ms);
                }
            }

            if (currentPlace == "" || Time.unscaledTime < nextCheck)
                return;

            // Host's data first, so it isn't overwritten by this game's random contents. If the host stays
            // silent, carry on after a moment.
            if (!gotReply && Time.unscaledTime < enteredAt + ReplyTimeout)
                return;

            nextCheck = Time.unscaledTime + CheckInterval;
            ReportChanges();
        }

        static string ComputePlaceKey()
        {
            if (!GameManager.HasInstance || !SaveLoadManager.HasInstance || SaveLoadManager.Instance.LoadInProgress)
                return "";

            PlayerEnterExit enterExit = GameManager.Instance.PlayerEnterExit;
            PlayerGPS gps = GameManager.Instance.PlayerGPS;
            if (enterExit == null || gps == null)
                return "";

            // Dead player is nowhere, though DFU still says "inside the dungeon" after tearing it down (death
            // cutscene, title screen, Purgatory). Reporting from there would mark every seen container as gone.
            if (!GameManager.Instance.StateManager.GameInProgress || CoopSpawnRedirect.InPurgatory)
                return "";
            if (GameManager.Instance.PlayerDeath != null && GameManager.Instance.PlayerDeath.DeathInProgress)
                return "";

            if (enterExit.IsPlayerInsideDungeon)
                return enterExit.Dungeon != null ? "D:" + gps.CurrentMapID : "";
            if (enterExit.IsPlayerInsideBuilding)
                return enterExit.Interior != null ? "B:" + gps.CurrentMapID + ":" + enterExit.BuildingDiscoveryData.buildingKey : "";
            return "";
        }

        // Corpse only means the same to everyone if its enemy was shared
        static bool SharedEnemies
        {
            get { return CoopWorldState.Instance != null && CoopWorldState.Instance.EnemySyncEnabled; }
        }

        static bool IsSynced(DaggerfallLoot loot)
        {
            if (loot == null || loot.LoadID == 0)
                return false;

            // Locked Loot Containers opened chest with the same LoadID in every game
            if (CoopChests.IsSharedOpenChest(loot))
                return true;

            // Player corpses and dropped piles: live sync keeps them matched while everyone's here; stored here
            // for late arrivals
            if (loot.customDrop)
                return loot.ContainerType == LootContainerTypes.DroppedLoot
                    || (loot.ContainerType == LootContainerTypes.CorpseMarker && (SharedEnemies || PlayerCorpses.Contains(loot.LoadID)));

            switch (loot.ContainerType)
            {
                case LootContainerTypes.RandomTreasure:
                    return true;
                case LootContainerTypes.ShopShelves:
                case LootContainerTypes.HouseContainers:
                    return loot.stockedDate > 0;    // not filled yet, nothing to share
                default:
                    return false;
            }
        }

        // Just built from another game's data: already in sync; don't send back unless this player changes it
        public static void MarkInStep(DaggerfallLoot loot)
        {
            if (loot == null || loot.LoadID == 0 || currentPlace == "")
                return;
            syncedSignatures[loot.LoadID] = Signature(loot);
            seenHere.Add(loot.LoadID);
        }

        // Re-request all of this place's containers from the host and hold local reports until the answer
        // arrives. For containers that appeared here which the host may have newer contents for.
        public static void RequestAgain()
        {
            if (currentPlace == "")
                return;

            gotReply = false;
            enteredAt = Time.unscaledTime;
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(currentPlace);
            CoopEnemyNet.SendToServer(EnemyMsg.ShopEnter, ms);
        }

        // Upload every container filled or changed since last sync, and report treasure piles that are gone
        // (DFU removes emptied piles)
        static void ReportChanges()
        {
            seenThisPass.Clear();
            foreach (DaggerfallLoot loot in new List<DaggerfallLoot>(ActiveGameObjectDatabase.GetActiveLoot()))
            {
                if (!IsSynced(loot))
                    continue;

                seenThisPass.Add(loot.LoadID);
                seenHere.Add(loot.LoadID);

                int signature = Signature(loot);
                int synced;
                if (syncedSignatures.TryGetValue(loot.LoadID, out synced) && synced == signature)
                    continue;

                syncedSignatures[loot.LoadID] = signature;
                Upload(loot.LoadID, loot.stockedDate, signature, loot.TextureArchive, loot.TextureRecord, loot.Items, loot);
            }

            // Only containers this game has seen here can be reported gone
            scratchIds.Clear();
            foreach (ulong id in seenHere)
            {
                int synced;
                if (!seenThisPass.Contains(id) && syncedSignatures.TryGetValue(id, out synced) && synced != EmptySignature)
                    scratchIds.Add(id);
            }
            foreach (ulong id in scratchIds)
            {
                syncedSignatures[id] = EmptySignature;
                Upload(id, 0, EmptySignature, 0, 0, null, null);
            }
        }

        static void Upload(ulong loadId, int stockedDate, int signature, int archive, int record, ItemCollection items, DaggerfallLoot source)
        {
            try
            {
                Shelf shelf = new Shelf();
                shelf.LoadId = loadId;
                shelf.StockedDate = stockedDate;
                shelf.Signature = signature;
                shelf.TextureArchive = archive;
                shelf.TextureRecord = record;
                if (source != null && source.customDrop)
                {
                    if (source.ContainerType != LootContainerTypes.CorpseMarker)
                        shelf.Kind = KindDropped;
                    else
                        shelf.Kind = PlayerCorpses.Contains(loadId) ? KindPlayerCorpse : KindCorpse;
                    shelf.Position = source.transform.position;
                    shelf.EntityName = source.entityName ?? "";
                    shelf.IsEnemyClass = source.isEnemyClass;
                }
                shelf.Items = (items == null || items.Count == 0)
                    ? new byte[0]
                    : CoopQuestSync.Compress(SaveLoadManager.Serialize(typeof(ItemData_v1[]), items.SerializeItems(), false));

                MemoryStream ms = new MemoryStream();
                BinaryWriter w = new BinaryWriter(ms);
                w.Write(currentPlace);
                WriteShelf(w, shelf);
                CoopEnemyNet.SendToServer(EnemyMsg.ShopShelf, ms);
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[CoopShopSync] Could not upload container {loadId}: {e}");
            }
        }

        // Host sent containers for a place (everyone gets them; only players there care).
        // Includes echoes of our own reports, which matters when two players reported the same container
        // at once: the host's last-accepted version is what everyone must end up with.
        public static void ClientOnShelves(BinaryReader r)
        {
            string place = r.ReadString();
            bool isEnterReply = r.ReadBoolean();
            if (place != currentPlace || currentPlace == "")
                return;

            if (isEnterReply)
                gotReply = true;

            int count = r.ReadInt32();
            bool changedOpenContainer = false;
            for (int i = 0; i < count; i++)
                changedOpenContainer |= ApplyShelf(ReadShelf(r));

            // Redraw if the player is looking into one of them now
            if (changedOpenContainer)
            {
                DaggerfallInventoryWindow window = DaggerfallUI.UIManager.TopWindow as DaggerfallInventoryWindow;
                if (window != null)
                    window.Refresh(false);
            }
        }

        // true if this changed the container the player has open
        static bool ApplyShelf(Shelf shelf)
        {
            DaggerfallLoot loot = null;
            foreach (DaggerfallLoot candidate in ActiveGameObjectDatabase.GetActiveLoot())
            {
                if (candidate != null && candidate.LoadID == shelf.LoadId)
                {
                    loot = candidate;
                    break;
                }
            }

            if (loot == null)
            {
                // Fixed container missing here (e.g. a pile this player emptied in their own save): skip.
                if (shelf.Kind == KindFixed)
                    return false;

                // Corpse or dropped pile from before this player arrived: build it.
                // (Emptied dropped piles are gone for good; don't rebuild.)
                bool hasItems = shelf.Items != null && shelf.Items.Length > 0;
                if ((shelf.Kind == KindDropped && !hasItems) || (shelf.Kind == KindCorpse && !SharedEnemies))
                    return false;

                loot = CreateLoose(shelf);
                if (loot == null)
                    return false;
            }

            // Local copy already has a newer day's stock, or matches the host
            if (loot.stockedDate > shelf.StockedDate)
                return false;
            if (Signature(loot) == shelf.Signature && SameSprite(loot, shelf))
            {
                syncedSignatures[loot.LoadID] = shelf.Signature;
                return false;
            }

            try
            {
                // Host's items, by identity
                Dictionary<int, List<DaggerfallUnityItem>> incoming = new Dictionary<int, List<DaggerfallUnityItem>>();
                if (shelf.Items != null && shelf.Items.Length > 0)
                {
                    string json = CoopQuestSync.Decompress(shelf.Items);
                    ItemData_v1[] data = (ItemData_v1[])SaveLoadManager.Deserialize(typeof(ItemData_v1[]), json);

                    ItemCollection temp = new ItemCollection();
                    temp.DeserializeItems(data);
                    for (int i = 0; i < temp.Count; i++)
                    {
                        DaggerfallUnityItem item = temp.GetItem(i);
                        int key = ItemKey(item);
                        List<DaggerfallUnityItem> list;
                        if (!incoming.TryGetValue(key, out list))
                        {
                            list = new List<DaggerfallUnityItem>();
                            incoming.Add(key, list);
                        }
                        list.Add(item);
                    }
                }

                // Keep matching local items so an open loot window stays valid (usually only one item differs)
                List<DaggerfallUnityItem> local = new List<DaggerfallUnityItem>();
                for (int i = 0; i < loot.Items.Count; i++)
                    local.Add(loot.Items.GetItem(i));

                foreach (DaggerfallUnityItem item in local)
                {
                    List<DaggerfallUnityItem> list;
                    if (incoming.TryGetValue(ItemKey(item), out list) && list.Count > 0)
                        list.RemoveAt(list.Count - 1);
                    else
                        loot.Items.RemoveItem(item);
                }

                // Items the host has that this game lacks. They arrive with another game's UIDs; give them fresh
                // ones so they can't clash with this player's items.
                foreach (List<DaggerfallUnityItem> list in incoming.Values)
                {
                    foreach (DaggerfallUnityItem item in list)
                    {
                        item.AssignNewUID();
                        loot.Items.AddItem(item, ItemCollection.AddPosition.Back, true);
                    }
                }

                if (shelf.StockedDate > 0)
                    loot.stockedDate = shelf.StockedDate;

                if (loot.ContainerType == LootContainerTypes.RandomTreasure)
                    ApplySprite(loot, shelf);

                // In sync now; don't echo it back
                syncedSignatures[loot.LoadID] = Signature(loot);

                DaggerfallInventoryWindow inventory = DaggerfallUI.Instance.InventoryWindow;
                bool isOpen = inventory != null && inventory.LootTarget == loot
                    && DaggerfallUI.UIManager.TopWindow is DaggerfallInventoryWindow;

                // DFU removes emptied treasure and dropped piles; do the same for ones emptied elsewhere.
                // (Corpses stay, empty or not.)
                bool removable = loot.ContainerType == LootContainerTypes.RandomTreasure
                    || loot.ContainerType == LootContainerTypes.DroppedLoot;
                if (removable && loot.Items.Count == 0 && !isOpen)
                {
                    syncedSignatures[loot.LoadID] = EmptySignature;
                    GameObjectHelper.RemoveLootContainer(loot);
                }

                return isOpen || DaggerfallUI.UIManager.TopWindow is DaggerfallTradeWindow;
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[CoopShopSync] Could not apply container {shelf.LoadId}: {e}");
                return false;
            }
        }

        // Build a corpse or dropped pile another game made before this player arrived, the same way live sync
        // does (see CoopEnemySync.CreateCorpse and RpcSpawnDroppedLoot). Starts empty; caller fills it.
        static DaggerfallLoot CreateLoose(Shelf shelf)
        {
            try
            {
                PlayerEnterExit enterExit = GameManager.Instance.PlayerEnterExit;
                Transform parent;
                if (enterExit.IsPlayerInsideDungeon)
                    parent = enterExit.Dungeon.transform;
                else if (enterExit.IsPlayerInsideBuilding)
                    parent = enterExit.Interior.transform;
                else
                    return null;

                bool corpse = shelf.Kind == KindCorpse || shelf.Kind == KindPlayerCorpse;
                if (shelf.Kind == KindPlayerCorpse)
                    PlayerCorpses.Add(shelf.LoadId);
                DaggerfallLoot loot = GameObjectHelper.CreateLootContainer(
                    corpse ? LootContainerTypes.CorpseMarker : LootContainerTypes.DroppedLoot,
                    corpse ? InventoryContainerImages.Corpse2 : InventoryContainerImages.Chest,
                    shelf.Position,
                    parent,
                    shelf.TextureArchive,
                    shelf.TextureRecord,
                    shelf.LoadId,
                    null,
                    false);     // position is already the original's final one

                loot.customDrop = true;
                loot.playerOwned = !corpse;
                loot.entityName = shelf.EntityName ?? "";
                loot.isEnemyClass = shelf.IsEnemyClass;
                loot.WorldContext = enterExit.WorldContext;
                return loot;
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[CoopShopSync] Could not create container {shelf.LoadId}: {e.Message}");
                return null;
            }
        }

        static bool SameSprite(DaggerfallLoot loot, Shelf shelf)
        {
            return loot.ContainerType != LootContainerTypes.RandomTreasure
                || shelf.TextureArchive == 0
                || (loot.TextureArchive == shelf.TextureArchive && loot.TextureRecord == shelf.TextureRecord);
        }

        // Give a treasure pile the sprite the first game picked
        static void ApplySprite(DaggerfallLoot loot, Shelf shelf)
        {
            if (SameSprite(loot, shelf))
                return;

            Billboard billboard = loot.GetComponent<Billboard>();
            if (billboard == null)
                return;     // replaced by a mod's 3D model; leave it

            billboard.SetMaterial(shelf.TextureArchive, shelf.TextureRecord);
            loot.TextureArchive = shelf.TextureArchive;
            loot.TextureRecord = shelf.TextureRecord;

            // Sprite heights differ: re-seat on the floor
            GameObjectHelper.AlignBillboardToGround(loot.gameObject, billboard.Summary.Size, 4);
        }

        // Item identity, ignoring UID
        static int ItemKey(DaggerfallUnityItem item)
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 31 + (int)item.ItemGroup;
                hash = hash * 31 + item.TemplateIndex;
                hash = hash * 31 + item.stackCount;
                hash = hash * 31 + item.nativeMaterialValue;
                hash = hash * 31 + item.currentCondition;
                hash = hash * 31 + item.value;
                return hash;
            }
        }

        // Contents fingerprint identical across games: item identities only, not UIDs or order.
        static int Signature(DaggerfallLoot loot)
        {
            unchecked
            {
                int hash = loot.stockedDate * 7919 + loot.Items.Count * 104729;
                for (int i = 0; i < loot.Items.Count; i++)
                    hash += ItemKey(loot.Items.GetItem(i));
                return hash;
            }
        }

        // ---- wire format ----

        static void WriteShelf(BinaryWriter w, Shelf shelf)
        {
            w.Write(shelf.LoadId);
            w.Write(shelf.StockedDate);
            w.Write(shelf.Signature);
            w.Write(shelf.TextureArchive);
            w.Write(shelf.TextureRecord);
            CoopEnemyNet.WriteBytes(w, shelf.Items);
            w.Write(shelf.Kind);
            CoopEnemyNet.Write(w, shelf.Position);
            w.Write(shelf.EntityName ?? "");
            w.Write(shelf.IsEnemyClass);
        }

        static Shelf ReadShelf(BinaryReader r)
        {
            Shelf shelf = new Shelf();
            shelf.LoadId = r.ReadUInt64();
            shelf.StockedDate = r.ReadInt32();
            shelf.Signature = r.ReadInt32();
            shelf.TextureArchive = r.ReadInt32();
            shelf.TextureRecord = r.ReadInt32();
            shelf.Items = CoopEnemyNet.ReadBytes(r);
            shelf.Kind = r.ReadByte();
            shelf.Position = CoopEnemyNet.ReadVector3(r);
            shelf.EntityName = r.ReadString();
            shelf.IsEnemyClass = r.ReadBoolean();
            return shelf;
        }
    }
}
