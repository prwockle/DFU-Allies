// Project:         Daggerfall Unity
// Copyright:       Copyright (C) 2009-2023 Daggerfall Workshop
// Web Site:        http://www.dfworkshop.net
// License:         MIT License (http://www.opensource.org/licenses/mit-license.php)
// Source Code:     https://github.com/Interkarma/daggerfall-unity
// Original Author: Gavin Clayton (interkarma@dfworkshop.net)
// Contributors:    
// 
// Notes:
//

using UnityEngine;
using System;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Utility.AssetInjection;
using CoopMod;

namespace DaggerfallWorkshop.Game.UserInterfaceWindows
{
    /// <summary>
    /// Implements popup window on escape during gameplay.
    /// </summary>
    public class DaggerfallPauseOptionsWindow : DaggerfallPopupWindow
    {
        #region Fields

        protected const string nativeImgName = "OPTN00I0.IMG";
        protected const int strAreYouSure = 1069;
        protected const float barMaxLength = 109.1f;

        protected Texture2D nativeTexture;
        protected Panel optionsPanel = new Panel();
        protected Panel fullScreenTick;
        protected Panel headBobbingTick;
        protected Panel musicBar;
        protected Panel soundBar;
        protected Panel detailBar;
        protected DaggerfallHUD hud;
        protected TextLabel versionTextLabel;
        protected PauseOptionsDropdown dropdown;
        protected Button changeSkinButton;
        protected Button coopSaveButton;
        protected Button coopLoadButton;
        protected Button coopVoiceButton;
        protected Button coopRulesButton;
        protected Button coopNetworkButton;

        protected readonly Color versionTextColor = new Color(0.75f, 0.75f, 0.75f, 1);
        protected readonly Color versionShadowColor = new Color(0.15f, 0.15f, 0.15f, 1);

        protected bool saveSettings = false;

        protected KeyCode toggleClosedBinding;

        #endregion

        #region Constructors

        public DaggerfallPauseOptionsWindow(IUserInterfaceManager uiManager, IUserInterfaceWindow previousWindow = null)
            : base(uiManager, previousWindow)
        {
            // Prevent duplicate close calls with base class's exitKey (Escape)
            AllowCancel = false;
        }

        #endregion

        #region Overrides

