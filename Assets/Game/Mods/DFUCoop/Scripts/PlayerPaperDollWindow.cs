using UnityEngine;
using DaggerfallConnect.Utility;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Utility;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.Utility;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    // Another player's paper doll (Grab mode activate on a player). Rendered by the OTHER player's game, where
    // their equipment lives, and received as a PNG - see "Co-op interact" in PlayerProxySync. Click, activate
    // or Escape to hide.
    public class PlayerPaperDollWindow : DaggerfallPopupWindow
    {
        const int dollWidth = PaperDollRenderer.paperDollWidth;
        const int dollHeight = PaperDollRenderer.paperDollHeight;
        const int margin = 4;
        const int titleHeight = 10;

        // Same crop as DFU's PaperDoll panel for the racial background
        static readonly DFSize backgroundFullSize = new DFSize(125, 198);
        static readonly Rect backgroundSubRect = new Rect(8, 7, dollWidth, dollHeight);

        static PaperDollRenderer localRenderer;

        Panel mainPanel = new Panel();
        Panel backgroundPanel = new Panel();
        Panel dollPanel = new Panel();

        readonly string playerName;
        readonly string backgroundName;
        readonly Texture2D dollTexture;
        bool closing;

        public PlayerPaperDollWindow(IUserInterfaceManager uiManager, string playerName, string backgroundName, byte[] png)
            : base(uiManager)
        {
            this.playerName = playerName;
            this.backgroundName = backgroundName;

            // Linear, matching the texture the PNG was encoded from (see PaperDollRenderer)
            dollTexture = new Texture2D(2, 2, TextureFormat.ARGB32, false, true);
            dollTexture.LoadImage(png);
            dollTexture.filterMode = DaggerfallUI.Instance.GlobalFilterMode;
        }

        // Render the LOCAL player's paper doll at classic size, return it as PNG.
        public static byte[] RenderLocalPng()
        {
            if (localRenderer == null)
                localRenderer = new PaperDollRenderer(1f);

            localRenderer.Refresh(PaperDollRenderer.LayerFlags.All, GameManager.Instance.PlayerEntity);
            return localRenderer.PaperDollTexture.EncodeToPNG();
        }

        public static string LocalBackgroundName()
        {
            PlayerEntity pe = GameManager.Instance.PlayerEntity;
            return (pe != null && pe.RaceTemplate != null) ? pe.RaceTemplate.PaperDollBackground : "";
        }

        protected override void Setup()
        {
            mainPanel.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.VerticalAlignment = VerticalAlignment.Middle;
            mainPanel.Size = new Vector2(dollWidth + margin * 2, dollHeight + titleHeight + margin * 2);
            mainPanel.BackgroundColor = new Color(0.08f, 0.08f, 0.08f, 0.95f);
            NativePanel.Components.Add(mainPanel);

            TextLabel title = new TextLabel();
            title.Text = playerName;
            title.HorizontalAlignment = HorizontalAlignment.Center;
            title.Position = new Vector2(0, margin);
            mainPanel.Components.Add(title);

            Vector2 dollPosition = new Vector2(margin, margin + titleHeight);

            backgroundPanel.Position = dollPosition;
            backgroundPanel.Size = new Vector2(dollWidth, dollHeight);
            backgroundPanel.BackgroundColor = Color.black;
            mainPanel.Components.Add(backgroundPanel);

            if (!string.IsNullOrEmpty(backgroundName))
            {
                Texture2D background = ImageReader.GetTexture(backgroundName, 0, 0, false);
                if (background != null)
                    backgroundPanel.BackgroundTexture = ImageReader.GetSubTexture(background, backgroundSubRect, backgroundFullSize);
            }

            dollPanel.Position = dollPosition;
            dollPanel.Size = new Vector2(dollWidth, dollHeight);
            dollPanel.BackgroundTexture = dollTexture;
            mainPanel.Components.Add(dollPanel);

            ParentPanel.OnMouseClick += (sender, position) => Hide();
        }

        public override void Update()
        {
            base.Update();

            KeyCode activateKey = InputManager.Instance.GetBinding(InputManager.Actions.ActivateCenterObject);
            if (InputManager.Instance.GetKeyDown(activateKey))
                Hide();
        }

        public override void OnPop()
        {
            base.OnPop();
            if (dollTexture != null)
                Object.Destroy(dollTexture);
        }

        void Hide()
        {
            if (closing)
                return;
            closing = true;
            CloseWindow();
        }
    }
}
