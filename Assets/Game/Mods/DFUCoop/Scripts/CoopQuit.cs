using Mirror;
using UnityEngine;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterfaceWindows;
using DaggerfallWorkshop.Game.Utility;

namespace CoopMod
{
    // EXIT in the Esc menu: leave the session, unload the world and go back to the title menu (as after a
    // death). The title menu's own EXIT closes the game, and a fresh host or join starts clean from there.
    public static class CoopQuit
    {
        public static void Hook()
        {
            DaggerfallPauseOptionsWindow.CoopQuitToMenu = ToTitleMenu;
        }

        public static bool ToTitleMenu()
        {
            if (!GameManager.HasInstance || GameManager.Instance.StartGameBehaviour == null)
                return false;

            Debug.Log("[CoopQuit] EXIT: leaving the session and going back to the title menu.");

            // Session first: the others must see this player leave, and the voice relay must come down
            NetworkManager manager = NetworkManager.singleton;
            if (manager != null)
            {
                if (NetworkServer.active && NetworkClient.active)
                    manager.StopHost();
                else if (NetworkServer.active)
                    manager.StopServer();
                else if (NetworkClient.active)
                    manager.StopClient();
            }

            GameManager.Instance.StartGameBehaviour.StartMethod = StartGameBehaviour.StartMethods.TitleMenu;
            return true;
        }
    }
}
