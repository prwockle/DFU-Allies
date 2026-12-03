using System.Collections.Generic;
using UnityEngine;
using Adrenak.UniMic;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    public class VoiceSettingsWindow : DaggerfallPopupWindow
    {
        const int windowWidth = 260;
        const int windowHeight = 212;
        const int rowsPerPage = 6;
        const float rowHeight = 14f;

        Panel mainPanel = new Panel();
        Panel listPanel = new Panel();
        TextLabel statusLabel = new TextLabel();
        Button micToggleButton;
        Button pushToTalkButton;
        Button pushToTalkKeyButton;
        List<Button> rowButtons = new List<Button>();
        List<string> deviceNames = new List<string>();
        int selectedIndex = -1;

        // Waiting for the push-to-talk key
        bool choosingKey;
        static KeyCode[] allKeys;

        const float meterWidth = 150f;
        Panel meterFill = new Panel();
        Panel meterMark = new Panel();

        public VoiceSettingsWindow(IUserInterfaceManager uiManager)
            : base(uiManager)
        {
        }

        protected override void Setup()
        {
            mainPanel.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.VerticalAlignment = VerticalAlignment.Middle;
            mainPanel.Size = new Vector2(windowWidth, windowHeight);
            mainPanel.BackgroundColor = new Color(0.08f, 0.08f, 0.08f, 0.95f);
            NativePanel.Components.Add(mainPanel);

            TextLabel title = new TextLabel();
            title.Text = "VOICE SETTINGS";
            title.Position = new Vector2(0, 4);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.Components.Add(title);

            Mic.Init();
            foreach (var d in Mic.AvailableDevices)
                deviceNames.Add(d.Name);

            selectedIndex = CoopVoiceChat.Instance != null ? CoopVoiceChat.Instance.SelectedDeviceIndex : -1;
            if ((selectedIndex < 0 || selectedIndex >= deviceNames.Count) && deviceNames.Count > 0)
                selectedIndex = 0;

            listPanel.Position = new Vector2(10, 20);
            listPanel.Size = new Vector2(windowWidth - 20, rowsPerPage * rowHeight);
            listPanel.BackgroundColor = new Color(0.02f, 0.02f, 0.02f, 1f);
            mainPanel.Components.Add(listPanel);

            for (int i = 0; i < rowsPerPage; i++)
            {
                Button row = CoopUi.AddPlainButton(new Rect(0, i * rowHeight, windowWidth - 20, rowHeight), listPanel);
                row.Label.HorizontalAlignment = HorizontalAlignment.Left;
                row.Label.TextScale = 0.75f;
                int index = i;
                row.OnMouseClick += (s, p) => SelectDevice(index);
                rowButtons.Add(row);
            }

            // Input sensitivity: loudness needed before sound is sent
            float sensitivityY = 20 + rowsPerPage * rowHeight + 6;
            TextLabel sensitivityLabel = new TextLabel();
            sensitivityLabel.Text = "INPUT SENSITIVITY";
            sensitivityLabel.Position = new Vector2(10, sensitivityY);
            sensitivityLabel.TextScale = 0.75f;
            mainPanel.Components.Add(sensitivityLabel);

            int sensitivity = CoopVoiceChat.Instance != null ? CoopVoiceChat.Instance.Sensitivity : 70;
            HorizontalSlider sensitivitySlider = DaggerfallUI.AddSlider(
                new Vector2(10, sensitivityY + 10), meterWidth, s => s.SetIndicator(0, 100, sensitivity), 0.75f, mainPanel);
            sensitivitySlider.OnScroll += () =>
            {
                if (CoopVoiceChat.Instance != null)
                    CoopVoiceChat.Instance.Sensitivity = Mathf.RoundToInt(sensitivitySlider.GetValue());
            };

            // Live mic level under the slider, filling from the right: sound is sent whenever the bar reaches the
            // slider handle.
            Panel meter = new Panel();
            meter.Position = new Vector2(10, sensitivityY + 17);
            meter.Size = new Vector2(meterWidth, 3);
            meter.BackgroundColor = new Color(0.02f, 0.02f, 0.02f, 1f);
            mainPanel.Components.Add(meter);

            meterFill.Size = new Vector2(0, 3);
            meter.Components.Add(meterFill);

            meterMark.Size = new Vector2(1, 3);
            meterMark.BackgroundColor = Color.white;
            meter.Components.Add(meterMark);

            // Push-to-talk: sends only while the key is held; sensitivity ignored
            float pushToTalkY = sensitivityY + 26;
            pushToTalkButton = CoopUi.AddButton(new Rect(10, pushToTalkY, 110, 14), mainPanel);
            pushToTalkButton.Label.TextScale = 0.75f;
            pushToTalkButton.OnMouseClick += PushToTalk_OnMouseClick;

            pushToTalkKeyButton = CoopUi.AddButton(new Rect(126, pushToTalkY, 90, 14), mainPanel);
            pushToTalkKeyButton.Label.TextScale = 0.75f;
            pushToTalkKeyButton.OnMouseClick += PushToTalkKey_OnMouseClick;
            RefreshPushToTalk();

            statusLabel.Position = new Vector2(0, windowHeight - 34);
            statusLabel.HorizontalAlignment = HorizontalAlignment.Center;
            statusLabel.TextScale = 0.7f;
            mainPanel.Components.Add(statusLabel);

            micToggleButton = CoopUi.AddButton(new Rect(10, windowHeight - 24, 90, 16), mainPanel);
            micToggleButton.Label.TextScale = 0.8f;
            micToggleButton.OnMouseClick += MicToggle_OnMouseClick;
            RefreshMicButtonLabel();

            Button playersButton = CoopUi.AddButton(new Rect(106, windowHeight - 24, 72, 16), mainPanel);
            playersButton.Label.Text = "PLAYERS";
            playersButton.Label.TextScale = 0.8f;
            playersButton.OnMouseClick += (s, p) =>
            {
                DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
                uiManager.PushWindow(new VoicePlayersWindow(uiManager));
            };

            Button closeButton = CoopUi.AddButton(new Rect(windowWidth - 76, windowHeight - 24, 66, 16), mainPanel);
            closeButton.Label.Text = "CLOSE";
            closeButton.BackgroundColor = new Color(0.3f, 0.15f, 0.15f, 1f);
            closeButton.OnMouseClick += (s, p) => CloseWindow();

            RefreshRows();
        }

        public override void Update()
        {
            // While choosing a key, Escape only cancels the choice
            if (choosingKey)
            {
                UpdateChoosingKey();
                return;
            }

            base.Update();

            CoopVoiceChat voice = CoopVoiceChat.Instance;
            if (voice == null)
                return;

            float level = voice.MicLevel;
            float mark = voice.PushToTalk ? 0f : 1f - voice.Sensitivity / 100f;
            meterFill.Size = new Vector2(meterWidth * level, 3);
            meterFill.Position = new Vector2(meterWidth * (1f - level), 0);
            meterFill.BackgroundColor = voice.LocalSpeaking ? new Color(0.3f, 0.9f, 0.3f, 1f) : new Color(0.45f, 0.45f, 0.45f, 1f);
            meterMark.Position = new Vector2(Mathf.Clamp(meterWidth * (1f - mark), 0f, meterWidth - 1f), 0);

            if (deviceNames.Count == 0)
                statusLabel.Text = "NO MICROPHONE DEVICES FOUND";
            else if (voice.MicEnabled)
                statusLabel.Text = "TURN THE MIC OFF TO CHANGE DEVICE";
            else
                statusLabel.Text = "MIC OFF - YOU STILL HEAR EVERYONE";
        }

        private void SelectDevice(int rowIndex)
        {
            if (CoopVoiceChat.Instance != null && CoopVoiceChat.Instance.MicEnabled)
                return; // device stays locked until the mic is off

            if (rowIndex < 0 || rowIndex >= deviceNames.Count)
                return;

            selectedIndex = rowIndex;
            if (CoopVoiceChat.Instance != null)
                CoopVoiceChat.Instance.SelectedDeviceIndex = selectedIndex;

            RefreshRows();
        }

        private void RefreshRows()
        {
            for (int i = 0; i < rowsPerPage; i++)
            {
                if (i < deviceNames.Count)
                {
                    rowButtons[i].Enabled = true;
                    rowButtons[i].Label.Text = deviceNames[i];
                    rowButtons[i].BackgroundColor = (i == selectedIndex)
                        ? new Color(0.25f, 0.25f, 0.45f, 1f)
                        : Color.clear;
                }
                else
                {
                    rowButtons[i].Label.Text = "";
                    rowButtons[i].BackgroundColor = Color.clear;
                }
            }
        }

        private void MicToggle_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);

            if (CoopVoiceChat.Instance == null)
                return;

            CoopVoiceChat.Instance.SetMicEnabled(!CoopVoiceChat.Instance.MicEnabled);
            RefreshMicButtonLabel();
        }

        private void RefreshMicButtonLabel()
        {
            bool on = CoopVoiceChat.Instance != null && CoopVoiceChat.Instance.MicEnabled;
            micToggleButton.Label.Text = on ? "MIC: ON" : "MIC: OFF";
            micToggleButton.BackgroundColor = on ? new Color(0.15f, 0.3f, 0.15f, 1f) : new Color(0.3f, 0.15f, 0.15f, 1f);
        }

        // ---- push-to-talk ----

        private void PushToTalk_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            if (CoopVoiceChat.Instance == null)
                return;
            CoopVoiceChat.Instance.PushToTalk = !CoopVoiceChat.Instance.PushToTalk;
            RefreshPushToTalk();
        }

        private void PushToTalkKey_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            if (CoopVoiceChat.Instance == null)
                return;
            choosingKey = true;
            RefreshPushToTalk();
        }

        // First key (or extra mouse button) pressed becomes the push-to-talk key; Escape keeps the old one
        private void UpdateChoosingKey()
        {
            if (allKeys == null)
                allKeys = (KeyCode[])System.Enum.GetValues(typeof(KeyCode));

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                choosingKey = false;
                RefreshPushToTalk();
                return;
            }

            foreach (KeyCode key in allKeys)
            {
                // Left/right mouse are what clicked here, and belong to the game
                if (key == KeyCode.None || key == KeyCode.Mouse0 || key == KeyCode.Mouse1)
                    continue;
                if (key >= KeyCode.JoystickButton0)
                    continue;
                if (Input.GetKeyDown(key))
                {
                    CoopVoiceChat.Instance.PushToTalkKey = key;
                    choosingKey = false;
                    RefreshPushToTalk();
                    return;
                }
            }
        }

        private void RefreshPushToTalk()
        {
            CoopVoiceChat voice = CoopVoiceChat.Instance;
            bool on = voice != null && voice.PushToTalk;
            pushToTalkButton.Label.Text = on ? "PUSH TO TALK: ON" : "PUSH TO TALK: OFF";
            pushToTalkButton.BackgroundColor = on ? new Color(0.15f, 0.3f, 0.15f, 1f) : new Color(0.3f, 0.15f, 0.15f, 1f);

            if (choosingKey)
                pushToTalkKeyButton.Label.Text = "PRESS A KEY...";
            else
                pushToTalkKeyButton.Label.Text = "KEY: " + (voice != null ? voice.PushToTalkKey.ToString().ToUpper() : "-");
        }
    }

    // Per-player voice volume or mute, keyed by character name so it persists.
    public class VoicePlayersWindow : DaggerfallPopupWindow
    {
        const int windowWidth = 260;
        const int maxRows = 8;
        const float rowHeight = 18f;

        Panel mainPanel = new Panel();
        TextLabel emptyLabel = new TextLabel();
        readonly List<string> shown = new List<string>();

        public VoicePlayersWindow(IUserInterfaceManager uiManager)
            : base(uiManager)
        {
        }

        protected override void Setup()
        {
            CoopVoiceChat voice = CoopVoiceChat.Instance;
            List<PlayerProxySync> players = voice != null ? voice.VoicePlayers() : new List<PlayerProxySync>();
            int rows = Mathf.Clamp(players.Count, 1, maxRows);

            mainPanel.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.VerticalAlignment = VerticalAlignment.Middle;
            mainPanel.Size = new Vector2(windowWidth, 22 + rows * rowHeight + 26);
            mainPanel.BackgroundColor = new Color(0.08f, 0.08f, 0.08f, 0.95f);
            NativePanel.Components.Add(mainPanel);

            TextLabel title = new TextLabel();
            title.Text = "PLAYERS";
            title.Position = new Vector2(0, 4);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.Components.Add(title);

            if (players.Count == 0)
            {
                emptyLabel.Text = "NOBODY ELSE IS HERE";
                emptyLabel.Position = new Vector2(0, 26);
                emptyLabel.HorizontalAlignment = HorizontalAlignment.Center;
                emptyLabel.TextScale = 0.75f;
                mainPanel.Components.Add(emptyLabel);
            }

            for (int i = 0; i < players.Count && i < maxRows; i++)
                AddRow(players[i].StatusName, 22 + i * rowHeight);

            Button closeButton = CoopUi.AddButton(new Rect(windowWidth - 76, mainPanel.Size.y - 22, 66, 16), mainPanel);
            closeButton.Label.Text = "CLOSE";
            closeButton.BackgroundColor = new Color(0.3f, 0.15f, 0.15f, 1f);
            closeButton.OnMouseClick += (s, p) => CloseWindow();
        }

        void AddRow(string player, float y)
        {
            CoopVoiceChat voice = CoopVoiceChat.Instance;
            shown.Add(player);

            TextLabel name = new TextLabel();
            name.Text = player.Length > 16 ? player.Substring(0, 16) : player;
            name.Position = new Vector2(10, y + 4);
            name.TextScale = 0.75f;
            mainPanel.Components.Add(name);

            // Volume in percent: 100 = the default, up to 300
            int volume = Mathf.RoundToInt(voice.GetVolume(player) * 100f);
            HorizontalSlider slider = DaggerfallUI.AddSlider(
                new Vector2(90, y + 6), 90f, s => s.SetIndicator(0, Mathf.RoundToInt(CoopVoiceChat.MaxVolume * 100f), volume), 0.75f, mainPanel);
            slider.OnScroll += () => voice.SetVolume(player, slider.GetValue() / 100f);

            Button mute = CoopUi.AddButton(new Rect(windowWidth - 58, y + 1, 48, 14), mainPanel);
            mute.Label.TextScale = 0.75f;
            RefreshMute(mute, voice.IsMuted(player));
            mute.OnMouseClick += (s, p) =>
            {
                DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
                bool muted = !voice.IsMuted(player);
                voice.SetMuted(player, muted);
                RefreshMute(mute, muted);
            };
        }

        static void RefreshMute(Button button, bool muted)
        {
            button.Label.Text = muted ? "MUTED" : "MUTE";
            button.BackgroundColor = muted ? new Color(0.45f, 0.12f, 0.12f, 1f) : new Color(0.2f, 0.2f, 0.2f, 1f);
        }
    }
}