        protected override void Setup()
        {
            // Load native texture
            nativeTexture = DaggerfallUI.GetTextureFromImg(nativeImgName);
            if (!nativeTexture)
                throw new Exception("DaggerfallOptionsWindow: Could not load native texture.");

            // Always dim background
            ParentPanel.BackgroundColor = ScreenDimColor;

            // Native options panel
            optionsPanel.HorizontalAlignment = HorizontalAlignment.Center;
            optionsPanel.Position = new Vector2(0, 40);
            optionsPanel.Size = TextureReplacement.GetSize(nativeTexture, nativeImgName);
            optionsPanel.BackgroundColor = Color.black;
            optionsPanel.BackgroundTexture = nativeTexture;
            NativePanel.Components.Add(optionsPanel);

            dropdown = new PauseOptionsDropdown(uiManager);
            ParentPanel.Components.Add(dropdown);

            // Exit game
            Button exitButton = DaggerfallUI.AddButton(new Rect(101, 4, 45, 16), optionsPanel);
            exitButton.OnMouseClick += ExitButton_OnMouseClick;
            exitButton.Hotkey = DaggerfallShortcut.GetBinding(DaggerfallShortcut.Buttons.OptionsExit);

            // Continue
            Button continueButton = DaggerfallUI.AddButton(new Rect(76, 60, 70, 17), optionsPanel);
            continueButton.OnMouseClick += ContinueButton_OnMouseClick;
            continueButton.Hotkey = DaggerfallShortcut.GetBinding(DaggerfallShortcut.Buttons.OptionsContinue);

            // Save game
            Button saveButton = DaggerfallUI.AddButton(new Rect(4, 4, 45, 16), optionsPanel);
            //saveButton.BackgroundColor = DaggerfallUI.DaggerfallUnityNotImplementedColor;
            saveButton.OnMouseClick += SaveButton_OnMouseClick;
            saveButton.Hotkey = DaggerfallShortcut.GetBinding(DaggerfallShortcut.Buttons.OptionsSave);

            // Load game
            Button loadButton = DaggerfallUI.AddButton(new Rect(52, 4, 46, 16), optionsPanel);
            //loadButton.BackgroundColor = DaggerfallUI.DaggerfallUnityNotImplementedColor;
            loadButton.OnMouseClick += LoadButton_OnMouseClick;
            loadButton.Hotkey = DaggerfallShortcut.GetBinding(DaggerfallShortcut.Buttons.OptionsLoad);

            // Sound Bar
            Button soundPanel = DaggerfallUI.AddButton(new Rect(6.15f, 23.20f, barMaxLength, 5.5f), optionsPanel);
            soundPanel.OnMouseClick += SoundBar_OnMouseClick;
            soundBar = DaggerfallUI.AddPanel(new Rect(0f, 1f, DaggerfallUnity.Settings.SoundVolume * barMaxLength, 3.5f), soundPanel);
            soundBar.BackgroundColor = DaggerfallUI.DaggerfallUnityDefaultCheckboxToggleColor;

            // Music Bar
            Button musicPanel = DaggerfallUI.AddButton(new Rect(6.15f, 30.85f, barMaxLength, 5.5f), optionsPanel);
            musicPanel.OnMouseClick += MusicBar_OnMouseClick;
            musicBar = DaggerfallUI.AddPanel(new Rect(0f, 1f, DaggerfallUnity.Settings.MusicVolume * barMaxLength, 3.5f), musicPanel);
            musicBar.BackgroundColor = DaggerfallUI.DaggerfallUnityDefaultCheckboxToggleColor;

            // Detail level
            Button detailButton = DaggerfallUI.AddButton(new Rect(6.15f, 39f, barMaxLength, 5.5f), optionsPanel);
            detailButton.OnMouseClick += DetailButton_OnMouseClick;
            detailBar = DaggerfallUI.AddPanel(new Rect(0f, 1f, GetDetailBarWidth(QualitySettings.GetQualityLevel()), 3.5f), detailButton);
            detailBar.BackgroundColor = DaggerfallUI.DaggerfallUnityDefaultCheckboxToggleColor;

            // Controls
            Button controlsButton = DaggerfallUI.AddButton(new Rect(5, 60, 70, 17), optionsPanel);
            controlsButton.OnMouseClick += ControlsButton_OnMouseClick;
            controlsButton.Hotkey = DaggerfallShortcut.GetBinding(DaggerfallShortcut.Buttons.OptionsControls);

            // Full screen
            Button fullScreenButton = DaggerfallUI.AddButton(new Rect(5, 47, 70, 8), optionsPanel);
            fullScreenButton.OnMouseClick += FullScreenButton_OnMouseClick;
            fullScreenButton.Hotkey = DaggerfallShortcut.GetBinding(DaggerfallShortcut.Buttons.OptionsFullScreen);
            fullScreenTick = DaggerfallUI.AddPanel(new Rect(64f, 3.2f, 3.7f, 3.2f), fullScreenButton);
            fullScreenTick.BackgroundColor = DaggerfallUI.DaggerfallUnityDefaultCheckboxToggleColor;
            fullScreenTick.Enabled = !DaggerfallUnity.Settings.LargeHUD;

            // Head bobbing
            Button headBobbingButton = DaggerfallUI.AddButton(new Rect(76, 47, 70, 8), optionsPanel);
            headBobbingButton.OnMouseClick += HeadBobbingButton_OnMouseClick;
            headBobbingButton.Hotkey = DaggerfallShortcut.GetBinding(DaggerfallShortcut.Buttons.OptionsHeadBobbing);
            headBobbingTick = DaggerfallUI.AddPanel(new Rect(64f, 3.2f, 3.7f, 3.2f), headBobbingButton);
            headBobbingTick.BackgroundColor = DaggerfallUI.DaggerfallUnityDefaultCheckboxToggleColor;
            headBobbingTick.Enabled = DaggerfallUnity.Settings.HeadBobbing;

            // Set version text
            versionTextLabel = new TextLabel();
            versionTextLabel.Text = string.Format("{0} {1} {2}", VersionInfo.DaggerfallUnityProductName, VersionInfo.DaggerfallUnityStatus, VersionInfo.DaggerfallUnityVersion);
            versionTextLabel.TextColor = versionTextColor;
            versionTextLabel.ShadowColor = versionShadowColor;
            versionTextLabel.ShadowPosition = Vector2.one;
            versionTextLabel.HorizontalAlignment = HorizontalAlignment.Right;
            ParentPanel.Components.Add(versionTextLabel);

            // Co-op buttons: always created here (Setup() runs once per window lifetime, so gating on
            // CoopSkins.IsNetworked here could miss a session that starts a moment later). Visibility is
            // refreshed in OnPush() every time the window opens.
            // Plain stone buttons (see CoopUi) at 2/3 of the stone picture's size, proportions kept: a pair stacked
            // on each side of the options panel, NETWORK and RULES side by side under it
            const float coopWidth = 74f / 1.5f;
            const float coopHeight = 25f / 1.5f;
            const float coopGap = 3f;       // between the buttons and the panel; the buttons touch each other
            float panelLeft = (NativePanel.Size.x - optionsPanel.Size.x) * 0.5f;
            float panelRight = panelLeft + optionsPanel.Size.x;
            float pairTop = optionsPanel.Position.y + (optionsPanel.Size.y - coopHeight * 2f) * 0.5f;
            float leftX = panelLeft - coopGap - coopWidth;
            float rightX = panelRight + coopGap;
            float bottomY = optionsPanel.Position.y + optionsPanel.Size.y + coopGap;
            float bottomX = NativePanel.Size.x * 0.5f - coopWidth;

            changeSkinButton = CoopPauseButton(new Rect(leftX, pairTop, coopWidth, coopHeight), "APPEARANCE");
            changeSkinButton.OnMouseClick += ChangeSkinButton_OnMouseClick;

            coopVoiceButton = CoopPauseButton(new Rect(leftX, pairTop + coopHeight, coopWidth, coopHeight), "VOICE SETTINGS");
            coopVoiceButton.OnMouseClick += CoopVoiceButton_OnMouseClick;

            coopSaveButton = CoopPauseButton(new Rect(rightX, pairTop, coopWidth, coopHeight), "CO-OP SAVE");
            coopSaveButton.OnMouseClick += CoopSaveButton_OnMouseClick;

            coopLoadButton = CoopPauseButton(new Rect(rightX, pairTop + coopHeight, coopWidth, coopHeight), "CO-OP LOAD");
            coopLoadButton.OnMouseClick += CoopLoadButton_OnMouseClick;

            // Hosting and joining (Mirror's own menu is no longer drawn over this screen)
            coopNetworkButton = CoopPauseButton(new Rect(bottomX, bottomY, coopWidth, coopHeight), "NETWORK");
            coopNetworkButton.OnMouseClick += (sender, position) =>
            {
                DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
                uiManager.PushWindow(new CoopMod.CoopConnectWindow(uiManager));
            };

            coopRulesButton = CoopPauseButton(new Rect(bottomX + coopWidth, bottomY, coopWidth, coopHeight), "CO-OP RULES");
            coopRulesButton.OnMouseClick += (sender, position) =>
            {
                DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
                uiManager.PushWindow(new CoopRulesWindow(uiManager, this));
            };

            RefreshCoopButtonVisibility();
        }

