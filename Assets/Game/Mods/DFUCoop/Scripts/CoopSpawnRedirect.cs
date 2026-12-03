using UnityEngine;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.Questing;
using DaggerfallWorkshop.Game.Utility;
using DaggerfallWorkshop.Utility;

namespace CoopMod
{
    // Sends every new character to Purgatory (CoopPurgatory) instead of the vanilla start.
    // Loaded/classic saves untouched - only StartMethods.NewCharacter is redirected.
    public class CoopSpawnRedirect : MonoBehaviour
    {
        public const string RoomName = "CoopPurgatory";
        public const string SpawnPointName = "SpawnPoint";

        public const string TutorialQuestName = "_TUTOR__";
        public const string MainQuestStarterName = "_BRISIEN";

        // Main quest starter's opening scroll (waking up in Privateer's Hold)
        public const int MainQuestIntroMessageId = 1025;
        public static CoopSpawnRedirect Instance;

        // Local player held in Purgatory: no DFU world parent active.
        public static bool InPurgatory
        {
            get
            {
                if (!GameManager.HasInstance || GameManager.Instance.PlayerEnterExit == null)
                    return false;

                PlayerEnterExit playerEnterExit = GameManager.Instance.PlayerEnterExit;
                return IsOff(playerEnterExit.ExteriorParent) && IsOff(playerEnterExit.InteriorParent) && IsOff(playerEnterExit.DungeonParent);
            }
        }

        private static bool IsOff(GameObject parent)
        {
            return parent == null || !parent.activeSelf;
        }

        // The player is in or beside Purgatory's room, whatever the world around them is doing. A save made in
        // the room brings back the dungeon it was left from, switched on, for a few frames before the room
        // takes over (see HoldIfSavedInRoom): InPurgatory is not true yet, but nothing there is the dungeon.
        private static Transform roomSpawn;
        private static float nextRoomLook;

        public static bool NearRoom
        {
            get
            {
                if (!GameManager.HasInstance || GameManager.Instance.PlayerObject == null)
                    return false;

                if (roomSpawn == null)
                {
                    if (Time.unscaledTime < nextRoomLook)
                        return false;
                    nextRoomLook = Time.unscaledTime + 1f;

                    GameObject room = GameObject.Find(RoomName);
                    roomSpawn = room != null ? room.transform.Find(SpawnPointName) : null;
                    if (roomSpawn == null)
                        return false;
                }

                return Vector3.Distance(GameManager.Instance.PlayerObject.transform.position, roomSpawn.position) <= RoomReach;
            }
        }

        void Awake()
        {
            Instance = this;
            Debug.Log("[CoopSpawnRedirect] Awake");

            // Hosting, joining and their menus: handled by the lobby
            CoopLobby.EnsureExists();
            CoopFamiliar.EnsureExists();
            CoopMods.Hook();
            CoopLoadingNotice.EnsureExists();
            CoopQuit.Hook();

            // Purgatory's geometry, built from the player's own game files once they're readable
            CoopPurgatoryRoom.EnsureExists();

            // Quest foes due while in Purgatory wait until the player is back in the world
            FoeSpawner.CoopHoldSpawns = () => InPurgatory;

            // New-game cinematics play on leaving Purgatory, not on entering
            DaggerfallWorkshop.Game.UserInterfaceWindows.StartNewGameWizard.CoopDeferCinematics = names =>
            {
                if (GameObject.Find(RoomName) == null)
                    return false;
                CoopSpawnHelper.HoldCinematics(names);
                return true;
            };
        }

