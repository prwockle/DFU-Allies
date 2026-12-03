using System.Collections.Generic;
using UnityEngine;
using DaggerfallConnect;
using DaggerfallConnect.Arena2;
using DaggerfallConnect.Utility;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.MagicAndEffects;
using DaggerfallWorkshop.Game.Serialization;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    // Teleport To Ally (Thaumaturgy, see CoopSpells): pick a companion and arrive beside them, anywhere -
    // same room, wilderness, a shop across the province, a dungeon.
    //
    // Works like Teleport returning to its anchor: the companion's game sends their exact position (the save
    // game record), this game goes there (loading the building, dungeon or terrain on the way), then steps
    // the caster aside.
    //
    // Not into/out of Purgatory, and not to someone between lives.
    public class CoopTeleportToAlly : BaseEntityEffect
    {
        public static readonly string EffectKey = "Coop-TeleportToAlly";

        bool done;

        public override void SetProperties()
        {
            properties.Key = EffectKey;
            properties.AllowedTargets = TargetTypes.CasterOnly;
            properties.AllowedElements = ElementTypes.Magic;
            properties.AllowedCraftingStations = MagicCraftingStations.SpellMaker;
            properties.ShowSpellIcon = false;
            properties.MagicSkill = DFCareer.MagicSkills.Thaumaturgy;
        }

        public override string GroupName => CoopSpells.TeleportToAllyName;
        public override TextFile.Token[] SpellMakerDescription => SpellBookDescription;
        public override TextFile.Token[] SpellBookDescription => CoopSpells.Describe(
            CoopSpells.TeleportToAllyName,
            "Choose a companion, and arrive at their",
            "side, wherever in the world they are.");

        public override void MagicRound()
        {
            base.MagicRound();
            if (done)
                return;
            done = true;

            if (caster == null || !GameManager.HasInstance || caster != GameManager.Instance.PlayerEntityBehaviour)
                return;
            CoopTeleport.ChooseAndGo();
        }
    }

    // Teleport Ally (Thaumaturgy): the other way round - pick a companion and call them to this spot. They are
    // asked first (see PlayerProxySync.RpcSummoned).
    public class CoopTeleportAlly : BaseEntityEffect
    {
        public static readonly string EffectKey = "Coop-TeleportAlly";

        bool done;

        public override void SetProperties()
        {
            properties.Key = EffectKey;
            properties.AllowedTargets = TargetTypes.CasterOnly;
            properties.AllowedElements = ElementTypes.Magic;
            properties.AllowedCraftingStations = MagicCraftingStations.SpellMaker;
            properties.ShowSpellIcon = false;
            properties.MagicSkill = DFCareer.MagicSkills.Thaumaturgy;
        }

        public override string GroupName => CoopSpells.TeleportAllyName;
        public override TextFile.Token[] SpellMakerDescription => SpellBookDescription;
        public override TextFile.Token[] SpellBookDescription => CoopSpells.Describe(
            CoopSpells.TeleportAllyName,
            "Choose a companion, and call them to",
            "your side, wherever in the world they are.");

        public override void MagicRound()
        {
            base.MagicRound();
            if (done)
                return;
            done = true;

            if (caster == null || !GameManager.HasInstance || caster != GameManager.Instance.PlayerEntityBehaviour)
                return;
            CoopTeleport.ChooseAndSummon();
        }
    }

    // Teleport To Exit: the Ancestor's spell, free; as the tele2exit console command
    public class CoopTeleportToExit : BaseEntityEffect
    {
        public static readonly string EffectKey = "Coop-TeleportToExit";

        bool done;

        public override void SetProperties()
        {
            properties.Key = EffectKey;
            properties.AllowedTargets = TargetTypes.CasterOnly;
            properties.AllowedElements = ElementTypes.Magic;
            properties.AllowedCraftingStations = MagicCraftingStations.SpellMaker;
            properties.ShowSpellIcon = false;
            properties.MagicSkill = DFCareer.MagicSkills.Thaumaturgy;
        }

        public override string GroupName => CoopSpells.TeleportToExitName;
        public override TextFile.Token[] SpellMakerDescription => SpellBookDescription;
        public override TextFile.Token[] SpellBookDescription => CoopSpells.Describe(
            CoopSpells.TeleportToExitName,
            "Carries you to the way out of the",
            "dungeon you are in, at once.");

        public override void MagicRound()
        {
            base.MagicRound();
            if (done)
                return;
            done = true;

            if (caster == null || !GameManager.HasInstance || caster != GameManager.Instance.PlayerEntityBehaviour)
                return;
            CoopTeleport.ToDungeonExit();
        }
    }

    public static class CoopTeleport
    {
        static PlayerPositionData_v1 pending;

        // To the dungeon's entrance marker, as the tele2exit console command does
        public static void ToDungeonExit()
        {
            GameManager game = GameManager.Instance;
            PlayerEnterExit playerEnterExit = game.PlayerEnterExit;
            if (playerEnterExit == null || !playerEnterExit.IsPlayerInsideDungeon || playerEnterExit.Dungeon == null
                || playerEnterExit.Dungeon.StartMarker == null)
            {
                DaggerfallUI.AddHUDText("There is no dungeon exit near.");
                return;
            }

            CharacterController controller = game.PlayerController;
            bool wasEnabled = controller != null && controller.enabled;
            if (controller != null)
                controller.enabled = false;
            game.PlayerObject.transform.position = playerEnterExit.Dungeon.StartMarker.transform.position + Vector3.up * 0.5f;
            if (controller != null)
                controller.enabled = wasEnabled;
            DaggerfallUI.AddHUDText("You are carried to the way out.");
        }

        // Companion list; picking one asks them to come here
        public static void ChooseAndSummon()
        {
            PlayerProxySync me = CoopSkins.LocalProxy();
            if (me == null || CoopSpawnRedirect.InPurgatory)
            {
                DaggerfallUI.AddHUDText("There is no one to call.");
                return;
            }

            List<PlayerProxySync> others = new List<PlayerProxySync>();
            foreach (PlayerProxySync player in PlayerProxySync.AllPlayers)
            {
                if (player != null && !player.isLocalPlayer)
                    others.Add(player);
            }
            if (others.Count == 0)
            {
                DaggerfallUI.AddHUDText("There is no one to call.");
                return;
            }

            DaggerfallListPickerWindow picker = new DaggerfallListPickerWindow(DaggerfallUI.UIManager, DaggerfallUI.UIManager.TopWindow);
            foreach (PlayerProxySync player in others)
                picker.ListBox.AddItem(string.IsNullOrEmpty(player.StatusName) ? "A companion" : player.StatusName);
            picker.OnItemPicked += (index, name) =>
            {
                picker.CloseWindow();
                if (index >= 0 && index < others.Count && others[index] != null)
                    me.SummonAlly(others[index]);
            };
            DaggerfallUI.UIManager.PushWindow(picker);
        }

        // Companion list; picking one asks their game for their position
        public static void ChooseAndGo()
        {
            PlayerProxySync me = CoopSkins.LocalProxy();
            if (me == null)
            {
                DaggerfallUI.AddHUDText("There is no one to go to.");
                return;
            }
            if (CoopSpawnRedirect.InPurgatory)
            {
                DaggerfallUI.AddHUDText("The spell finds no way out of this room.");
                return;
            }

            List<PlayerProxySync> others = new List<PlayerProxySync>();
            foreach (PlayerProxySync player in PlayerProxySync.AllPlayers)
            {
                if (player != null && !player.isLocalPlayer)
                    others.Add(player);
            }
            if (others.Count == 0)
            {
                DaggerfallUI.AddHUDText("There is no one to go to.");
                return;
            }

            DaggerfallListPickerWindow picker = new DaggerfallListPickerWindow(DaggerfallUI.UIManager, DaggerfallUI.UIManager.TopWindow);
            foreach (PlayerProxySync player in others)
                picker.ListBox.AddItem(string.IsNullOrEmpty(player.StatusName) ? "A companion" : player.StatusName);
            picker.OnItemPicked += (index, name) =>
            {
                picker.CloseWindow();
                if (index >= 0 && index < others.Count && others[index] != null)
                    me.AskPositionFor(others[index]);
            };
            DaggerfallUI.UIManager.PushWindow(picker);
        }

        // Companion's game, asked for their position: the record Teleport returns to
        public static string DescribeHere()
        {
            if (!GameManager.HasInstance || CoopSpawnRedirect.InPurgatory)
                return "";
            PlayerProxySync me = CoopSkins.LocalProxy();
            if (me != null && me.IsAwaitingRespawn)
                return "";
            SerializablePlayer serializable = GameManager.Instance.PlayerObject.GetComponent<SerializablePlayer>();
            if (serializable == null || GameManager.Instance.PlayerEnterExit.IsRespawning)
                return "";
            return SaveLoadManager.Serialize(typeof(PlayerPositionData_v1), serializable.GetPlayerPositionData());
        }

        // Answer received: go there
        public static void GoTo(string where, string name)
        {
            if (string.IsNullOrEmpty(where))
            {
                DaggerfallUI.AddHUDText((string.IsNullOrEmpty(name) ? "They" : name) + " cannot be reached just now.");
                return;
            }

            PlayerPositionData_v1 anchor = SaveLoadManager.Deserialize(typeof(PlayerPositionData_v1), where) as PlayerPositionData_v1;
            GameManager game = GameManager.Instance;
            SerializablePlayer serializable = game.PlayerObject.GetComponent<SerializablePlayer>();
            PlayerEnterExit playerEnterExit = game.PlayerEnterExit;
            if (anchor == null || serializable == null || playerEnterExit == null || CoopSpawnRedirect.InPurgatory)
                return;

            DaggerfallUI.AddHUDText("You step through to " + (string.IsNullOrEmpty(name) ? "your companion" : name) + ".");

            if (SameInterior(anchor, playerEnterExit))
            {
                serializable.RestorePosition(anchor);
                StepAside();
                return;
            }

            // As Teleport does: align the outside world, unload the current place, load theirs
            if (anchor.worldContext == WorldContext.Interior)
                game.StreamingWorld.RestoreWorldCompensationHeight(anchor.worldCompensation.y);
            else
                game.StreamingWorld.RestoreWorldCompensationHeight(0);

            if (!playerEnterExit.IsPlayerInside)
                SaveLoadManager.CacheScene(game.StreamingWorld.SceneName);
            else if (playerEnterExit.IsPlayerInsideBuilding)
                SaveLoadManager.CacheScene(playerEnterExit.Interior.name);
            else
                playerEnterExit.TransitionDungeonExteriorImmediate();

            pending = anchor;
            PlayerEnterExit.OnRespawnerComplete += Arrived;
            playerEnterExit.RestorePositionHelper(anchor, false, true);
            if (anchor.insideBuilding)
                playerEnterExit.BuildingDiscoveryData = anchor.buildingDiscoveryData;
            DaggerfallUI.Instance.FadeBehaviour.FadeHUDFromBlack();
        }

        static void Arrived()
        {
            PlayerEnterExit.OnRespawnerComplete -= Arrived;
            PlayerPositionData_v1 anchor = pending;
            pending = null;
            if (anchor == null || !GameManager.HasInstance)
                return;

            GameManager game = GameManager.Instance;
            SerializablePlayer serializable = game.PlayerObject.GetComponent<SerializablePlayer>();
            if (serializable != null)
                serializable.RestorePosition(anchor);
            game.PlayerEnterExit.PlayerTeleportedIntoDungeon = anchor.insideDungeon;
            if (!game.PlayerEnterExit.IsPlayerInside)
                SaveLoadManager.RestoreCachedScene(game.StreamingWorld.SceneName);
            else if (game.PlayerEnterExit.IsPlayerInsideBuilding)
                SaveLoadManager.RestoreCachedScene(game.PlayerEnterExit.Interior.name);
            StepAside();
        }

        // Already in the same building or dungeon: just a short move
        static bool SameInterior(PlayerPositionData_v1 anchor, PlayerEnterExit playerEnterExit)
        {
            if (!playerEnterExit.IsPlayerInside)
                return false;
            DFPosition theirs = MapsFile.WorldCoordToMapPixel(anchor.worldPosX, anchor.worldPosZ);
            DFPosition mine = GameManager.Instance.PlayerGPS.CurrentMapPixel;
            if (theirs.X != mine.X || theirs.Y != mine.Y)
                return false;
            if (playerEnterExit.IsPlayerInsideBuilding && anchor.insideBuilding)
                return anchor.buildingDiscoveryData.buildingKey == playerEnterExit.BuildingDiscoveryData.buildingKey;
            return playerEnterExit.IsPlayerInsideDungeon && anchor.insideDungeon;
        }

        // Exact spot would overlap them: step to one side where there's room and floor
        static void StepAside()
        {
            GameManager game = GameManager.Instance;
            CharacterController controller = game.PlayerController;
            Transform player = game.PlayerObject.transform;
            int mask = Physics.DefaultRaycastLayers;
            int playerLayer = LayerMask.NameToLayer("Player");
            if (playerLayer >= 0)
                mask &= ~(1 << playerLayer);

            Vector3[] ways = { player.right, -player.right, -player.forward, player.forward };
            foreach (Vector3 way in ways)
            {
                Vector3 spot = player.position + way * 1.2f;
                if (Physics.Raycast(player.position, way, 1.5f, mask, QueryTriggerInteraction.Ignore))
                    continue;
                RaycastHit ground;
                if (!Physics.Raycast(spot + Vector3.up * 0.5f, Vector3.down, out ground, 3f, mask, QueryTriggerInteraction.Ignore))
                    continue;

                bool wasEnabled = controller.enabled;
                controller.enabled = false;
                player.position = new Vector3(spot.x, ground.point.y + controller.height * 0.5f + 0.1f, spot.z);
                controller.enabled = wasEnabled;
                game.PlayerMotor.FixStanding();
                return;
            }
        }
    }
}
