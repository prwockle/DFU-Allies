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

namespace DaggerfallWorkshop.Game.UserInterfaceWindows
{
    /// <summary>
    /// Implements the Daggerfall Start user interface to load, save, exit.
    /// </summary>
    public class DaggerfallStartWindow : DaggerfallBaseWindow
    {
        const string nativeImgName = "PICK03I0.IMG";

        Texture2D nativeTexture;

        protected Button loadGameButton;
        protected Button newGameButton;
        protected Button exitButton;

        bool isLoadGameDeferred = false;
        bool isNewGameDeferred = false;
        bool isExitGameDeferred = false;

        public DaggerfallStartWindow(IUserInterfaceManager uiManager)
            : base(uiManager)
        {
        }

        protected override void Setup()
        {
            // Load native texture
            nativeTexture = DaggerfallUI.GetTextureFromImg(nativeImgName);
            if (!nativeTexture)
                throw new Exception("DaggerfallStartWindow: Could not load native texture.");

            // Setup native panel background (Co-op: mod title screen, where it has one)
            Texture2D coopTitle = CoopMod.CoopUi.Art("start_menu");
            NativePanel.BackgroundTexture = coopTitle != null ? coopTitle : nativeTexture;

            // Co-op: candlelight flicker over the whole screen
            NativePanel.Components.Add(new CoopMod.CoopFlickerPanel(new Vector2(301, 27), 230f)
            {
                Position = Vector2.zero,
                Size = new Vector2(320, 200),
            });

            // Co-op: the mod's name at the top of the blank scroll, in the title font (dark, to read on parchment)
            DaggerfallFont titleFont = DaggerfallUI.Instance.Font2;
            TextLabel nameLabel = new TextLabel(titleFont);
            nameLabel.Text = CoopMod.CoopInfo.Name;
            float nameWidth = titleFont.CalculateTextWidth(nameLabel.Text, Vector2.one);
            nameLabel.TextScale = nameWidth > 0f ? Mathf.Min(1.6f, 200f / nameWidth) : 1.6f;
            nameLabel.TextColor = new Color(0.22f, 0.1f, 0.04f, 1f);
            nameLabel.ShadowPosition = Vector2.zero;
            // Centred, then 20 units (about an inch) to the left
            nameLabel.Position = new Vector2((320f - nameWidth * nameLabel.TextScale) * 0.5f - 20f, 36);
            NativePanel.Components.Add(nameLabel);

            // Co-op: stone buttons in a column down the middle of the screen, under the name
            const float menuWidth = 110f;
            const float menuHeight = 16f;
            const float menuGap = 3f;
            float menuY = Mathf.Max(62f, 36f + titleFont.GlyphHeight * nameLabel.TextScale + 5f);
            Func<string, Button> addMenuButton = text =>
            {
                Button menuButton = CoopMod.CoopUi.AddButton(new Rect((320f - menuWidth) * 0.5f, menuY, menuWidth, menuHeight), NativePanel);
                menuButton.Label.Text = text;
                menuButton.Label.TextScale = 0.8f;
                menuButton.OnMouseClick += (sender, position) => Debug.Log("[Title] " + text + " clicked.");
                menuY += menuHeight + menuGap;
                return menuButton;
            };

            newGameButton = addMenuButton("NEW CHARACTER");
            newGameButton.OnMouseClick += NewGameButton_OnMouseClick;
            newGameButton.Hotkey = DaggerfallShortcut.GetBinding(DaggerfallShortcut.Buttons.MainMenuStart);
            newGameButton.OnKeyboardEvent += NewGameButton_OnKeyboardEvent;

            // Resume a session from a co-op save (see CoopLoadWindow)
            Button coopLoadButton = addMenuButton("CO-OP LOAD");
            coopLoadButton.OnMouseClick += (sender, position) =>
            {
                uiManager.PushWindow(new CoopMod.CoopLoadWindow(uiManager, this));
            };

            // Load, delete and rename saves: the game's own save window
            loadGameButton = addMenuButton("SAVE MANAGER");
            loadGameButton.OnMouseClick += LoadGameButton_OnMouseClick;
            loadGameButton.Hotkey = DaggerfallShortcut.GetBinding(DaggerfallShortcut.Buttons.MainMenuLoad);
            loadGameButton.OnKeyboardEvent += LoadGameButton_OnKeyboardEvent;

            // Host or join before entering the world (see CoopLobby)
            Button networkButton = addMenuButton("NETWORK SETTINGS");
            networkButton.OnMouseClick += (sender, position) =>
            {
                uiManager.PushWindow(new CoopMod.CoopConnectWindow(uiManager, this));
            };

            exitButton = addMenuButton("EXIT");
            exitButton.OnMouseClick += ExitButton_OnMouseClick;
            exitButton.Hotkey = DaggerfallShortcut.GetBinding(DaggerfallShortcut.Buttons.MainMenuExit);
            exitButton.OnKeyboardEvent += ExitButton_OnKeyboardEvent;

            // Co-op: start straight away as a creature, no character creation. The buttons are the stone cubes
            // in the corner of the title screen picture: the big one is the ancestor, the small one the animals.
            Button ancestorButton = CoopMod.CoopUi.AddPlainButton(new Rect(17, 149, 44, 44), NativePanel);
            ancestorButton.ToolTip = defaultToolTip;
            ancestorButton.ToolTipText = "Play as an ancestor";
            ancestorButton.OnMouseClick += (sender, position) =>
            {
                DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
                uiManager.PushWindow(new CoopMod.FamiliarSelectWindow(uiManager, this, true));
            };

            Button familiarButton = CoopMod.CoopUi.AddPlainButton(new Rect(66, 167, 26, 26), NativePanel);
            familiarButton.ToolTip = defaultToolTip;
            familiarButton.ToolTipText = "Play as a familiar";
            familiarButton.OnMouseClick += (sender, position) =>
            {
                DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
                uiManager.PushWindow(new CoopMod.FamiliarSelectWindow(uiManager, this));
            };

            // Co-op: stone button (2/3 of the stone picture's size) in the bottom right corner
            const float coopWidth = 74f / 1.5f;
            const float coopHeight = 25f / 1.5f;
            float coopY = 200f - 8f - coopHeight;

            // Third-party mods DFU Allies supports - installed and enabled state
            Button modsButton = CoopMod.CoopUi.AddButton(new Rect(320f - 8f - coopWidth - 20f, coopY, coopWidth, coopHeight), NativePanel);
            modsButton.Label.Text = "MODS";
            modsButton.Label.TextScale = 0.7f;
            modsButton.OnMouseClick += (sender, position) =>
            {
                CoopMod.CoopMods.ShowWindow();
            };

            // Game and mod name with version, then who made it: small, bottom centre
            AddFooterLine("Daggerfall Unity - " + CoopMod.CoopInfo.Name.ToUpper() + " v" + CoopMod.CoopInfo.Version, 183.5f, new Color(0.78f, 0.7f, 0.5f, 0.9f));
            AddFooterLine("a " + CoopMod.CoopInfo.Author + " mod", 191f, new Color(0.65f, 0.58f, 0.42f, 0.9f));
        }

