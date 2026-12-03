using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    public class SpawnChoicePromptWindow : DaggerfallPopupWindow
    {
        const int width = 220;
        const int height = 130;

        Panel mainPanel = new Panel();
        TextLabel messageLabel = new TextLabel();

        public SpawnChoicePromptWindow(IUserInterfaceManager uiManager)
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

            messageLabel.Position = new Vector2(0, 8);
            messageLabel.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.Components.Add(messageLabel);

            ShowReadyStage();
        }

        private void ClearButtons()
        {
            // Remove everything except the panel background and message label
            var toRemove = new System.Collections.Generic.List<BaseScreenComponent>();
            foreach (BaseScreenComponent c in mainPanel.Components)
            {
                if (c != messageLabel)
                    toRemove.Add(c);
            }
            foreach (BaseScreenComponent c in toRemove)
                mainPanel.Components.Remove(c);
        }

        private void ShowReadyStage()
        {
            ClearButtons();
            messageLabel.Text = "READY TO LEAVE THE ROOM?";

            Button readyButton = CoopUi.AddButton(new Rect(20, 40, 80, 18), mainPanel);
            readyButton.Label.Text = "READY";
            readyButton.BackgroundColor = new Color(0.2f, 0.4f, 0.2f, 1f);
            readyButton.OnMouseClick += (s, p) => ShowStartChoiceStage();

            Button notReadyButton = CoopUi.AddButton(new Rect(120, 40, 80, 18), mainPanel);
            notReadyButton.Label.Text = "NOT YET";
            notReadyButton.BackgroundColor = new Color(0.35f, 0.15f, 0.15f, 1f);
            notReadyButton.OnMouseClick += (s, p) => CloseWindow();
        }

        private void ShowStartChoiceStage()
        {
            ClearButtons();
            messageLabel.Text = "CHOOSE YOUR START";

            AddStartButton("NORMAL START", CoopSpawnHelper.StartType.Normal, 30);
            AddStartButton("RANDOM DUNGEON", CoopSpawnHelper.StartType.RandomDungeon, 52);
            AddStartButton("RANDOM CITY", CoopSpawnHelper.StartType.RandomCity, 74);
            AddStartButton("RANDOM WORLD", CoopSpawnHelper.StartType.RandomWorld, 96);
        }

        // Alone, or inviting others still in Purgatory (each answers for themselves)
        private void ShowCompanyStage(CoopSpawnHelper.StartType type)
        {
            ClearButtons();
            messageLabel.Text = CoopWorldState.StartName(type) + ": WHO GOES?";

            Button alone = CoopUi.AddButton(new Rect(20, 36, 180, 18), mainPanel);
            alone.Label.Text = "GO ALONE";
            alone.BackgroundColor = new Color(0.2f, 0.25f, 0.4f, 1f);
            alone.OnMouseClick += (s, p) =>
            {
                CloseWindow();
                CoopSpawnHelper.BeginStart(type);
            };

            Button together = CoopUi.AddButton(new Rect(20, 58, 180, 18), mainPanel);
            together.Label.Text = "GO WITH OTHERS";
            together.BackgroundColor = new Color(0.2f, 0.4f, 0.2f, 1f);
            together.OnMouseClick += (s, p) =>
            {
                CloseWindow();
                CoopSpawnHelper.Destination destination = CoopSpawnHelper.Choose(type);
                CoopWorldState.InviteOthers(destination);
                CoopSpawnHelper.BeginStart(destination);
                DaggerfallUI.AddHUDText("The others are asked to come along.", 4f);
            };

            Button back = CoopUi.AddButton(new Rect(20, 96, 180, 18), mainPanel);
            back.Label.Text = "BACK";
            back.BackgroundColor = new Color(0.35f, 0.15f, 0.15f, 1f);
            back.OnMouseClick += (s, p) => ShowStartChoiceStage();
        }

        private void AddStartButton(string label, CoopSpawnHelper.StartType type, float y)
        {
            bool implemented = CoopSpawnHelper.IsImplemented(type);

            Button button = CoopUi.AddButton(new Rect(20, y, 180, 18), mainPanel);
            button.Label.Text = implemented ? label : label + " (SOON)";
            button.BackgroundColor = implemented ? new Color(0.2f, 0.25f, 0.4f, 1f) : new Color(0.15f, 0.15f, 0.15f, 1f);

            if (implemented)
            {
                button.OnMouseClick += (s, p) =>
                {
                    // Others still in Purgatory can come along
                    if (CoopWorldState.OthersInRoom())
                    {
                        ShowCompanyStage(type);
                        return;
                    }
                    // Closes immediately; the start follows a few seconds later
                    CloseWindow();
                    CoopSpawnHelper.BeginStart(type);
                };
            }
        }
    }
}