        // A co-op button: plain stone, its words shrunk to fit if they must
        private Button CoopPauseButton(Rect rect, string text)
        {
            Button button = CoopMod.CoopUi.AddButton(rect, NativePanel);
            button.Label.Text = text;
            button.Label.TextScale = 0.7f;
            if (button.Label.TextWidth > rect.width - 4f)
                button.Label.TextScale = 0.7f * (rect.width - 4f) / button.Label.TextWidth;
            return button;
        }

        private void RefreshCoopButtonVisibility()
        {
            bool networked = CoopSkins.IsNetworked;
            if (changeSkinButton != null)
            {
                // A familiar keeps its own skin; its button opens its menu: who to follow, and its colours
                changeSkinButton.Enabled = networked;
                changeSkinButton.Label.Text = CoopMod.CoopFamiliar.Active ? CoopMod.CoopFamiliar.Word.ToUpper() : "APPEARANCE";
            }
            if (coopSaveButton != null)
                coopSaveButton.Enabled = networked;
            if (coopLoadButton != null)
                coopLoadButton.Enabled = networked;
            if (coopVoiceButton != null)
                coopVoiceButton.Enabled = networked;
            if (coopRulesButton != null)
            {
                // The dials are for playing alone too
                coopRulesButton.Enabled = true;
                coopRulesButton.Label.Text = networked ? "CO-OP RULES" : "RULES";
            }
        }

