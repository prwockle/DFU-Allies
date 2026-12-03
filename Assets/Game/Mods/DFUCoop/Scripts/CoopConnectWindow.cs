using System;
using System.Collections.Generic;
using Mirror;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    // Host/join: the stone panel (Resources/CoopUI/network_menu).
    //
    //  HOST     (carved "Host" at the top) hosts on this computer
    //  join     joins the address in the field beside it
    //  the box  LAN games found - click to join; in a session: session info and a way out
    //  EXIT     closes the menu
    //
    // Auto-shown the first time a player is in the world outside a session (see CoopLobby); also from the
    // pause screen's NETWORK button and the title screen's NETWORK SETTINGS (there, HOST and join are only
    // noted and happen once the world is loaded). Opened outside a session, it closes once the player joins one.
    public class CoopConnectWindow : DaggerfallPopupWindow
    {
        // Positions on the picture (112 x 129)
        static readonly Rect hostRect = new Rect(19, 1, 74, 24);
        static readonly Rect joinRect = new Rect(7, 30, 33, 10);
        static readonly Rect addressRect = new Rect(54, 32, 52, 8);       // inset from the field's carved edge
        static readonly Rect boxRect = new Rect(6, 44, 92, 57);
        static readonly Rect upRect = new Rect(100, 43, 9, 15);
        static readonly Rect downRect = new Rect(100, 87, 9, 15);
        static readonly Rect exitRect = new Rect(37, 106, 39, 17);

        const int visibleLines = 6;
        const float lineHeight = 9.5f;
        const float textScale = 0.75f;
        static readonly Color plainText = new Color(0.86f, 0.82f, 0.68f, 1f);

        class Line
        {
            public string Text;
            public Action Click;
        }

        Panel frame = new Panel();
        TextBox address;
        readonly Button[] lineButtons = new Button[visibleLines];
        readonly List<Line> lines = new List<Line>();
        int scroll;
        float nextRefresh;
        bool openedInSession;

        // Opened from the title screen: nothing to host or join yet, so a choice waits for the world (see CoopLobby)
        readonly bool atTitle;

        public CoopConnectWindow(IUserInterfaceManager uiManager, IUserInterfaceWindow previous = null)
            : base(uiManager, previous)
        {
            atTitle = previous is DaggerfallStartWindow;
        }

        static NetworkManager Manager
        {
            get { return NetworkManager.singleton; }
        }

        static bool InSession
        {
            get { return NetworkClient.isConnected || NetworkServer.active; }
        }

        protected override void Setup()
        {
            ParentPanel.BackgroundColor = new Color(0f, 0f, 0f, 0.55f);
            openedInSession = InSession;

            Texture2D picture = CoopUi.Art("network_menu");
            frame.Size = picture != null ? new Vector2(picture.width, picture.height) : new Vector2(112, 129);
            frame.HorizontalAlignment = HorizontalAlignment.Center;
            frame.VerticalAlignment = VerticalAlignment.Middle;
            frame.BackgroundTexture = picture;
            if (picture == null)
                frame.BackgroundColor = new Color(0.2f, 0.2f, 0.2f, 1f);
            NativePanel.Components.Add(frame);

            // Labels are part of the picture: invisible buttons over them
            Button host = CoopUi.AddPlainButton(hostRect, frame);
            host.OnMouseClick += (s, p) => Host();
            Button join = CoopUi.AddPlainButton(joinRect, frame);
            join.OnMouseClick += (s, p) => Join(address.Text);
            Button exit = CoopUi.AddPlainButton(exitRect, frame);
            exit.OnMouseClick += (s, p) =>
            {
                DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
                CloseWindow();
            };

            address = DaggerfallUI.AddTextBoxWithFocus(addressRect, "address", frame, 40);
            address.Text = Manager != null ? Manager.networkAddress : "localhost";

            for (int i = 0; i < visibleLines; i++)
            {
                Button line = CoopUi.AddPlainButton(new Rect(boxRect.x, boxRect.y + i * lineHeight, boxRect.width, lineHeight), frame);
                line.Label.HorizontalAlignment = HorizontalAlignment.Left;
                line.Label.TextScale = textScale;
                line.Label.ShadowColor = DaggerfallUI.DaggerfallDefaultShadowColor;
                line.Label.ShadowPosition = DaggerfallUI.DaggerfallDefaultShadowPos;
                int index = i;
                line.OnMouseClick += (s, p) => LineClicked(index);
                line.OnMouseScrollUp += s => Scroll(-1);
                line.OnMouseScrollDown += s => Scroll(1);
                lineButtons[i] = line;
            }

            Button up = CoopUi.AddPlainButton(upRect, frame);
            up.OnMouseClick += (s, p) => Scroll(-1);
            Button down = CoopUi.AddPlainButton(downRect, frame);
            down.OnMouseClick += (s, p) => Scroll(1);

            Refresh();
        }

        public override void Update()
        {
            base.Update();

            // (Escape may already have closed it this frame)
            if (!openedInSession && NetworkClient.isConnected && uiManager.TopWindow == this)
            {
                CloseWindow();
                return;
            }

            if (Time.unscaledTime >= nextRefresh)
                Refresh();
        }

        // ---- what the box says ----

        void Refresh()
        {
            nextRefresh = Time.unscaledTime + 0.3f;
            lines.Clear();
            NetworkManager manager = Manager;

            if (NetworkServer.active)
            {
                int players = NetworkServer.connections.Count;
                Add("Hosting: " + players + " of " + CoopLobby.MaxPlayers + " here");
                Add("Others join at:");
                Add("  " + CoopLobby.LocalAddress());
                Add("");
                Add("> Leave the session", () => { if (Manager != null) Manager.StopHost(); });
            }
            else if (NetworkClient.isConnected)
            {
                Add("Joined " + (manager != null ? manager.networkAddress : ""));
                if (!NetworkClient.ready)
                {
                    Add("> Ready", () =>
                    {
                        NetworkClient.Ready();
                        if (NetworkClient.localPlayer == null)
                            NetworkClient.AddPlayer();
                    });
                }
                Add("");
                Add("> Leave the session", () => { if (Manager != null) Manager.StopClient(); });
            }
            else if (NetworkClient.active)
            {
                Add("Joining " + (manager != null ? manager.networkAddress : "") + "...");
                Add("");
                Add("> Stop trying", () => { if (Manager != null) Manager.StopClient(); });
            }
            else if (CoopLobby.PendingHost)
            {
                Add("Will host once you");
                Add("are in the game.");
                Add("");
                Add("> Cancel", () => CoopLobby.ClearPending());
            }
            else if (!string.IsNullOrEmpty(CoopLobby.PendingAddress))
            {
                Add("Will join:");
                Add("  " + CoopLobby.PendingAddress);
                Add("once you are in");
                Add("the game.");
                Add("");
                Add("> Cancel", () => CoopLobby.ClearPending());
            }
            else
            {
                CoopLobby lobby = CoopLobby.Instance;
                List<string> found = lobby != null ? lobby.FoundAddresses() : new List<string>();
                if (lobby == null || !lobby.CanSearch)
                    Add("Type an address and join.");
                else if (found.Count == 0)
                    Add("Looking for games...");
                else
                {
                    Add("Games nearby:");
                    foreach (string server in found)
                    {
                        string target = server;
                        Add("> " + server, () => Join(target));
                    }
                }
            }

            scroll = Mathf.Clamp(scroll, 0, Mathf.Max(0, lines.Count - visibleLines));
            for (int i = 0; i < visibleLines; i++)
            {
                int index = scroll + i;
                Line line = index < lines.Count ? lines[index] : null;
                lineButtons[i].Label.Text = line != null ? line.Text : "";
                lineButtons[i].Label.TextColor = line != null && line.Click != null ? DaggerfallUI.DaggerfallDefaultTextColor : plainText;
            }
        }

        void Add(string text, Action click = null)
        {
            lines.Add(new Line { Text = text, Click = click });
        }

        void LineClicked(int index)
        {
            int at = scroll + index;
            if (at < 0 || at >= lines.Count || lines[at].Click == null)
                return;
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            lines[at].Click();
            Refresh();
        }

        void Scroll(int by)
        {
            scroll = Mathf.Clamp(scroll + by, 0, Mathf.Max(0, lines.Count - visibleLines));
            Refresh();
        }

        // ---- host / join ----

        void Host()
        {
            if (InSession || NetworkClient.active || Manager == null)
                return;
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            if (atTitle)
                CoopLobby.SetPendingHost();
            else
                Manager.StartHost();
            Refresh();
        }

        void Join(string where)
        {
            if (InSession || NetworkClient.active || Manager == null)
                return;
            where = (where ?? "").Trim();
            if (where.Length == 0)
                return;
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            if (address != null)
                address.Text = where;
            if (atTitle)
            {
                CoopLobby.SetPendingJoin(where);
            }
            else
            {
                Manager.networkAddress = where;
                Manager.StartClient();
            }
            Refresh();
        }
    }
}
