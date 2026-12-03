using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    // Esc menu, playing as a familiar: who to follow, going to them now, and how far away is too far
    // (past the tether the familiar is brought back to the followed player).
    public class FamiliarMenuWindow : DaggerfallPopupWindow
    {
        const int width = 240;
        const int height = 178;

        Panel mainPanel = new Panel();
        TextLabel followedLabel;
        Button warpButton;
        Button clearButton;
        readonly Button[] tetherButtons = new Button[3];
        string shownName;

        public FamiliarMenuWindow(IUserInterfaceManager uiManager)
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
            title.Text = CoopFamiliar.Word.ToUpper();
            title.Position = new Vector2(0, 8);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.Components.Add(title);

            followedLabel = new TextLabel();
            followedLabel.Position = new Vector2(0, 24);
            followedLabel.HorizontalAlignment = HorizontalAlignment.Center;
            followedLabel.TextScale = 0.8f;
            followedLabel.TextColor = new Color(1f, 0.92f, 0.6f, 1f);
            mainPanel.Components.Add(followedLabel);

            // Who to follow
            Button choose = CoopUi.AddButton(new Rect(10, 38, 108, 16), mainPanel);
            choose.Label.Text = "SET FOLLOWED";
            choose.Label.TextScale = 0.8f;
            choose.BackgroundColor = new Color(0.2f, 0.25f, 0.4f, 1f);
            choose.OnMouseClick += (s, p) => uiManager.PushWindow(new FamiliarFollowWindow(uiManager));

            clearButton = CoopUi.AddButton(new Rect(width - 118, 38, 108, 16), mainPanel);
            clearButton.Label.Text = "CLEAR FOLLOWED";
            clearButton.Label.TextScale = 0.8f;
            clearButton.BackgroundColor = new Color(0.3f, 0.2f, 0.2f, 1f);
            clearButton.OnMouseClick += (s, p) =>
            {
                CoopFamiliar.ClearFollow();
                Refresh();
            };

            // To them now
            warpButton = CoopUi.AddButton(new Rect(10, 58, width - 20, 16), mainPanel);
            warpButton.Label.Text = "WARP TO FOLLOWED PLAYER";
            warpButton.Label.TextScale = 0.8f;
            warpButton.BackgroundColor = new Color(0.2f, 0.4f, 0.2f, 1f);
            warpButton.OnMouseClick += (s, p) =>
            {
                CloseWindow();
                CoopFamiliar.WarpToFollowed();
            };

            // Tether
            TextLabel tether = new TextLabel();
            tether.Text = "TETHER: WARPED BACK TO THEM PAST THIS DISTANCE";
            tether.Position = new Vector2(0, 84);
            tether.HorizontalAlignment = HorizontalAlignment.Center;
            tether.TextScale = 0.6f;
            mainPanel.Components.Add(tether);

            string[] names = { "CLOSE 10 M", "FAR 50 M", "NONE" };
            int buttonWidth = (width - 20 - 2 * 4) / 3;
            for (int i = 0; i < tetherButtons.Length; i++)
            {
                int mode = i;
                Button button = CoopUi.AddButton(new Rect(10 + i * (buttonWidth + 4), 96, buttonWidth, 16), mainPanel);
                button.Label.Text = names[i];
                button.Label.TextScale = 0.75f;
                button.OnMouseClick += (s, p) =>
                {
                    CoopFamiliar.TetherMode = mode;
                    Refresh();
                };
                tetherButtons[i] = button;
            }

            // The creature's colours (see SkinSelectWindow)
            Button looks = CoopUi.AddButton(new Rect(10, 122, width - 20, 16), mainPanel);
            looks.Label.Text = "APPEARANCE";
            looks.Label.TextScale = 0.8f;
            looks.OnMouseClick += (s, p) => uiManager.PushWindow(new SkinSelectWindow(uiManager));

            Button close = CoopUi.AddButton(new Rect((width - 66) / 2, height - 26, 66, 16), mainPanel);
            close.Label.Text = "CLOSE";
            close.Label.TextScale = 0.8f;
            close.BackgroundColor = new Color(0.3f, 0.15f, 0.15f, 1f);
            close.OnMouseClick += (s, p) => CloseWindow();

            Refresh();
        }

        public override void Update()
        {
            base.Update();

            // The follow window closes back onto this one: pick up its choice
            string name = CoopFamiliar.FollowedName;
            if (name != shownName)
                Refresh();
        }

        void Refresh()
        {
            shownName = CoopFamiliar.FollowedName;
            bool following = shownName != null;

            followedLabel.Text = following ? "FOLLOWING " + shownName.ToUpper() : "FOLLOWING NO ONE";
            clearButton.Enabled = following;
            warpButton.Enabled = following;

            for (int i = 0; i < tetherButtons.Length; i++)
            {
                tetherButtons[i].BackgroundColor = i == CoopFamiliar.TetherMode
                    ? new Color(0.15f, 0.35f, 0.15f, 1f)
                    : new Color(0.2f, 0.2f, 0.2f, 1f);
            }
        }
    }
}