        public override void OnPush()
        {
            base.OnPush();

            toggleClosedBinding = InputManager.Instance.GetBinding(InputManager.Actions.Escape);

            hud = DaggerfallUI.Instance.DaggerfallHUD;
            if (fullScreenTick != null)
                fullScreenTick.Enabled = !DaggerfallUnity.Settings.LargeHUD;

            RefreshCoopButtonVisibility();
        }

        public override void Update()
        {
            base.Update();

            // Update pause-persistent HUD elements
            if (hud != null)
            {
                hud.LargeHUD.Update();
                hud.ActiveSpells.Update();
                hud.EscortingFaces.Update();
                hud.HUDVitals.Update();
            }

            // Scale version text based on native panel scaling
            versionTextLabel.TextScale = NativePanel.LocalScale.x * 0.75f;
            dropdown.Scale = NativePanel.LocalScale;

            if (DaggerfallUI.Instance.HotkeySequenceProcessed == HotkeySequence.HotkeySequenceProcessStatus.NotFound)
            {
                // Toggle window closed with same hotkey used to open it
                if (InputManager.Instance.GetKeyUp(toggleClosedBinding) || InputManager.Instance.GetBackButtonUp())
                    CloseWindow();
            }
        }

        public override void Draw()
        {
            base.Draw();

            // Draw pause-persistent HUD elements
            if (hud != null)
            {
                hud.LargeHUD.Draw();
                hud.ActiveSpells.Draw();
                hud.EscortingFaces.Draw();
                hud.HUDVitals.Draw();
            }
        }

        public override void OnPop()
        {
            base.OnPop();

            dropdown.SetDropdownExpand(false);

            if (saveSettings)
                DaggerfallUnity.Settings.SaveSettings();
        }

        #endregion

        #region Private Helpers

        private static float GetDetailBarWidth(int value)
        {
            return Mathf.Lerp(0, barMaxLength, value / (float)(QualitySettings.names.Length - 1));
        }

        #endregion

        #region Event Handlers

