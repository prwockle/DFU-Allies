using System.Collections.Generic;
using Mirror;
using UnityEngine;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    // Part of CoopWorldState: the party rest view.
    //
    // One player resting runs the clock for everyone with hourly recovery for all (see "Shared rest" in
    // CoopWorldState). Visible part: once the others agree, every screen goes dark and shows the hours
    // passing, with every player's health, fatigue and magicka bars filling (drawn by PlayerProxySync.RestView).
    //
    // "Rest until healed" has two lengths, chosen by the others when asked:
    //   PLAYER REST - ends when the requester is healed; others get those hours of recovery only.
    //   PARTY REST  - continues until everyone is healed. Only if everyone asked picks it.
    // The requester can wake everybody at any time.
    public partial class CoopWorldState
    {
        public const byte RestModeTimed = 0;    // fixed hours
        public const byte RestModeLoiter = 1;   // fixed hours, awake (no recovery)
        public const byte RestModePlayer = 2;   // until the requester is healed
        public const byte RestModeParty = 3;    // until everyone is

        // Rest window advances the clock 10 minutes at a time
        private const int RestTicksPerHour = 6;

        // Party rest gives up on non-recovering players (something blocks it) after this many hours with no
        // improvement
        private const int RestStallHours = 4;

        private bool sharedRestOn;
        private uint sharedRestPlayer;      // requester
        private byte sharedRestMode;
        private int sharedRestLength;       // hours requested, for fixed-length rests
        private int sharedRestTicks;
        private float sharedRestBegan;
        private float sharedRestLastTick;
        private int sharedRestStalled;

        // Each other player's health + fatigue + magicka at the last hour (-1 = rested): has anyone improved?
        private readonly Dictionary<uint, long> sharedRestTotals = new Dictionary<uint, long>();

        public byte SharedRestMode => sharedRestMode;
        public uint SharedRestPlayer => sharedRestPlayer;
        public int SharedRestHours => sharedRestTicks / RestTicksPerHour;
        public int SharedRestLength => sharedRestLength;
        public bool SharedRestIsMine => sharedRestOn && sharedRestPlayer == GetLocalNetId();

        // This player should see the rest view
        public bool SharedRestShowing
        {
            get
            {
                if (!sharedRestOn || !GameManager.HasInstance || GameManager.Instance.PlayerEntity == null)
                    return false;

                var top = DaggerfallUI.UIManager.TopWindow;

                // Resting player: while their rest window is up (it draws the view itself, see DrawOverRestWindow).
                // Messages on top - a quest's, or the end-of-rest one - aren't covered.
                if (sharedRestPlayer == GetLocalNetId())
                    return top is DaggerfallRestWindow;

                // Others: unless they've opened a menu, or the rest has gone quiet
                return (top == null || top is DaggerfallHUD) && Time.unscaledTime - sharedRestLastTick < 30f;
            }
        }

        // Others agreed (from ResolveAdvanceRequest; arrives just before the requester is told to start)
        [ClientRpc]
        private void RpcRestBegins(uint playerNetId, byte mode, int hours)
        {
            sharedRestOn = true;
            sharedRestPlayer = playerNetId;
            sharedRestMode = mode;
            sharedRestLength = hours;
            sharedRestTicks = 0;
            sharedRestBegan = Time.unscaledTime;
            sharedRestLastTick = Time.unscaledTime;
            sharedRestStalled = 0;
            sharedRestTotals.Clear();
            Debug.Log($"[CoopRest] Rest begins: asked by {PlayerProxySync.RestNameOf(playerNetId)} ({playerNetId}), mode {mode}, {hours} hour(s). This player is {GetLocalNetId()}.");
        }

        // End of the rest window's Draw, for the resting player
        private void DrawOverRestWindow()
        {
            if (!sharedRestOn || sharedRestPlayer != GetLocalNetId())
                return;

            PlayerProxySync mine = CoopSkins.LocalProxy();
            if (mine != null)
                mine.DrawRestViewOverWindow(this);
        }

        // Each clock step of the resting player (recover = an hour passed, recovery handed out)
        private void CountRestTick(uint senderNetId, bool recover)
        {
            if (!sharedRestOn || senderNetId != sharedRestPlayer)
                return;

            sharedRestLastTick = Time.unscaledTime;
            if (!recover)
                sharedRestTicks++;
            else if (senderNetId == GetLocalNetId() && sharedRestMode == RestModeParty)
                NotePartyProgress();
        }

        // Resting player's game, hourly: is anyone still needing rest improving? Only a rise counts (or becoming
        // rested): numbers that merely change, falling, are a rest that isn't working.
        private void NotePartyProgress()
        {
            bool improved = false;
            foreach (PlayerProxySync player in PlayerProxySync.AllPlayers)
            {
                if (player == null || player.isLocalPlayer || !player.CountsForRest)
                    continue;

                long total = player.FullyRested ? -1 : player.StatusHealth + (long)player.StatusFatigue + player.StatusMagicka;
                long before;
                if (!sharedRestTotals.TryGetValue(player.netId, out before) || total > before || (total == -1 && before != -1))
                    improved = true;
                sharedRestTotals[player.netId] = total;
            }

            Debug.Log($"[CoopRest] An hour is up. Improved: {improved}, hours without: {sharedRestStalled}. Showing: {SharedRestShowing}, top: {DaggerfallUI.UIManager.TopWindow?.GetType().Name}. The others as last heard: {RestReport()}");

            if (improved)
                sharedRestStalled = 0;
            else
                sharedRestStalled++;
        }

        // Everyone else's last-known numbers, for the log
        private static string RestReport()
        {
            System.Text.StringBuilder report = new System.Text.StringBuilder();
            foreach (PlayerProxySync player in PlayerProxySync.AllPlayers)
            {
                if (player == null || player.isLocalPlayer)
                    continue;
                report.Append($"{player.StatusName} {player.StatusHealth}/{player.StatusFatigue}/{player.StatusMagicka}"
                    + (player.FullyRested ? " rested" : "") + (player.CountsForRest ? "" : " (not counted)") + "; ");
            }
            return report.ToString();
        }

        // Rest window, when the resting player is healed: continue a rest until healed? (Party rest: yes,
        // while anyone else is still recovering.)
        private bool KeepPartyResting()
        {
            if (!sharedRestOn || sharedRestMode != RestModeParty || sharedRestPlayer != GetLocalNetId())
                return false;
            if (sharedRestStalled >= RestStallHours)
                return false;

            foreach (PlayerProxySync player in PlayerProxySync.AllPlayers)
            {
                if (player != null && !player.isLocalPlayer && player.CountsForRest && !player.FullyRested)
                    return true;
            }
            return false;
        }

        // Rest window, when this player's rest ends for any reason
        private void LocalRestEnd()
        {
            if (!sharedRestOn || sharedRestPlayer != GetLocalNetId())
                return;

            sharedRestOn = false;
            if (isClient)
                CmdRestEnded(sharedRestPlayer);
        }

        [Command(requiresAuthority = false)]
        private void CmdRestEnded(uint playerNetId)
        {
            RpcRestEnded(playerNetId);
        }

        [ClientRpc]
        private void RpcRestEnded(uint playerNetId)
        {
            if (sharedRestPlayer == playerNetId)
                sharedRestOn = false;
        }

        private void UpdateSharedRest()
        {
            if (!sharedRestOn)
                return;

            if (sharedRestPlayer != GetLocalNetId())
            {
                // Resting player left the game
                if (PlayerProxySync.TransformOf(sharedRestPlayer) == null)
                    sharedRestOn = false;
                return;
            }

            if (!GameManager.HasInstance || GameManager.Instance.PlayerEntity == null)
                return;

            // Agreed but never started (cancelled at the same moment)
            if (Time.unscaledTime - sharedRestBegan > 1f
                && GameManager.Instance.PlayerEntity.CurrentRestMode == DaggerfallRestWindow.RestModes.Selection)
            {
                LocalRestEnd();
                return;
            }

            // Rest window and its STOP button are under the dark screen, so the view has its own button.
            // (Escape and the rest key still end it, as in the window.)
            if (SharedRestShowing && Time.unscaledTime - sharedRestBegan > 0.5f
                && Input.GetMouseButtonUp(0) && PlayerProxySync.RestWakeButtonHit())
            {
                DaggerfallRestWindow window = DaggerfallUI.UIManager.TopWindow as DaggerfallRestWindow;
                if (window != null)
                {
                    DaggerfallUI.Instance.PlayOneShot(DaggerfallWorkshop.SoundClips.ButtonClick);
                    window.CoopStopRest();
                }
            }
        }
    }
}
