using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    public enum JailResponse : byte
    {
        Ok = 0,
        NotYet = 1,
        Bail = 2
    }

    public class JailAdvancePromptWindow : DaggerfallPopupWindow
    {
        const int width = 240;
        const int height = 110;

        Panel mainPanel = new Panel();
        TextLabel messageLabel = new TextLabel();
        int bailCost;
        System.Action<JailResponse> onResponse;

        public JailAdvancePromptWindow(IUserInterfaceManager uiManager, int bailCost, System.Action<JailResponse> onResponse)
            : base(uiManager)
        {
            this.bailCost = bailCost;
            this.onResponse = onResponse;
            AllowCancel = false;
        }

        protected override void Setup()
        {
            mainPanel.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.VerticalAlignment = VerticalAlignment.Middle;
            mainPanel.Size = new Vector2(width, height);
            mainPanel.BackgroundColor = new Color(0.08f, 0.08f, 0.08f, 0.95f);
            NativePanel.Components.Add(mainPanel);

            messageLabel.Text = "A PLAYER IS JAILED.";
            messageLabel.Position = new Vector2(0, 6);
            messageLabel.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.Components.Add(messageLabel);

            TextLabel subLabel = new TextLabel();
            subLabel.Text = "ADVANCE TIME TO RELEASE THEM?";
            subLabel.Position = new Vector2(0, 20);
            subLabel.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.Components.Add(subLabel);

            Button okButton = CoopUi.AddButton(new Rect(12, 60, 60, 18), mainPanel);
            okButton.Label.Text = "OK";
            okButton.BackgroundColor = new Color(0.2f, 0.4f, 0.2f, 1f);
            okButton.OnMouseClick += (s, p) => Respond(JailResponse.Ok);

            Button notYetButton = CoopUi.AddButton(new Rect(90, 60, 60, 18), mainPanel);
            notYetButton.Label.Text = "NOT YET";
            notYetButton.BackgroundColor = new Color(0.35f, 0.15f, 0.15f, 1f);
            notYetButton.OnMouseClick += (s, p) => Respond(JailResponse.NotYet);

            Button bailButton = CoopUi.AddButton(new Rect(168, 60, 60, 18), mainPanel);
            bailButton.Label.Text = "BAIL (" + bailCost + ")";
            bailButton.Label.TextScale = 0.85f;
            bailButton.BackgroundColor = new Color(0.2f, 0.25f, 0.4f, 1f);
            bailButton.OnMouseClick += (s, p) => Respond(JailResponse.Bail);
        }

        private void Respond(JailResponse response)
        {
            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);

            if (response == JailResponse.Bail)
                GameManager.Instance.PlayerEntity.DeductGoldAmount(bailCost);

            onResponse?.Invoke(response);
            CloseWindow();
        }
    }
}