        void AddFooterLine(string text, float y, Color colour)
        {
            TextLabel line = new TextLabel();
            line.Text = text;
            // Small, and narrow enough to keep clear of the stone cubes on the left
            float width = DaggerfallUI.DefaultFont.CalculateTextWidth(text, Vector2.one);
            line.TextScale = width > 0f ? Mathf.Min(0.6f, 120f / width) : 0.6f;
            line.TextColor = colour;
            line.ShadowPosition = Vector2.zero;
            line.HorizontalAlignment = HorizontalAlignment.Center;
            line.Position = new Vector2(0, y);
            NativePanel.Components.Add(line);
        }

        public override void Update()
        {
            base.Update();
            InputManager.Instance.CursorVisible = true;

            // Co-op: whatever came before (a death, a video hiding the cursor), the mouse is free on this screen
            if (Cursor.lockState != CursorLockMode.None)
                Cursor.lockState = CursorLockMode.None;
            if (GameManager.HasInstance && GameManager.Instance.PlayerMouseLook != null)
                GameManager.Instance.PlayerMouseLook.ForceHideCursor(false);
        }

        float timer = 0;
        bool oneTime = false;
        public override void Draw()
        {
            base.Draw();

            // 100ms is enough time to ensure window drawn and event raised before user can click
            if (!oneTime && (timer += Time.realtimeSinceStartup) > 100)
            {
                RaiseOnStartFirstVisibleEvent();
                oneTime = true;
            }
        }

        void LoadGame()
        {
            uiManager.PushWindow(UIWindowFactory.GetInstanceWithArgs(UIWindowType.UnitySaveGame, new object[] { uiManager, DaggerfallUnitySaveGameWindow.Modes.LoadGame, null, true }));
        }

        void StartNewGame()
        {
            uiManager.PushWindow(UIWindowFactory.GetInstance(UIWindowType.StartNewGameWizard, uiManager));
        }

        void ExitGame()
        {
#if UNITY_EDITOR
            // Co-op: Application.Quit does nothing in the Editor
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        public override void ProcessMessages()
        {
            base.ProcessMessages();

            switch (uiManager.GetMessage())
            {
                case DaggerfallUIMessages.dfuiOpenLoadSavedGameWindow:
                    LoadGame();
                    break;
                case DaggerfallUIMessages.dfuiStartNewGame:
                    StartNewGame();
                    break;
                case DaggerfallUIMessages.dfuiExitGame:
                    ExitGame();
                    break;
            }
        }

        void LoadGameButton_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            LoadGame();
        }

        void LoadGameButton_OnKeyboardEvent(BaseScreenComponent sender, Event keyboardEvent)
        {
            if (keyboardEvent.type == EventType.KeyDown)
                isLoadGameDeferred = true;
            else if (keyboardEvent.type == EventType.KeyUp && isLoadGameDeferred)
            {
                isLoadGameDeferred = false;
                LoadGame();
            }
        }

        void NewGameButton_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            StartNewGame();
        }

        void NewGameButton_OnKeyboardEvent(BaseScreenComponent sender, Event keyboardEvent)
        {
            if (keyboardEvent.type == EventType.KeyDown)
                isNewGameDeferred = true;
            else if (keyboardEvent.type == EventType.KeyUp && isNewGameDeferred)
            {
                isNewGameDeferred = false;
                StartNewGame();
            }
        }

        void ExitButton_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            ExitGame();
        }

        void ExitButton_OnKeyboardEvent(BaseScreenComponent sender, Event keyboardEvent)
        {
            if (keyboardEvent.type == EventType.KeyDown)
                isExitGameDeferred = true;
            else if (keyboardEvent.type == EventType.KeyUp && isExitGameDeferred)
            {
                isExitGameDeferred = false;
                ExitGame();
            }
        }

        public delegate void OnStartFirstVisibleEventHandler();
        public static event OnStartFirstVisibleEventHandler OnStartFirstVisible;
        void RaiseOnStartFirstVisibleEvent()
        {
            if (OnStartFirstVisible != null)
                OnStartFirstVisible();
        }
    }
}