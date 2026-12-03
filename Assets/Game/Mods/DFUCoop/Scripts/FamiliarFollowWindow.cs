using System.Collections.Generic;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    // Familiar's choice of player to follow. Shown at the bonfire instead of the start choices, and from the
    // pause menu any time after. Picking a player goes to them immediately.
    public class FamiliarFollowWindow : DaggerfallPopupWindow
    {
        const int width = 240;
        const int rowHeight = 16;
        const int rowGap = 2;
        const int maxRows = 7;

        Panel mainPanel = new Panel();

        public FamiliarFollowWindow(IUserInterfaceManager uiManager)
            : base(uiManager)
        {
        }

        protected override void Setup()
        {
            List<PlayerProxySync> others = new List<PlayerProxySync>();
            foreach (PlayerProxySync player in PlayerProxySync.AllPlayers)
            {
                if (player != null && !player.isLocalPlayer && others.Count < maxRows)
                    others.Add(player);
            }
            others.Sort((a, b) => a.netId.CompareTo(b.netId));

            bool inRoom = CoopSpawnRedirect.InPurgatory;
            int rows = Mathf.Max(1, others.Count);
            int height = 24 + rows * (rowHeight + rowGap) + 8 + rowHeight + 8;

            mainPanel.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.VerticalAlignment = VerticalAlignment.Middle;
            mainPanel.Size = new Vector2(width, height);
            mainPanel.BackgroundColor = new Color(0.08f, 0.08f, 0.08f, 0.95f);
            NativePanel.Components.Add(mainPanel);

            TextLabel title = new TextLabel();
            title.Text = "WHO WILL YOU FOLLOW?";
            title.Position = new Vector2(0, 8);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.Components.Add(title);

            float y = 24;
            if (others.Count == 0)
            {
                TextLabel nobody = new TextLabel();
                nobody.Text = "NOBODY ELSE IS HERE YET.";
                nobody.Position = new Vector2(0, y + 4);
                nobody.HorizontalAlignment = HorizontalAlignment.Center;
                nobody.TextScale = 0.75f;
                mainPanel.Components.Add(nobody);
                y += rowHeight + rowGap;
            }

            foreach (PlayerProxySync other in others)
            {
                PlayerProxySync player = other;
                bool inWorld = player.WhereKey != "";

                string name = string.IsNullOrEmpty(player.StatusName) ? "PLAYER" : player.StatusName.ToUpper();
                string place = inWorld
                    ? (string.IsNullOrEmpty(player.StatusLocation) ? "" : " - " + player.StatusLocation.ToUpper())
                    : " - NOT IN THE WORLD YET";

                Button row = CoopUi.AddButton(new Rect(10, y, width - 20, rowHeight), mainPanel);
                row.Label.Text = name + place;
                row.Label.TextScale = 0.75f;
                row.BackgroundColor = inWorld ? new Color(0.2f, 0.25f, 0.4f, 1f) : new Color(0.18f, 0.18f, 0.22f, 1f);
                row.OnMouseClick += (s, p) =>
                {
                    DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
                    CloseWindow();
                    if (CoopFamiliar.Instance != null)
                        CoopFamiliar.Instance.Follow(player, true);
                };

                y += rowHeight + rowGap;
            }

            y += 8;

            // Still in Purgatory with nobody to follow: normal starts are open to familiars too
            if (inRoom)
            {
                Button alone = CoopUi.AddButton(new Rect(10, y, 100, rowHeight), mainPanel);
                alone.Label.Text = "GO ALONE";
                alone.Label.TextScale = 0.8f;
                alone.BackgroundColor = new Color(0.2f, 0.4f, 0.2f, 1f);
                alone.OnMouseClick += (s, p) =>
                {
                    DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
                    CloseWindow();
                    uiManager.PushWindow(new SpawnChoicePromptWindow(uiManager));
                };
            }

            Button close = CoopUi.AddButton(new Rect(width - 76, y, 66, rowHeight), mainPanel);
            close.Label.Text = "CLOSE";
            close.Label.TextScale = 0.8f;
            close.BackgroundColor = new Color(0.3f, 0.15f, 0.15f, 1f);
            close.OnMouseClick += (s, p) => CloseWindow();
        }
    }
}
