using System.Collections.Generic;
using Mirror;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    // A joined player whose connection to the host drops: the screen is held still and asks whether to wait.
    //
    // YES: keeps trying the host's address every few seconds and resumes when the player is back in the session
    // (the host starting again with the same address is enough; a host that reloaded a co-op save has its usual
    // waiting window for the party, which comes up as for anyone joining).
    // NO: back to the title menu, as with EXIT.
    //
    // Only a lost connection gets here: Mirror raises NetworkManager.ClientConnectionLost for drops, never for a
    // stop the player asked for (EXIT, leaving from the network menu, quitting). A host never gets it.
    public static class CoopConnectionLost
    {
        // Seen connected as a joined client at the last tick: tells a drop from a failed attempt to connect
        static bool wasConnected;
        static string lastAddress = "";
        static bool lostPending;

        public static bool WindowOpen { get; internal set; }

        public static void Hook()
        {
            NetworkManager.ClientConnectionLost += OnLost;
        }

        public static void Unhook()
        {
            NetworkManager.ClientConnectionLost -= OnLost;
        }

        static void OnLost()
        {
            // (Runs inside Mirror's disconnect handling: only note it, the window comes next frame)
            if (!wasConnected || NetworkServer.active)
                return;

            Debug.Log("[CoopConnection] Lost the connection to " + lastAddress + ".");
            lostPending = true;
        }

        // Every frame, from CoopLobby
        public static void Tick()
        {
            NetworkManager manager = NetworkManager.singleton;
            bool joined = NetworkClient.isConnected && !NetworkServer.active;
            if (joined && manager != null && !string.IsNullOrEmpty(manager.networkAddress))
                lastAddress = manager.networkAddress;
            wasConnected = joined;

            if (!lostPending)
                return;
            lostPending = false;

            if (WindowOpen || !DaggerfallUI.HasInstance || !GameManager.HasInstance || !GameManager.Instance.StateManager.GameInProgress)
                return;

            // Whatever menu was open is closed (the world resumes), then the window holds everything still
            DaggerfallUI.Instance.PopToHUD();
            DaggerfallUI.UIManager.PushWindow(new CoopConnectionLostWindow(DaggerfallUI.UIManager, lastAddress));
        }

        public static bool LocalPlayerBack()
        {
            if (!NetworkClient.isConnected)
                return false;
            foreach (PlayerProxySync player in PlayerProxySync.AllPlayers)
            {
                if (player != null && player.isLocalPlayer)
                    return true;
            }
            return false;
        }
    }

    public class CoopConnectionLostWindow : DaggerfallPopupWindow
    {
        const int width = 250;
        const int height = 92;
        const float retrySeconds = 3f;

        enum Stage { Asking, Waiting }

        readonly string address;
        Stage stage = Stage.Asking;
        bool rebuild = true;
        bool gaveUp;
        bool back;
        int attempts;
        float nextTry;
        float nextStatus;

        Panel mainPanel = new Panel();
        TextLabel status;

        public CoopConnectionLostWindow(IUserInterfaceManager uiManager, string address)
            : base(uiManager)
        {
            this.address = address;
            AllowCancel = false;        // the choice is made with the buttons
        }

        public override void OnPush()
        {
            base.OnPush();
            CoopConnectionLost.WindowOpen = true;
        }

        public override void OnPop()
        {
            base.OnPop();
            CoopConnectionLost.WindowOpen = false;
        }

        protected override void Setup()
        {
            mainPanel.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.VerticalAlignment = VerticalAlignment.Middle;
            mainPanel.Size = new Vector2(width, height);
            mainPanel.BackgroundColor = new Color(0.08f, 0.08f, 0.08f, 0.95f);
            NativePanel.Components.Add(mainPanel);
        }

        // Contents of the current stage
        void Build()
        {
            rebuild = false;
            mainPanel.Components.Clear();
            status = null;

            TextLabel title = new TextLabel();
            title.Text = stage == Stage.Asking ? "CONNECTION LOST" : "WAITING FOR THE HOST";
            title.Position = new Vector2(0, 8);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.Components.Add(title);

            if (stage == Stage.Asking)
            {
                AddLine("You lost connection to the host.", 28, new Color(0.9f, 0.9f, 0.9f, 1f));
                AddLine("Wait for a reconnect?", 40, new Color(0.9f, 0.9f, 0.9f, 1f));

                Button yes = CoopUi.AddButton(new Rect(28, height - 26, 80, 16), mainPanel);
                yes.Label.Text = "YES";
                yes.BackgroundColor = new Color(0.2f, 0.4f, 0.2f, 1f);
                yes.OnMouseClick += (s, p) =>
                {
                    DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
                    stage = Stage.Waiting;
                    rebuild = true;
                    nextTry = 0f;
                };

                Button no = CoopUi.AddButton(new Rect(width - 108, height - 26, 80, 16), mainPanel);
                no.Label.Text = "NO";
                no.BackgroundColor = new Color(0.3f, 0.15f, 0.15f, 1f);
                no.OnMouseClick += (s, p) =>
                {
                    DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
                    LeaveForTitle();
                };
            }
            else
            {
                AddLine("The game resumes when the host is back.", 28, new Color(0.8f, 0.8f, 0.8f, 1f));
                status = AddLine("", 40, new Color(1f, 0.8f, 0.5f, 1f));

                Button giveUp = CoopUi.AddButton(new Rect((width - 100) / 2, height - 26, 100, 16), mainPanel);
                giveUp.Label.Text = "GIVE UP";
                giveUp.Label.TextScale = 0.8f;
                giveUp.BackgroundColor = new Color(0.3f, 0.15f, 0.15f, 1f);
                giveUp.OnMouseClick += (s, p) =>
                {
                    DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
                    LeaveForTitle();
                };
                RefreshStatus();
            }
        }

        TextLabel AddLine(string text, float y, Color colour)
        {
            TextLabel line = new TextLabel();
            line.Text = text;
            line.TextScale = 0.8f;
            line.TextColor = colour;
            line.Position = new Vector2(0, y);
            line.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.Components.Add(line);
            return line;
        }

        // Same as EXIT in the pause menu
        void LeaveForTitle()
        {
            gaveUp = true;
            NetworkManager manager = NetworkManager.singleton;
            if (manager != null && NetworkClient.active)
                manager.StopClient();
            Debug.Log("[CoopConnection] Not waiting for the host: back to the title menu.");
            if (!CoopQuit.ToTitleMenu())
                CloseWindow();
        }

        public override void Update()
        {
            base.Update();

            // (Setup has run once the panel is in place)
            if (rebuild && IsSetup)
                Build();

            if (stage != Stage.Waiting || gaveUp)
                return;

            // Back in the session: close once this is the top window (a party waiting window may be over it).
            // Dropped again meanwhile: back to trying.
            if (CoopConnectionLost.LocalPlayerBack())
            {
                if (!back)
                    Debug.Log("[CoopConnection] Back in the session after " + attempts + " attempt(s).");
                back = true;
                if ((object)uiManager.TopWindow == this)
                    CloseWindow();
                return;
            }
            back = false;

            NetworkManager manager = NetworkManager.singleton;
            if (manager != null && !NetworkClient.active && !NetworkServer.active && Time.unscaledTime >= nextTry
                && !string.IsNullOrEmpty(address))
            {
                attempts++;
                nextTry = Time.unscaledTime + retrySeconds;
                Debug.Log("[CoopConnection] Trying " + address + " (attempt " + attempts + ").");
                manager.networkAddress = address;
                manager.StartClient();
            }

            if (Time.unscaledTime >= nextStatus)
                RefreshStatus();
        }

        void RefreshStatus()
        {
            nextStatus = Time.unscaledTime + 0.25f;
            if (status == null)
                return;

            if (NetworkClient.isConnected)
                status.Text = "Connected. Rejoining...";
            else if (attempts == 0)
                status.Text = "Looking for " + address + "...";
            else
                status.Text = "Looking for " + address + "  -  try " + attempts;
        }
    }
}