        // FloatingOrigin caches the last map pixel and shifts the whole world when it changes. Our raw teleport
        // into Purgatory doesn't update it, so the next real teleport (out) looks like a huge bogus jump.
        // Force FloatingOrigin to re-baseline right after our teleport.
        private static readonly System.Reflection.MethodInfo floatingOriginInitializeMethod =
            typeof(FloatingOrigin).GetMethod("Initialize", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        public static void ResyncFloatingOrigin()
        {
            if (FloatingOrigin.instance == null)
            {
                Debug.LogWarning("[CoopSpawnRedirect] ResyncFloatingOrigin: FloatingOrigin.instance is null.");
                return;
            }
            if (floatingOriginInitializeMethod == null)
            {
                Debug.LogWarning("[CoopSpawnRedirect] ResyncFloatingOrigin: could not find FloatingOrigin.Initialize via reflection.");
                return;
            }

            var before = GameManager.Instance.PlayerGPS != null ? GameManager.Instance.PlayerGPS.CurrentMapPixel : null;
            Debug.Log($"[CoopSpawnRedirect] Resyncing FloatingOrigin. Player pos: {GameManager.Instance.PlayerObject.transform.position}, CurrentMapPixel before: {(before != null ? $"{before.X},{before.Y}" : "null")}");

            floatingOriginInitializeMethod.Invoke(FloatingOrigin.instance, null);

            var lastField = typeof(FloatingOrigin).GetField("lastMapPixel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var currentField = typeof(FloatingOrigin).GetField("currentMapPixel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var last = lastField?.GetValue(FloatingOrigin.instance) as DaggerfallConnect.Utility.DFPosition;
            var current = currentField?.GetValue(FloatingOrigin.instance) as DaggerfallConnect.Utility.DFPosition;
            Debug.Log($"[CoopSpawnRedirect] After resync - lastMapPixel: {(last != null ? $"{last.X},{last.Y}" : "?")}, currentMapPixel: {(current != null ? $"{current.X},{current.Y}" : "?")}");
        }

        // Purgatory isn't a dungeon, but the game may still think the player is in the last one (Privateer's
        // Hold, or where they died) with its water level - swimming and drowning in Purgatory. Reset it.
        void Update()
        {
            if (!InPurgatory)
                return;
            PlayerEnterExit playerEnterExit = GameManager.Instance.PlayerEnterExit;
            playerEnterExit.blockWaterLevel = 10000;
            if (playerEnterExit.IsPlayerSwimming)
                playerEnterExit.IsPlayerSwimming = false;
            LevitateMotor levitateMotor = GameManager.Instance.PlayerMotor.GetComponent<LevitateMotor>();
            if (levitateMotor != null && levitateMotor.IsSwimming)
                levitateMotor.IsSwimming = false;
        }

        void OnEnable()
        {
            Debug.Log("[CoopSpawnRedirect] OnEnable - subscribing to StartGameBehaviour.OnStartGame");
            StartGameBehaviour.OnStartGame += OnStartGame;
            DaggerfallWorkshop.Game.Serialization.SaveLoadManager.OnLoad += OnGameLoaded;
        }

        void OnDisable()
        {
            StartGameBehaviour.OnStartGame -= OnStartGame;
            DaggerfallWorkshop.Game.Serialization.SaveLoadManager.OnLoad -= OnGameLoaded;
        }

        // Save made in Purgatory. The game rebuilds the last place it knows (the dungeon left for Purgatory)
        // and restores the saved spot - which is in Purgatory, with that place switched on around it. Bonfire
        // and Prenni'dine only recognise Purgatory with the world off, so switch it off again.
        public const float RoomReach = 80f;

        private void OnGameLoaded(DaggerfallWorkshop.Game.Serialization.SaveData_v1 saveData)
        {
            CoopPurgatoryRoom.EnsureBuilt();
            StartCoroutine(HoldIfSavedInRoom());
        }

        private System.Collections.IEnumerator HoldIfSavedInRoom()
        {
            // Game finishes restoring the player over the next few frames
            float waited = 0f;
            while (waited < 3f)
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
                if (InPurgatory)
                    yield break;

                GameObject room = GameObject.Find(RoomName);
                Transform spawnPoint = room != null ? room.transform.Find(SpawnPointName) : null;
                if (spawnPoint == null || GameManager.Instance.PlayerEnterExit.IsRespawning)
                    continue;
                if (Vector3.Distance(GameManager.Instance.PlayerObject.transform.position, spawnPoint.position) > RoomReach)
                    continue;

                Vector3 position = GameManager.Instance.PlayerObject.transform.position;
                Quaternion rotation = GameManager.Instance.PlayerObject.transform.rotation;
                Debug.Log("[CoopSpawnRedirect] The save was made in the room: back into it.");
                GameManager.Instance.StreamingWorld.suppressWorld = true;
                GameManager.Instance.PlayerEnterExit.DisableAllParents();
                MovePlayerTo(position, rotation);
                yield break;
            }
        }

        private void OnStartGame(object sender, System.EventArgs e)
        {
            StartGameBehaviour startGame = sender as StartGameBehaviour;
            Debug.Log($"[CoopSpawnRedirect] OnStartGame fired. LastStartMethod: {(startGame != null ? startGame.LastStartMethod.ToString() : "null sender")}");

            if (startGame == null || startGame.LastStartMethod != StartGameBehaviour.StartMethods.NewCharacter)
                return;

            // Floor must exist before the player is put on it
            CoopPurgatoryRoom.EnsureBuilt();

            GameObject room = GameObject.Find(RoomName);
            if (room == null)
            {
                Debug.LogError($"[CoopSpawnRedirect] Could not find '{RoomName}' in the scene - leaving player at default start.");
                return;
            }

            Transform spawnPoint = room.transform.Find(SpawnPointName);
            if (spawnPoint == null)
            {
                Debug.LogError($"[CoopSpawnRedirect] '{RoomName}' has no child named '{SpawnPointName}' - leaving player at default start.");
                return;
            }

            // Stop the streaming world loading terrain around wherever it last thought the player was
            GameManager.Instance.StreamingWorld.suppressWorld = true;
            GameManager.Instance.PlayerEnterExit.DisableAllParents();
            CoopSpawnHelper.CancelDeparture();

            MovePlayerTo(spawnPoint.position, spawnPoint.rotation);

            // StartNewCharacter just started two quests with Privateer's Hold text: the tutorial and the main quest
            // starter ("you wake in a cave" scroll). Neither has run yet. Hold both until the player leaves
            // Purgatory (see CoopSpawnHelper).
            foreach (ulong uid in QuestMachine.Instance.FindQuests(TutorialQuestName))
                QuestMachine.Instance.RemoveQuest(uid);
            foreach (ulong uid in QuestMachine.Instance.FindQuests(MainQuestStarterName))
                QuestMachine.Instance.RemoveQuest(uid);
        }

        // Safety net: some dungeon layouts fling/damage the player just after placement (block colliders still
        // settling). Disable collision and damage for the window, hold the player at the known-good spot,
        // then restore everything and re-apply once more.
        public void ProtectAndReposition(Vector3 position, Quaternion rotation, float windowSeconds)
        {
            StartCoroutine(ProtectedWindowRoutine(position, rotation, windowSeconds));
        }

        private System.Collections.IEnumerator ProtectedWindowRoutine(Vector3 position, Quaternion rotation, float windowSeconds)
        {
            var playerEntity = GameManager.Instance.PlayerEntity;
            var levitateMotor = GameManager.Instance.PlayerMotor.GetComponent<LevitateMotor>();
            bool previousNoClip = playerEntity.NoClipMode;
            bool previousLevitating = levitateMotor != null && levitateMotor.IsLevitating;

            SetNoClip(true, playerEntity, levitateMotor);
            GameManager.Instance.PlayerObject.transform.position = position;
            GameManager.Instance.PlayerObject.transform.rotation = rotation;

            yield return new WaitForSeconds(windowSeconds);

            Debug.Log($"[CoopSpawnRedirect] Ending protected window. Current pos: {GameManager.Instance.PlayerObject.transform.position}, reapplying: {position}");

            GameManager.Instance.PlayerObject.transform.position = position;
            GameManager.Instance.PlayerObject.transform.rotation = rotation;
            SetNoClip(previousNoClip || previousLevitating ? previousNoClip : false, playerEntity, levitateMotor);
            if (levitateMotor != null)
                levitateMotor.IsLevitating = previousLevitating;
        }

        private static void SetNoClip(bool on, PlayerEntity playerEntity, LevitateMotor levitateMotor)
        {
            playerEntity.NoClipMode = on;
            if (levitateMotor != null)
                levitateMotor.IsLevitating = on;
            GameManager.Instance.PlayerController.gameObject.layer =
                on ? LayerMask.NameToLayer("NoclipLayer") : LayerMask.NameToLayer("Player");
        }

        // Run something a few seconds after actually arriving at a start: world loaded, screen faded in, and
        // not on top of another window. (Otherwise start text shows while the place is still loading.)
        public void AfterArrival(float seconds, System.Action then)
        {
            StartCoroutine(AfterArrivalRoutine(seconds, then));
        }

        private System.Collections.IEnumerator AfterArrivalRoutine(float seconds, System.Action then)
        {
            // Start only begins this frame
            yield return null;
            yield return null;

            float waited = 0f;
            while (waited < 120f && StillArriving())
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }

            yield return new WaitForSecondsRealtime(seconds);

            waited = 0f;
            while (waited < 60f && !(DaggerfallUI.UIManager.TopWindow is DaggerfallWorkshop.Game.UserInterfaceWindows.DaggerfallHUD))
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }

            if (then != null)
                then();
        }

        private static bool StillArriving()
        {
            GameManager game = GameManager.Instance;
            // (Starting straight into a dungeon leaves the outside world off and "starting up" permanently)
            if (game.StreamingWorld != null && game.StreamingWorld.IsInit && !game.StreamingWorld.suppressWorld)
                return true;
            if (game.PlayerEnterExit != null && game.PlayerEnterExit.IsRespawning)
                return true;
            return DaggerfallUI.Instance.FadeBehaviour != null && DaggerfallUI.Instance.FadeBehaviour.FadeInProgress;
        }

        public static void MovePlayerTo(Vector3 position, Quaternion rotation)
        {
            CharacterController controller = GameManager.Instance.PlayerController;
            GameObject playerObject = GameManager.Instance.PlayerObject;

            // Safe-teleport pattern: disable the controller while moving it, as DFU's TeleportToCoordinates does,
            // so physics doesn't fight the move.
            bool wasEnabled = controller.enabled;
            controller.enabled = false;
            playerObject.transform.position = position;
            playerObject.transform.rotation = rotation;
            controller.enabled = wasEnabled;

            ResyncFloatingOrigin();
        }
    }
}
