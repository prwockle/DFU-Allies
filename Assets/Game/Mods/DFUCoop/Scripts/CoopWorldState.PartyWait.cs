using Mirror;
using UnityEngine;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    // Part of CoopWorldState: resuming from a co-op save, the host's WAITING FOR THE PARTY window
    // (CoopLoadWaitWindow) is mirrored on every other screen until the host begins.
    public partial class CoopWorldState
    {
        [SyncVar] private bool partyWaiting;

        // Game clock of the host's co-op save, which the others' saves are compared with
        [SyncVar] private long partyWaitSeconds;

        // This screen's copy has been closed (host began, Esc, unstick): it doesn't come back for the same wait.
        // Cleared when the wait is seen to be over, ready for the next.
        private bool partyWaitOver;

        public bool PartyWaiting => partyWaiting;
        public bool PartyWaitOver => partyWaitOver;
        public long PartyWaitSeconds => partyWaitSeconds;

        // Host only
        public void ServerSetPartyWaiting(bool on, long seconds)
        {
            if (!isServer)
                return;

            bool was = partyWaiting;
            partyWaiting = on;
            partyWaitSeconds = on ? seconds : 0;
            Debug.Log($"[CoopLoad] Party waiting: {on} (was {was}).");

            // The flag above can reach a screen late or not at all; this is what ends the others' windows
            if (was && !on)
                RpcPartyWaitEnded();
        }

        [ClientRpc]
        private void RpcPartyWaitEnded()
        {
            if (isServer)
                return;
            Debug.Log("[CoopLoad] The host's party wait is over.");
            partyWaitOver = true;
            CoopLoadClientWaitWindow.CloseIfOpen();
        }

        // Local copy of the window went away, however it did
        public void ClientPartyWaitClosed()
        {
            partyWaitOver = true;
        }

        // Everyone but the host: own copy of the window once at the HUD (it closes itself when the host is done)
        void UpdatePartyWait()
        {
            if (!isClient || isServer)
                return;

            if (!partyWaiting)
            {
                partyWaitOver = false;
                return;
            }

            if (partyWaitOver || CoopLoadClientWaitWindow.IsOpen)
                return;
            if (DaggerfallUI.UIManager.TopWindow is DaggerfallHUD)
            {
                Debug.Log("[CoopLoad] Showing the host's party wait window.");
                DaggerfallUI.UIManager.PushWindow(new CoopLoadClientWaitWindow(DaggerfallUI.UIManager));
            }
        }
    }
}
