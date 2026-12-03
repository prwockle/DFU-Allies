using System;
using UnityEngine;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    /// <summary>
    /// Popup for the other players when someone wants to rest or travel.
    /// Buttons: OK / NOT YET, plus FOLLOW when offered (travel, outdoors only).
    /// Rest until healed asks for the length instead: PARTY REST (until everyone is healed),
    /// PLAYER REST (until the requester is) or NOT YET.
    /// Escape disabled on purpose so the player must answer; the host can still close it via Dismiss if the
    /// request is cancelled or resolved elsewhere.
    /// </summary>
    public class TimeAdvancePromptWindow : DaggerfallPopupWindow
    {
        public enum Response : byte
        {
            NotYet = 0,
            Ok = 1,
            Follow = 2,
            PartyRest = 3,
        }

        private static readonly Rect boxRect = new Rect(40, 62, 240, 76);

        private readonly string message;
        private readonly bool offerFollow;
        private readonly bool restChoice;
        private readonly Action<Response> onResponse;
        private bool answered;

        public TimeAdvancePromptWindow(IUserInterfaceManager uiManager, string message, bool offerFollow, Action<Response> onResponse,
            bool restChoice = false)
            : base(uiManager)
        {
            this.restChoice = restChoice;
            this.message = message;
            this.offerFollow = offerFollow;
            this.onResponse = onResponse;
            AllowCancel = false;
        }

        protected override void Setup()
        {
            base.Setup();
            AllowCancel = false;

            // Dim whatever is behind the prompt
            ParentPanel.BackgroundColor = new Color(0f, 0f, 0f, 0.35f);

            Panel box = DaggerfallUI.AddPanel(boxRect, NativePanel);
            box.BackgroundColor = new Color(0.08f, 0.07f, 0.06f, 0.95f);

            TextLabel messageLabel = DaggerfallUI.AddTextLabel(DaggerfallUI.DefaultFont, new Vector2(0, boxRect.y + 14), message, NativePanel);
            messageLabel.HorizontalAlignment = HorizontalAlignment.Center;
            if (messageLabel.TextWidth > boxRect.width - 12)
                messageLabel.TextScale = (boxRect.width - 12) / messageLabel.TextWidth;

            float y = boxRect.y + 46;
            const float h = 16;

            if (restChoice)
            {
                TextLabel note = DaggerfallUI.AddTextLabel(DaggerfallUI.DefaultFont, new Vector2(0, boxRect.y + 28),
                    "PARTY: UNTIL EVERYONE IS HEALED.  PLAYER: UNTIL THEY ARE.", NativePanel);
                note.TextScale = 0.75f;
                if (note.TextWidth > boxRect.width - 12)
                    note.TextScale = 0.75f * (boxRect.width - 12) / note.TextWidth;
                note.TextColor = new Color(0.8f, 0.8f, 0.8f, 1f);
                note.HorizontalAlignment = HorizontalAlignment.Center;

                AddChoice(new Rect(46, y, 74, h), "PARTY REST", Response.PartyRest);
                AddChoice(new Rect(124, y, 74, h), "PLAYER REST", Response.Ok);
                AddChoice(new Rect(202, y, 72, h), "NOT YET", Response.NotYet);
            }
            else if (offerFollow)
            {
                AddChoice(new Rect(62, y, 60, h), "FOLLOW", Response.Follow);
                AddChoice(new Rect(130, y, 60, h), "OK", Response.Ok);
                AddChoice(new Rect(198, y, 60, h), "NOT YET", Response.NotYet);
            }
            else
            {
                AddChoice(new Rect(90, y, 60, h), "OK", Response.Ok);
                AddChoice(new Rect(170, y, 60, h), "NOT YET", Response.NotYet);
            }
        }

        private void AddChoice(Rect rect, string text, Response response)
        {
            Panel panel = DaggerfallUI.AddPanel(rect, NativePanel);
            CoopUi.MakeStone(panel, new Color(0.30f, 0.26f, 0.20f, 1f));

            TextLabel label = DaggerfallUI.AddTextLabel(DaggerfallUI.DefaultFont, new Vector2(0, 4), text, panel);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            if (label.TextWidth > rect.width - 4)
                label.TextScale = (rect.width - 4) / label.TextWidth;

            Button button = CoopUi.AddPlainButton(new Rect(0, 0, rect.width, rect.height), panel);
            button.OnMouseClick += (sender, position) => Answer(response);
        }

        private void Answer(Response response)
        {
            if (answered)
                return;

            answered = true;
            CloseWindow();

            if (onResponse != null)
                onResponse(response);
        }

        /// <summary>
        /// Close without answering (request cancelled or resolved by another player's answer).
        /// </summary>
        public void Dismiss()
        {
            if (answered)
                return;

            answered = true;

            if (ReferenceEquals(uiManager.TopWindow, this))
                CloseWindow();
        }
    }
}
