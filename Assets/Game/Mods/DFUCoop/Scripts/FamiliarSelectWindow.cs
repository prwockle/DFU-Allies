using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;
using DaggerfallWorkshop.Utility;

namespace CoopMod
{
    // Title screen "Play as familiar" menu: one card per familiar kind with picture and abilities.
    // Picking one starts the game as that creature. The ancestor, a spirit, has the same menu to itself
    // (the big stone cube; the small one has the animals).
    public class FamiliarSelectWindow : DaggerfallPopupWindow
    {
        // Card = carved panel (Resources/CoopUI/familiar_card, 182 x 296) drawn at this size: creature in the
        // top hollow, name and abilities on the slab below
        const int cardWidth = 92;
        const int cardHeight = 150;
        const int cardGap = 6;
        const int margin = 10;
        const float pictureWidth = 182f, pictureHeight = 296f;
        static readonly Rect hollow = new Rect(13, 12, 156, 178);      // on the full-size picture
        static readonly Rect slab = new Rect(12, 194, 158, 96);

        const int cardsAcross = 3;      // max per screen; more go on further pages
        const int top = 20;

        Panel mainPanel = new Panel();
        readonly System.Collections.Generic.List<CoopFamiliar.Breed> breeds = new System.Collections.Generic.List<CoopFamiliar.Breed>();
        readonly System.Collections.Generic.List<Button> cards = new System.Collections.Generic.List<Button>();
        int page;
        readonly bool ancestors;

        // Pictures that walk: front view frames, swapped over time
        class Walker
        {
            public Panel Picture;
            public Texture2D[] Frames;
            public int Shown = -1;
        }
        readonly System.Collections.Generic.List<Walker> walkers = new System.Collections.Generic.List<Walker>();

        public FamiliarSelectWindow(IUserInterfaceManager uiManager, IUserInterfaceWindow previous = null, bool ancestors = false)
            : base(uiManager, previous)
        {
            this.ancestors = ancestors;
        }

        protected override void Setup()
        {
            // Only creatures this game has: some need another mod
            foreach (CoopFamiliar.Breed breed in CoopFamiliar.Breeds)
            {
                if (breed.Available && breed.Spirit == ancestors)
                    breeds.Add(breed);
            }

            int across = Mathf.Min(cardsAcross, Mathf.Max(1, breeds.Count));
            int width = margin * 2 + across * cardWidth + (across - 1) * cardGap;
            int buttonsY = top + cardHeight + 6;
            int height = buttonsY + 16 + 6;

            mainPanel.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.VerticalAlignment = VerticalAlignment.Middle;
            mainPanel.Size = new Vector2(width, height);
            // No box: cards and buttons sit on the title screen
            NativePanel.Components.Add(mainPanel);

            TextLabel title = new TextLabel();
            title.Text = ancestors ? "PLAY AS ANCESTOR" : "PLAY AS FAMILIAR";
            title.Position = new Vector2(0, 6);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.Components.Add(title);

            ShowPage(0);

            if (breeds.Count > cardsAcross)
            {
                Button more = CoopUi.AddButton(new Rect(margin, buttonsY, 66, 16), mainPanel);
                more.Label.Text = "MORE";
                more.Label.TextScale = 0.8f;
                more.BackgroundColor = new Color(0.2f, 0.25f, 0.4f, 1f);
                more.OnMouseClick += (s, p) =>
                {
                    DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
                    int pages = (breeds.Count + cardsAcross - 1) / cardsAcross;
                    ShowPage((page + 1) % pages);
                };
            }

            Button back = CoopUi.AddButton(new Rect((width - 66) / 2, buttonsY, 66, 16), mainPanel);
            back.Label.Text = "BACK";
            back.Label.TextScale = 0.8f;
            back.BackgroundColor = new Color(0.3f, 0.15f, 0.15f, 1f);
            back.OnMouseClick += (s, p) => CloseWindow();
        }

        void ShowPage(int index)
        {
            foreach (Button old in cards)
                mainPanel.Components.Remove(old);
            cards.Clear();
            walkers.Clear();

            page = index;
            int first = page * cardsAcross;
            for (int i = 0; i < cardsAcross && first + i < breeds.Count; i++)
                AddCard(breeds[first + i], margin + i * (cardWidth + cardGap), top);
        }

        // Part of the full-size card picture, at the drawn card size
        static Rect Scaled(Rect part)
        {
            float sx = cardWidth / pictureWidth, sy = cardHeight / pictureHeight;
            return new Rect(part.x * sx, part.y * sy, part.width * sx, part.height * sy);
        }