        private void SoundBar_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            // make it easier to max out or mute volume
            if ((position.x / barMaxLength) > 0.99f)
                position.x = barMaxLength;
            else if ((position.x / barMaxLength) < 0.01f)
                position.x = 0;
            // resize panel to where user clicked
            soundBar.Size = new Vector2(position.x, 3.5f);
            DaggerfallUnity.Settings.SoundVolume = (float)Math.Round((position.x / barMaxLength), 2);
            if (!saveSettings)
                saveSettings = true;
        }
        private void MusicBar_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            // make it easier to max out or mute volume
            if ((position.x / barMaxLength) > 0.99f)
                position.x = barMaxLength;
            else if ((position.x / barMaxLength) < 0.01f)
                position.x = 0;
            // resize panel to where user clicked
            musicBar.Size = new Vector2(position.x, 3.5f);
            DaggerfallUnity.Settings.MusicVolume = (float)Math.Round((position.x / barMaxLength), 2);
            if (!saveSettings)
                saveSettings = true;
        }

        private void DetailButton_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            int value = Mathf.RoundToInt(Mathf.Lerp(0, QualitySettings.names.Length - 1, position.x / sender.Size.x));
            detailBar.Size = new Vector2(GetDetailBarWidth(value), detailBar.Size.y);
            QualitySettings.SetQualityLevel(DaggerfallUnity.Settings.QualityLevel = value);
            GameManager.UpdateShadowDistance();
            GameManager.UpdateShadowResolution();
            if (!saveSettings)
                saveSettings = true;
        }

        // Co-op: set by the mod. Returns true when it took EXIT (left the session, queued the title menu)
        public static System.Func<bool> CoopQuitToMenu;

        private void ExitButton_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            DaggerfallMessageBox confirmExitBox = new DaggerfallMessageBox(uiManager, DaggerfallMessageBox.CommonMessageBoxButtons.YesNo, strAreYouSure, this);
            confirmExitBox.OnButtonClick += ConfirmExitBox_OnButtonClick;
            confirmExitBox.Show();
        }

        private void ConfirmExitBox_OnButtonClick(DaggerfallMessageBox sender, DaggerfallMessageBox.MessageBoxButtons messageBoxButton)
        {
            sender.CloseWindow();
            if (messageBoxButton == DaggerfallMessageBox.MessageBoxButtons.Yes)
            {
                if (saveSettings)
                    DaggerfallUnity.Settings.SaveSettings();

                // Co-op: EXIT leaves the session and goes back to the title menu; its own EXIT closes the game
                if (CoopQuitToMenu != null && CoopQuitToMenu())
                {
                    CancelWindow();
                    return;
                }

                DaggerfallUI.PostMessage(DaggerfallUIMessages.dfuiExitGame);
                CancelWindow();
            }
        }

        private void ContinueButton_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            CancelWindow();
        }

        private void SaveButton_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            if (GameManager.Instance.SaveLoadManager.IsSavingPrevented)
                DaggerfallUI.MessageBox(TextManager.Instance.GetLocalizedText("cannotSaveNow"));
            else
                uiManager.PushWindow(UIWindowFactory.GetInstanceWithArgs(UIWindowType.UnitySaveGame, new object[] { uiManager, DaggerfallUnitySaveGameWindow.Modes.SaveGame, this, false }));
        }

        private void LoadButton_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            uiManager.PushWindow(UIWindowFactory.GetInstanceWithArgs(UIWindowType.UnitySaveGame, new object[] { uiManager, DaggerfallUnitySaveGameWindow.Modes.LoadGame, this, false }));
        }

        private void ControlsButton_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            uiManager.PostMessage(DaggerfallUIMessages.dfuiOpenControlsWindow);
        }

        private void FullScreenButton_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);

            // Fullscreen button toggles large HUD setting
            DaggerfallUnity.Settings.LargeHUD = !DaggerfallUnity.Settings.LargeHUD;
            fullScreenTick.Enabled = !DaggerfallUnity.Settings.LargeHUD;

            if (!saveSettings)
                saveSettings = true;
        }

        private void HeadBobbingButton_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            //Debug.Log("Head Bobbing clicked, position: x: " + position.x + ", y: " + position.y);
            DaggerfallUnity.Settings.HeadBobbing = !DaggerfallUnity.Settings.HeadBobbing;
            headBobbingTick.Enabled = DaggerfallUnity.Settings.HeadBobbing;
            if (!saveSettings)
                saveSettings = true;
        }

        private void ChangeSkinButton_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            if (CoopMod.CoopFamiliar.Active)
                uiManager.PushWindow(new CoopMod.FamiliarMenuWindow(uiManager));
            else
                uiManager.PushWindow(new CoopMod.SkinSelectWindow(uiManager));
        }

        private void CoopSaveButton_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            CoopMod.CoopWorldState.PauseMenuCoopSave();
        }

        private void CoopLoadButton_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            CoopMod.CoopWorldState.PauseMenuCoopLoad();
        }

        private void CoopVoiceButton_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            uiManager.PushWindow(new CoopMod.VoiceSettingsWindow(uiManager));
        }

        #endregion
    }
}