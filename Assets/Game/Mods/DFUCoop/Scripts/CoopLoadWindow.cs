using System;
using System.Collections.Generic;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Serialization;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    // Resuming a session from the title screen.
    //
    // A co-op save = one save per player, each in their own game, made at the same moment (see
    // CoopWorldState, "Co-op Save/Load"). Resuming needs everyone back at that moment together, but players
    // join one by one - by the last join, the host's world would have run for minutes.
    //
    // So: CO-OP LOAD on the title screen loads this player's co-op save and flags a resume. Then host/join
    // as usual. The host sees who has arrived, with the world frozen for everyone; when the party is
    // complete the host starts, and every game reloads its co-op save in step.
    public static class CoopLoadSession
    {
        // From picking a save on the title screen until this player's part of the session begins
        public static bool Resuming;

        // Game clock of the loaded save (0 = none): how players sync to the same moment
        public static long LoadedSeconds;

        // What this game told the host (0 = nothing): the window shows it at once, before the network brings it back
        public static long ReportedSeconds;

        public static void Begin(string characterName)
        {
            CoopWorldState.RememberCoopSaveCharacter(characterName);

            // Already in a session: no waiting. Host reloads everyone; others only themselves (and are told).
            // (Left flagged, their next hosting would wait on a party that already gathered.)
            if (Mirror.NetworkClient.isConnected && CoopWorldState.Instance != null)
            {
                Resuming = false;
                DaggerfallUI.Instance.PopToHUD();
                if (Mirror.NetworkServer.active)
                    CoopWorldState.PauseMenuCoopLoad();
                else
                {
                    CoopWorldState.LoadOwnCoopSave();
                    DaggerfallUI.AddHUDText("You went back to your co-op save. The host can take everyone back with CO-OP LOAD.", 8f);
                }
                return;
            }

            Resuming = true;
            LoadedSeconds = 0;

            SaveLoadManager.OnLoadEventHandler loaded = null;
            loaded = saveData =>
            {
                SaveLoadManager.OnLoad -= loaded;
                LoadedSeconds = (long)DaggerfallUnity.Instance.WorldTime.Now.ToSeconds();
            };
            SaveLoadManager.OnLoad += loaded;

            GameManager.Instance.SaveLoadManager.Load(characterName, CoopWorldState.CoopSaveName);
            DaggerfallUI.Instance.PopToHUD();
        }

        // Local player hosted or joined (from PlayerProxySync)
        public static void OnSessionStarted(PlayerProxySync mine, bool hosting)
        {
            if (!Resuming || mine == null)
                return;

            mine.ReportCoopSaveTime(LoadedSeconds);
            ReportedSeconds = LoadedSeconds;

            if (hosting)
            {
                // Everyone else gets the same window until the host begins (see CoopWorldState.PartyWait)
                if (CoopWorldState.Instance != null)
                    CoopWorldState.Instance.ServerSetPartyWaiting(true, LoadedSeconds);
                DaggerfallUI.UIManager.PushWindow(new CoopLoadWaitWindow(DaggerfallUI.UIManager));
            }
            else
            {
                Resuming = false;
                DaggerfallUI.AddHUDText("You are back where the party left off. The host will begin when everyone is here.", 8f);
            }
        }

        // One line of the waiting window's list: how far this player is from resuming at the host's moment
        public static string PartyState(PlayerProxySync player, long hostSeconds, bool hostHere, out bool ready)
        {
            ready = true;
            if (hostHere && player.isLocalPlayer)
                return "HOST";

            // Own row: known here already, the synced copy follows a moment later
            long seconds = player.CoopSaveSeconds;
            if (seconds == 0 && player.isLocalPlayer)
                seconds = ReportedSeconds;

            if (seconds == 0)
            {
                ready = false;
                return "NO CO-OP SAVE LOADED";
            }
            if (Math.Abs(seconds - hostSeconds) <= 120)
                return "READY";
            ready = false;
            return "A SAVE FROM ANOTHER TIME";
        }

        // Name for a row, in capitals; own name straight from the character until the synced one arrives
        public static string PartyName(PlayerProxySync player)
        {
            string name = player.StatusName;
            if (string.IsNullOrEmpty(name) && player.isLocalPlayer && GameManager.HasInstance && GameManager.Instance.PlayerEntity != null)
                name = GameManager.Instance.PlayerEntity.Name;
            return string.IsNullOrEmpty(name) ? "A PLAYER" : name.ToUpper();
        }
    }

    // Title screen: characters with a co-op save
    public class CoopLoadWindow : DaggerfallPopupWindow
    {
        const int width = 240;
        const int rowHeight = 16;
        const int maxRows = 7;

        Panel mainPanel = new Panel();

        public CoopLoadWindow(IUserInterfaceManager uiManager, IUserInterfaceWindow previous = null)
            : base(uiManager, previous)
        {
        }

        protected override void Setup()
        {
            SaveLoadManager saves = GameManager.Instance.SaveLoadManager;
            saves.EnumerateSaves();

            // Newest first
            List<SaveInfo_v1> found = new List<SaveInfo_v1>();
            foreach (string character in saves.GetCharacterNames())
            {
                int key = saves.FindSaveFolderByNames(character, CoopWorldState.CoopSaveName);
                if (key != -1)
                    found.Add(saves.GetSaveInfo(key));
            }
            found.Sort((a, b) => b.dateAndTime.realTime.CompareTo(a.dateAndTime.realTime));

            int rows = Mathf.Clamp(found.Count, 1, maxRows);
            int height = 24 + rows * (rowHeight + 2) + 26;

            mainPanel.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.VerticalAlignment = VerticalAlignment.Middle;
            mainPanel.Size = new Vector2(width, height);
            mainPanel.BackgroundColor = new Color(0.08f, 0.08f, 0.08f, 0.95f);
            NativePanel.Components.Add(mainPanel);

            TextLabel title = new TextLabel();
            title.Text = found.Count > 0 ? "CO-OP LOAD: WHO ARE YOU?" : "NO CO-OP SAVES YET";
            title.Position = new Vector2(0, 8);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.Components.Add(title);

            float y = 24;
            for (int i = 0; i < found.Count && i < maxRows; i++)
            {
                SaveInfo_v1 info = found[i];
                string when = "";
                try
                {
                    when = DateTime.FromFileTime(info.dateAndTime.realTime).ToString("d MMM, HH:mm").ToUpper();
                }
                catch (Exception)
                {
                }

                Button row = CoopUi.AddButton(new Rect(10, y, width - 20, rowHeight), mainPanel);
                row.Label.Text = info.characterName.ToUpper() + (when.Length > 0 ? "  -  " + when : "");
                row.Label.TextScale = 0.8f;
                row.BackgroundColor = new Color(0.2f, 0.25f, 0.4f, 1f);
                string character = info.characterName;
                row.OnMouseClick += (s, p) =>
                {
                    DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
                    CoopLoadSession.Begin(character);
                };
                y += rowHeight + 2;
            }
            if (found.Count == 0)
            {
                TextLabel none = new TextLabel();
                none.Text = "The host makes one with CO-OP SAVE in the pause menu.";
                none.TextScale = 0.75f;
                none.Position = new Vector2(0, y + 2);
                none.HorizontalAlignment = HorizontalAlignment.Center;
                mainPanel.Components.Add(none);
            }

            Button back = CoopUi.AddButton(new Rect(width - 76, height - 22, 66, 16), mainPanel);
            back.Label.Text = "BACK";
            back.Label.TextScale = 0.8f;
            back.BackgroundColor = new Color(0.3f, 0.15f, 0.15f, 1f);
            back.OnMouseClick += (s, p) => CloseWindow();
        }
    }

    // Resuming host: who has arrived, and the button that starts everyone from the same moment.
    // A normal window, so the world is frozen for everyone while it's open.
    public class CoopLoadWaitWindow : DaggerfallPopupWindow
    {
        const int width = 250;
        const int height = 150;
        const int maxRows = 6;

        Panel mainPanel = new Panel();
        TextLabel[] rows = new TextLabel[maxRows];
        float nextRefresh;

        // Alone, there is nothing to wait for or to reload together: one button, which plays on
        Button beginButton, playOnButton;
        TextLabel noteLabel;
        int lastCount = -1;

        public CoopLoadWaitWindow(IUserInterfaceManager uiManager)
            : base(uiManager)
        {
        }

        protected override void Setup()
        {
            mainPanel.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.VerticalAlignment = VerticalAlignment.Middle;
            mainPanel.Size = new Vector2(width, height);
            mainPanel.BackgroundColor = new Color(0.08f, 0.08f, 0.08f, 0.95f);
            NativePanel.Components.Add(mainPanel);

            TextLabel title = new TextLabel();
            title.Text = "WAITING FOR THE PARTY";
            title.Position = new Vector2(0, 8);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.Components.Add(title);

            TextLabel note = new TextLabel();
            note.Text = "Every screen is held still. Start when everyone is here.";
            note.TextScale = 0.7f;
            note.Position = new Vector2(0, 20);
            note.HorizontalAlignment = HorizontalAlignment.Center;
            note.TextColor = new Color(0.8f, 0.8f, 0.8f, 1f);
            mainPanel.Components.Add(note);
            noteLabel = note;

            for (int i = 0; i < maxRows; i++)
            {
                rows[i] = new TextLabel();
                rows[i].TextScale = 0.8f;
                rows[i].Position = new Vector2(14, 36 + i * 13);
                mainPanel.Components.Add(rows[i]);
            }

            Button begin = CoopUi.AddButton(new Rect(14, height - 24, 100, 16), mainPanel);
            begin.Label.Text = "BEGIN";
            begin.BackgroundColor = new Color(0.2f, 0.4f, 0.2f, 1f);
            beginButton = begin;
            begin.OnMouseClick += (s, p) =>
            {
                DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
                if (Alone)
                    PlayOn();
                else
                    Begin();
            };

            Button cancel = CoopUi.AddButton(new Rect(width - 114, height - 24, 100, 16), mainPanel);
            cancel.Label.Text = "PLAY ON AS IS";
            cancel.Label.TextScale = 0.8f;
            cancel.BackgroundColor = new Color(0.3f, 0.15f, 0.15f, 1f);
            playOnButton = cancel;
            cancel.OnMouseClick += (s, p) => PlayOn();

            Refresh();
        }

        public override void Update()
        {
            base.Update();
            if (Time.unscaledTime >= nextRefresh)
                Refresh();
        }

        // Nobody has joined: the host is the whole party
        static bool Alone
        {
            get { return PlayerProxySync.AllPlayers.Count <= 1; }
        }

        // Keep the world as it is (the window held it still, so nothing has moved on) and let the others come
        // into it as they are: no one's co-op save is loaded again
        void PlayOn()
        {
            CoopLoadSession.Resuming = false;
            CloseWindow();
        }

        void Refresh()
        {
            nextRefresh = Time.unscaledTime + 0.25f;

            // One button while alone (BEGIN would only load the same save a second time), both with company:
            // CO-OP LOAD takes everyone back to their co-op save together, PLAY ON AS IS leaves everyone as they are
            int count = PlayerProxySync.AllPlayers.Count;
            if (beginButton != null && count != lastCount)
            {
                lastCount = count;
                bool alone = count <= 1;
                playOnButton.Enabled = !alone;
                // With company the button reloads everyone's co-op save together, and says so
                beginButton.Label.Text = alone ? "BEGIN" : "CO-OP LOAD";
                beginButton.Position = alone ? new Vector2((width - 100) * 0.5f, height - 24) : new Vector2(14, height - 24);
                noteLabel.Text = alone ? "Nobody else has joined. Begin when you are ready." : "Every screen is held still. CO-OP LOAD when everyone is here.";
            }

            int i = 0;
            foreach (PlayerProxySync player in PlayerProxySync.AllPlayers)
            {
                if (player == null || i >= maxRows)
                    continue;

                string name = CoopLoadSession.PartyName(player);
                bool ready;
                string state = CoopLoadSession.PartyState(player, CoopLoadSession.LoadedSeconds, true, out ready);

                rows[i].Text = name + "  -  " + state;
                rows[i].TextColor = ready ? new Color(0.7f, 1f, 0.7f, 1f) : new Color(1f, 0.8f, 0.5f, 1f);
                i++;
            }
            for (; i < maxRows; i++)
                rows[i].Text = "";
        }

        // Every way out of this window (BEGIN or CO-OP LOAD, PLAY ON AS IS, Esc) ends everyone's waiting
        public override void OnPop()
        {
            base.OnPop();
            if (CoopWorldState.Instance != null)
                CoopWorldState.Instance.ServerSetPartyWaiting(false, 0);
        }

        // Everyone, host included, loads their co-op save now
        void Begin()
        {
            CoopLoadSession.Resuming = false;
            CloseWindow();

            if (CoopWorldState.Instance == null || !CoopWorldState.LoadOwnCoopSave())
            {
                DaggerfallUI.MessageBox("NO CO-OP SAVE FOUND.");
                return;
            }
            CoopWorldState.Instance.CmdBroadcastCoopLoad();
        }
    }

    // Everyone else's copy of the host's waiting window: the same list, nothing to press. Stays up until the
    // host begins (or plays on); Esc closes it for good (this wait) in case it ever hangs on.
    public class CoopLoadClientWaitWindow : DaggerfallPopupWindow
    {
        const int width = 250;
        const int height = 128;
        const int maxRows = 6;

        public static bool IsOpen { get; private set; }
        static CoopLoadClientWaitWindow current;

        Panel mainPanel = new Panel();
        TextLabel[] rows = new TextLabel[maxRows];
        float nextRefresh;

        public CoopLoadClientWaitWindow(IUserInterfaceManager uiManager)
            : base(uiManager)
        {
        }

        // Host began (the load is about to take this player's game over)
        public static void CloseIfOpen()
        {
            if (current != null && IsOpen && (object)DaggerfallUI.UIManager.TopWindow == current)
                current.CloseWindow();
        }

        public override void OnPush()
        {
            base.OnPush();
            IsOpen = true;
            current = this;
        }

        public override void OnPop()
        {
            base.OnPop();
            IsOpen = false;
            if (current == this)
                current = null;

            // Closed for any reason (host done, Esc, unstick): not back for this wait
            if (CoopWorldState.Instance != null)
                CoopWorldState.Instance.ClientPartyWaitClosed();
            Debug.Log("[CoopLoad] Party wait window closed.");
        }

        protected override void Setup()
        {
            mainPanel.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.VerticalAlignment = VerticalAlignment.Middle;
            mainPanel.Size = new Vector2(width, height);
            mainPanel.BackgroundColor = new Color(0.08f, 0.08f, 0.08f, 0.95f);
            NativePanel.Components.Add(mainPanel);

            TextLabel title = new TextLabel();
            title.Text = "WAITING FOR THE PARTY";
            title.Position = new Vector2(0, 8);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.Components.Add(title);

            TextLabel note = new TextLabel();
            note.Text = "Every screen is held still. The host begins when everyone is here.";
            note.TextScale = 0.7f;
            note.Position = new Vector2(0, 20);
            note.HorizontalAlignment = HorizontalAlignment.Center;
            note.TextColor = new Color(0.8f, 0.8f, 0.8f, 1f);
            mainPanel.Components.Add(note);

            TextLabel hint = new TextLabel();
            hint.Text = "Esc closes this window.";
            hint.TextScale = 0.6f;
            hint.Position = new Vector2(0, 28);
            hint.HorizontalAlignment = HorizontalAlignment.Center;
            hint.TextColor = new Color(0.6f, 0.6f, 0.6f, 1f);
            mainPanel.Components.Add(hint);

            for (int i = 0; i < maxRows; i++)
            {
                rows[i] = new TextLabel();
                rows[i].TextScale = 0.8f;
                rows[i].Position = new Vector2(14, 36 + i * 13);
                mainPanel.Components.Add(rows[i]);
            }

            Refresh();
        }

        public override void Update()
        {
            base.Update();

            // Host began, played on, or left
            CoopWorldState world = CoopWorldState.Instance;
            if ((object)uiManager.TopWindow == this
                && (world == null || !world.PartyWaiting || world.PartyWaitOver || !Mirror.NetworkClient.isConnected))
            {
                CloseWindow();
                return;
            }

            if (Time.unscaledTime >= nextRefresh)
                Refresh();
        }

        void Refresh()
        {
            nextRefresh = Time.unscaledTime + 0.25f;
            long hostSeconds = CoopWorldState.Instance != null ? CoopWorldState.Instance.PartyWaitSeconds : 0;

            int i = 0;
            foreach (PlayerProxySync player in PlayerProxySync.AllPlayers)
            {
                if (player == null || i >= maxRows)
                    continue;

                string name = CoopLoadSession.PartyName(player);
                bool ready;
                string state = CoopLoadSession.PartyState(player, hostSeconds, false, out ready);

                rows[i].Text = name + (player.isLocalPlayer ? " (YOU)" : "") + "  -  " + state;
                rows[i].TextColor = ready ? new Color(0.7f, 1f, 0.7f, 1f) : new Color(1f, 0.8f, 0.5f, 1f);
                i++;
            }
            for (; i < maxRows; i++)
                rows[i].Text = "";
        }
    }
}