        void AddCard(CoopFamiliar.Breed breed, float x, float y)
        {
            // Whole card is the button
            Button card = CoopUi.AddPlainButton(new Rect(x, y, cardWidth, cardHeight), mainPanel);
            cards.Add(card);
            Texture2D picture = CoopUi.Art("familiar_card");
            if (picture != null)
            {
                card.BackgroundTexture = picture;
                card.BackgroundTextureLayout = BackgroundLayout.StretchToFill;
            }
            else
            {
                card.BackgroundColor = new Color(0.16f, 0.17f, 0.24f, 1f);
            }
            card.OnMouseClick += (s, p) =>
            {
                DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
                AskName(breed);
            };

            // Creature, in the hollow
            Rect inHollow = Scaled(hollow);
            Panel creature = new Panel();
            creature.Position = new Vector2(inHollow.x + 2, inHollow.y + 2);
            creature.Size = new Vector2(inHollow.width - 4, inHollow.height - 4);
            creature.BackgroundTexture = CoopFamiliar.Portrait(breed.Kind);
            creature.BackgroundTextureLayout = BackgroundLayout.ScaleToFit;
            card.Components.Add(creature);

            // ...walking, if its frames are there
            Texture2D[] frames = CoopFamiliar.PortraitFrames(breed.Kind);
            if (frames != null && frames.Length > 1)
                walkers.Add(new Walker { Picture = creature, Frames = frames });

            // Name and traits, on the slab
            Rect onSlab = Scaled(slab);
            TextLabel name = new TextLabel();
            name.Text = breed.Name.ToUpper();
            name.TextScale = 0.85f;
            name.Position = new Vector2(0, onSlab.y + 1);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.ShadowColor = DaggerfallUI.DaggerfallDefaultShadowColor;
            name.ShadowPosition = DaggerfallUI.DaggerfallDefaultShadowPos;
            card.Components.Add(name);

            // Description: wrapped by hand (an empty entry is a blank line), shrunk until it fits the slab
            DaggerfallFont font = DaggerfallUI.DefaultFont;
            float textTop = onSlab.y + 10;
            float room = onSlab.height - 11;
            float width = onSlab.width - 3;
            float scale = 0.6f;
            System.Collections.Generic.List<string> lines = Layout(font, breed.Traits, width, scale);
            while (scale > 0.4f && lines.Count * LineStep(font, scale) > room)
            {
                scale -= 0.025f;
                lines = Layout(font, breed.Traits, width, scale);
            }

            float step = LineStep(font, scale);
            float lineY = textTop;
            foreach (string text in lines)
            {
                if (text.Length > 0)
                {
                    TextLabel line = new TextLabel();
                    line.Text = text;
                    line.TextScale = scale;
                    line.Position = new Vector2(onSlab.x + 1.5f, lineY);
                    line.TextColor = new Color(0.92f, 0.92f, 0.86f, 1f);
                    line.ShadowColor = new Color(0f, 0f, 0f, 0.9f);
                    line.ShadowPosition = new Vector2(0.5f, 0.5f);
                    card.Components.Add(line);
                }
                lineY += step;
            }
        }

        // The player names their creature (nothing typed = its kind's name). Esc goes back to the choice.
        void AskName(CoopFamiliar.Breed breed)
        {
            DaggerfallInputMessageBox box = new DaggerfallInputMessageBox(uiManager, this);
            box.SetTextBoxLabel("Name your " + breed.Name + ": ");
            box.TextBox.Text = "";
            box.TextBox.MaxCharacters = 24;
            box.OnGotUserInput += (sender, text) =>
            {
                sender.CloseWindow();
                CloseWindow();
                CoopFamiliar.Begin(breed.Kind, text);
            };
            box.Show();
        }

        static float LineStep(DaggerfallFont font, float scale)
        {
            return font.GlyphHeight * scale + 0.5f;
        }

        // Paragraphs to lines that fit the width at this scale; "" stays a blank line
        static System.Collections.Generic.List<string> Layout(DaggerfallFont font, string[] paragraphs, float width, float scale)
        {
            System.Collections.Generic.List<string> lines = new System.Collections.Generic.List<string>();
            foreach (string paragraph in paragraphs)
            {
                if (paragraph.Length == 0)
                {
                    lines.Add("");
                    continue;
                }

                string line = "";
                foreach (string word in paragraph.Split(' '))
                {
                    string joined = line.Length == 0 ? word : line + " " + word;
                    if (line.Length > 0 && font.CalculateTextWidth(joined, Vector2.one) * scale > width)
                    {
                        lines.Add(line);
                        line = word;
                    }
                    else
                    {
                        line = joined;
                    }
                }
                if (line.Length > 0)
                    lines.Add(line);
            }
            return lines;
        }

        public override void Update()
        {
            base.Update();

            // Unscaled time: the game clock is stopped on the title screen
            foreach (Walker walker in walkers)
            {
                int frame = (int)(Time.unscaledTime * EnemyBasics.MoveAnimSpeed) % walker.Frames.Length;
                if (frame == walker.Shown)
                    continue;
                walker.Shown = frame;
                walker.Picture.BackgroundTexture = walker.Frames[frame];
            }
        }
    }
}
