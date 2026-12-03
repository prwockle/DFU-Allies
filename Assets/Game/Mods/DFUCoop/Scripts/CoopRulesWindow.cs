using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    // CO-OP RULES from the pause menu: difficulty dials and party rules (see CoopRules). In a session
    // everyone can view, only the host can change; alone, the player's own.
    public class CoopRulesWindow : DaggerfallPopupWindow
    {
        const int width = 230;
        const int height = 178;

        Panel mainPanel = new Panel();
        TextLabel dealtValue, takenValue, goldValue, followValue, permadeathValue;
        TextLabel followNote, permadeathNote;
        float dealt = 1f, taken = 1f, gold = 1f;
        byte follow, permadeath;
        bool canChange;

        static readonly string[] followNotes =
        {
            "Everyone answers travel and rest prompts.",
            "Automatically fast travel and rest with the host.",
            "Everywhere the host goes, you go, no matter what.",
        };
        static readonly string[] permadeathNotes =
        {
            "Nobody reaching you in time means death.",
            "The downed wait for help as long as it takes.",
            "Unhelped, you wake outside: weak, with nothing.",
        };

        public CoopRulesWindow(IUserInterfaceManager uiManager, IUserInterfaceWindow previous = null)
            : base(uiManager, previous)
        {
        }

        protected override void Setup()
        {
            bool session = CoopRules.InSession;
            canChange = !session || CoopWorldState.Instance.isServer;
            ReadRules();

            mainPanel.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.VerticalAlignment = VerticalAlignment.Middle;
            mainPanel.Size = new Vector2(width, height);
            mainPanel.BackgroundColor = new Color(0.08f, 0.08f, 0.08f, 0.95f);
            NativePanel.Components.Add(mainPanel);

            TextLabel title = new TextLabel();
            title.Text = session ? "CO-OP RULES" : "RULES";
            title.Position = new Vector2(0, 7);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.Components.Add(title);

            TextLabel note = new TextLabel();
            note.Text = !session ? "Kept for every game you play."
                : canChange ? "For everyone in the session." : "Only the host can change these.";
            note.TextScale = 0.7f;
            note.TextColor = new Color(0.75f, 0.75f, 0.75f, 1f);
            note.Position = new Vector2(0, 19);
            note.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.Components.Add(note);

            dealtValue = AddRow(32, "DAMAGE DEALT", () => { dealt = Step(dealt, -1); Changed(); }, () => { dealt = Step(dealt, 1); Changed(); });
            takenValue = AddRow(50, "DAMAGE TAKEN", () => { taken = Step(taken, -1); Changed(); }, () => { taken = Step(taken, 1); Changed(); });
            goldValue = AddRow(68, "GOLD FOUND", () => { gold = Step(gold, -1); Changed(); }, () => { gold = Step(gold, 1); Changed(); });

            TextLabel hint = new TextLabel();
            hint.Text = "Enemies' health is never changed.";
            hint.TextScale = 0.65f;
            hint.TextColor = new Color(0.6f, 0.6f, 0.6f, 1f);
            hint.Position = new Vector2(0, 85);
            hint.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.Components.Add(hint);

            followValue = AddRow(98, "FOLLOW LEADER",
                () => { follow = Cycle(follow, -1, CoopRules.FollowNames.Length); Changed(); },
                () => { follow = Cycle(follow, 1, CoopRules.FollowNames.Length); Changed(); },
                "<", ">");
            followNote = AddNote(114);

            permadeathValue = AddRow(126, "PERMADEATH",
                () => { permadeath = Cycle(permadeath, -1, CoopRules.PermadeathNames.Length); Changed(); },
                () => { permadeath = Cycle(permadeath, 1, CoopRules.PermadeathNames.Length); Changed(); },
                "<", ">");
            permadeathNote = AddNote(142);

            Button close = CoopUi.AddButton(new Rect((width - 60) / 2, height - 20, 60, 14), mainPanel);
            close.Label.Text = "CLOSE";
            close.Label.TextScale = 0.8f;
            close.BackgroundColor = new Color(0.3f, 0.15f, 0.15f, 1f);
            close.OnMouseClick += (s, p) => CloseWindow();

            Refresh();
        }

        void ReadRules()
        {
            dealt = CoopRules.Dealt;
            taken = CoopRules.Taken;
            gold = CoopRules.Gold;
            follow = CoopRules.Follow;
            permadeath = CoopRules.Permadeath;
        }

        TextLabel AddRow(float y, string name, System.Action down, System.Action up, string downText = "-", string upText = "+")
        {
            TextLabel label = new TextLabel();
            label.Text = name;
            label.TextScale = 0.8f;
            label.Position = new Vector2(12, y + 3);
            mainPanel.Components.Add(label);

            Button minus = CoopUi.AddButton(new Rect(128, y, 16, 14), mainPanel);
            minus.Label.Text = downText;
            minus.Enabled = canChange;
            minus.OnMouseClick += (s, p) => { DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick); down(); };

            TextLabel value = new TextLabel();
            value.TextScale = 0.9f;
            value.Position = new Vector2(150, y + 3);
            mainPanel.Components.Add(value);

            Button plus = CoopUi.AddButton(new Rect(200, y, 16, 14), mainPanel);
            plus.Label.Text = upText;
            plus.Enabled = canChange;
            plus.OnMouseClick += (s, p) => { DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick); up(); };

            return value;
        }

        TextLabel AddNote(float y)
        {
            TextLabel note = new TextLabel();
            note.TextScale = 0.6f;
            note.TextColor = new Color(0.7f, 0.7f, 0.7f, 1f);
            note.Position = new Vector2(0, y);
            note.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.Components.Add(note);
            return note;
        }

        static float Step(float value, int direction)
        {
            return CoopRules.Clamp(Mathf.Round((value + direction * CoopRules.Step) * 4f) / 4f);
        }

        static byte Cycle(byte value, int direction, int count)
        {
            return (byte)(((value + direction) % count + count) % count);
        }

        void Changed()
        {
            if (!canChange)
                return;
            if (CoopRules.InSession)
                CoopWorldState.Instance.HostSetRules(dealt, taken, gold, follow, permadeath);
            else
                CoopRules.Save(dealt, taken, gold, follow, permadeath);
            Refresh();
        }

        public override void Update()
        {
            base.Update();

            // Not the host: values may be changing right now
            if (!canChange)
            {
                ReadRules();
                Refresh();
            }
        }

        void Refresh()
        {
            dealtValue.Text = Describe(dealt);
            takenValue.Text = Describe(taken);
            goldValue.Text = Describe(gold);
            followValue.Text = CoopRules.FollowNames[Mathf.Clamp(follow, 0, CoopRules.FollowNames.Length - 1)];
            permadeathValue.Text = CoopRules.PermadeathNames[Mathf.Clamp(permadeath, 0, CoopRules.PermadeathNames.Length - 1)];
            followNote.Text = followNotes[Mathf.Clamp(follow, 0, followNotes.Length - 1)];
            permadeathNote.Text = permadeathNotes[Mathf.Clamp(permadeath, 0, permadeathNotes.Length - 1)];
        }

        static string Describe(float value)
        {
            return "x" + value.ToString("0.00");
        }
    }
}
