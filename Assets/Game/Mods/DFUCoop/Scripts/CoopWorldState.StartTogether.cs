using Mirror;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    // Part of CoopWorldState: leaving Purgatory together.
    //
    // Whoever picks a start at the bonfire can bring the others still in Purgatory. Each is asked in their own
    // game; those who accept go to the exact same place (a random start's place is picked once by the
    // chooser - see CoopSpawnHelper.Choose).
    public partial class CoopWorldState
    {
        // Others still in Purgatory who could come along
        public static bool OthersInRoom()
        {
            foreach (PlayerProxySync player in PlayerProxySync.AllPlayers)
            {
                if (player == null || player.isLocalPlayer || player.FamiliarKind != 0 || player.IsAwaitingRespawn)
                    continue;
                if (player.WhereKey.Length == 0)
                    return true;
            }
            return false;
        }

        // Local player chose GO WITH OTHERS
        public static void InviteOthers(CoopSpawnHelper.Destination destination)
        {
            if (Instance == null || NetworkClient.localPlayer == null)
                return;
            string name = GameManager.Instance.PlayerEntity != null ? GameManager.Instance.PlayerEntity.Name : "";
            Instance.CmdInviteToStart(NetworkClient.localPlayer.netId, name ?? "", (byte)destination.Type, destination.Region, destination.MapIndex);
        }

        [Command(requiresAuthority = false)]
        private void CmdInviteToStart(uint leaderNetId, string leaderName, byte type, int region, int mapIndex)
        {
            RpcInviteToStart(leaderNetId, leaderName, type, region, mapIndex);
        }

        [ClientRpc]
        private void RpcInviteToStart(uint leaderNetId, string leaderName, byte type, int region, int mapIndex)
        {
            if (NetworkClient.localPlayer == null || NetworkClient.localPlayer.netId == leaderNetId)
                return;
            // Only those still in Purgatory, not already leaving, not familiars (they follow their own way)
            if (!CoopSpawnRedirect.InPurgatory || CoopSpawnHelper.Departing || CoopFamiliar.Active)
                return;

            CoopSpawnHelper.Destination destination = new CoopSpawnHelper.Destination
            {
                Type = (CoopSpawnHelper.StartType)type,
                Region = region,
                MapIndex = mapIndex,
            };

            string who = string.IsNullOrEmpty(leaderName) ? "ANOTHER PLAYER" : leaderName.ToUpper();
            string text = who + " IS SETTING OFF: " + StartName(destination.Type) + ". GO WITH THEM?";

            // The question replaces whatever this player had open at the bonfire
            if (DaggerfallUI.UIManager.TopWindow is SpawnChoicePromptWindow)
                DaggerfallUI.UIManager.PopWindow();

            var uiManager = DaggerfallUI.UIManager;
            DaggerfallMessageBox prompt = new DaggerfallMessageBox(uiManager, DaggerfallMessageBox.CommonMessageBoxButtons.YesNo, text, uiManager.TopWindow);
            prompt.OnButtonClick += (sender, button) =>
            {
                sender.CloseWindow();
                if (button != DaggerfallMessageBox.MessageBoxButtons.Yes)
                {
                    DaggerfallUI.AddHUDText("You stay by the fire.");
                    return;
                }
                CoopSpawnHelper.BeginStart(destination);
            };
            prompt.Show();
        }

        public static string StartName(CoopSpawnHelper.StartType type)
        {
            switch (type)
            {
                case CoopSpawnHelper.StartType.RandomDungeon: return "RANDOM DUNGEON";
                case CoopSpawnHelper.StartType.RandomCity: return "RANDOM CITY";
                case CoopSpawnHelper.StartType.RandomWorld: return "RANDOM WORLD";
                default: return "NORMAL START";
            }
        }
    }
}
