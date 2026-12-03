using System.Collections.Generic;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;
using DaggerfallWorkshop.Utility;

namespace CoopMod
{
    // Appearance window (was "skin select"): full-screen picture (Resources/CoopUI/appearance). Look list in
    // the left green box; chosen look, colours and size on the right parchment. (Nine small boxes under the
    // list unused.)
    public class SkinSelectWindow : DaggerfallPopupWindow
    {
        const int windowWidth = 320;
        const int windowHeight = 200;
        const int visibleRows = 9;
        const float rowHeight = 12f;
        static readonly Vector2 listAt = new Vector2(9, 48);           // inside the green box
        const float listWidth = 119f;
        const float scrollBarWidth = 6f;
        const float rightX = 145f;                                      // parchment writing area
        const float rightWidth = 160f;

        static readonly Color panelColor = new Color(0.02f, 0.02f, 0.02f, 1f);
        static readonly Color selectedColor = new Color(0.25f, 0.25f, 0.45f, 1f);
        static readonly Color rowSelectedColor = new Color(0.95f, 0.85f, 0.35f, 0.22f);
        static readonly Color headerTextColor = Color.white;
        static readonly Color sizeButtonColor = new Color(0.15f, 0.15f, 0.15f, 1f);
        static readonly Color inkColor = new Color(0.22f, 0.13f, 0.05f, 1f);   // parchment text

        // List line: category heading or skin
        class Row
        {
            public string Header;
            public SkinEntry Skin;
        }

        Panel mainPanel = new Panel();
        Panel listPanel = new Panel();
        Panel previewPanel = new Panel();
        TextLabel previewNameLabel = new TextLabel();
        VerticalScrollBar scrollBar = new VerticalScrollBar();

        List<Button> rowButtons = new List<Button>();
        List<Row> rows = new List<Row>();
        Button[] sizeButtons = new Button[3];
        SkinEntry selectedSkin;
        byte selectedSize;

        Button[] fieldButtons = new Button[CoopSkinTint.FieldCount];
        Color32[] selectedTints = CoopSkinTint.NoTints();
        HorizontalSlider brightnessSlider;
        bool settingSlider;
        int selectedField;
        Texture2D[] previewFrames;
        Texture2D[] tintedFrames;
        int shownFrame = -1;

        // Playing as a familiar: it keeps its own body, and only its colours are chosen here
        CoopFamiliar.Breed familiar;
        TextLabel sizeLabel;

        // Left to right in the window
        static readonly byte[] sizeOrder = { CoopSkins.SizeSmall, CoopSkins.SizeMedium, CoopSkins.SizeBig };
        static readonly string[] sizeLabels = { "SHORT", "AVERAGE", "TALL" };

        public SkinSelectWindow(IUserInterfaceManager uiManager)
            : base(uiManager)
        {
        }

        protected override void Setup()
        {
            mainPanel.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.VerticalAlignment = VerticalAlignment.Middle;
            mainPanel.Size = new Vector2(windowWidth, windowHeight);
            Texture2D picture = CoopUi.Art("appearance");
            if (picture != null)
                mainPanel.BackgroundTexture = picture;
            else
                mainPanel.BackgroundColor = new Color(0.08f, 0.08f, 0.08f, 0.95f);
            NativePanel.Components.Add(mainPanel);

            // Left: scrolling look list with category headings, in the green box
            listPanel.Position = listAt;
            listPanel.Size = new Vector2(listWidth, visibleRows * rowHeight);
            listPanel.OnMouseScrollUp += sender => ScrollBy(-1);
            listPanel.OnMouseScrollDown += sender => ScrollBy(1);
            mainPanel.Components.Add(listPanel);

            for (int i = 0; i < visibleRows; i++)
            {
                Button row = CoopUi.AddPlainButton(new Rect(0, i * rowHeight, listWidth - scrollBarWidth - 2, rowHeight), listPanel);
                row.Label.HorizontalAlignment = HorizontalAlignment.Left;
                row.Label.TextScale = 0.8f;
                int index = i;
                row.OnMouseClick += (sender, pos) => RowClicked(index);
                row.OnMouseScrollUp += sender => ScrollBy(-1);
                row.OnMouseScrollDown += sender => ScrollBy(1);
                rowButtons.Add(row);
            }

            BuildRows();

            scrollBar.Position = new Vector2(listWidth - scrollBarWidth - 1, 1);
            scrollBar.Size = new Vector2(scrollBarWidth, visibleRows * rowHeight - 2);
            scrollBar.DisplayUnits = visibleRows;
            scrollBar.TotalUnits = rows.Count;
            scrollBar.OnScroll += RefreshRows;
            listPanel.Components.Add(scrollBar);

            // Right, on the parchment: walking preview
            previewPanel.Position = new Vector2(rightX, 12);
            previewPanel.Size = new Vector2(rightWidth, 70);
            previewPanel.BackgroundTextureLayout = BackgroundLayout.ScaleToFit;
            mainPanel.Components.Add(previewPanel);

            previewNameLabel.Position = new Vector2(rightX, 84);
            previewNameLabel.HorizontalAlignment = HorizontalAlignment.None;
            previewNameLabel.TextColor = inkColor;
            previewNameLabel.ShadowPosition = Vector2.zero;
            mainPanel.Components.Add(previewNameLabel);

            // Tint: pick a colour field, a colour, then brightness
            float fieldWidth = (rightWidth - 2 * (CoopSkinTint.FieldCount - 1)) / CoopSkinTint.FieldCount;
            for (int i = 0; i < CoopSkinTint.FieldCount; i++)
            {
                Button button = CoopUi.AddButton(new Rect(rightX + i * (fieldWidth + 2), 95, fieldWidth, 14), mainPanel);
                button.Label.Text = CoopSkinTint.FieldNames[i];
                button.Label.TextScale = 0.75f;
                int field = i;
                button.OnMouseClick += (sender, pos) => SelectField(field);
                fieldButtons[i] = button;
            }

            float swatchWidth = rightWidth / CoopSkinTint.Swatches.Length;
            for (int i = 0; i < CoopSkinTint.Swatches.Length; i++)
            {
                Button swatch = CoopUi.AddPlainButton(new Rect(rightX + i * swatchWidth, 112, swatchWidth - 1, 11), mainPanel);
                Color32 colour = CoopSkinTint.Swatches[i];
                if (colour.a == 0)
                {
                    // "No tint" swatch
                    swatch.BackgroundColor = panelColor;
                    swatch.Label.Text = "X";
                    swatch.Label.TextScale = 0.75f;
                }
                else
                {
                    swatch.BackgroundColor = colour;
                }
                swatch.OnMouseClick += (sender, pos) => PickColour(colour);
            }

            // Brightness of the selected field's tint
            TextLabel brightLabel = new TextLabel();
            brightLabel.Text = "BRIGHT";
            brightLabel.TextScale = 0.75f;
            brightLabel.TextColor = inkColor;
            brightLabel.ShadowPosition = Vector2.zero;
            brightLabel.Position = new Vector2(rightX, 128);
            mainPanel.Components.Add(brightLabel);

            brightnessSlider = DaggerfallUI.AddSlider(
                new Vector2(rightX + 34, 129),
                rightWidth - 34 - 18,
                slider => slider.SetIndicator(0, CoopSkinTint.BrightnessMax, CoopSkinTint.BrightnessDefault),
                0.75f,
                mainPanel);
            brightnessSlider.OnScroll += BrightnessChanged;

            // Size options
            sizeLabel = new TextLabel();
            sizeLabel.Text = "SIZE";
            sizeLabel.TextColor = inkColor;
            sizeLabel.ShadowPosition = Vector2.zero;
            sizeLabel.Position = new Vector2(rightX, 146);
            mainPanel.Components.Add(sizeLabel);

            for (int i = 0; i < sizeButtons.Length; i++)
            {
                Button button = CoopUi.AddButton(new Rect(rightX + 26 + i * 44, 143, 42, 14), mainPanel);
                button.Label.Text = sizeLabels[i];
                button.Label.TextScale = 0.75f;
                byte size = sizeOrder[i];
                button.OnMouseClick += (sender, pos) => SelectSize(size);
                sizeButtons[i] = button;
            }

            Button applyButton = CoopUi.AddButton(new Rect(rightX + 4, windowHeight - 28, 64, 18), mainPanel);
            applyButton.Label.Text = "APPLY";
            applyButton.BackgroundColor = new Color(0.2f, 0.4f, 0.2f, 1f);
            applyButton.OnMouseClick += ApplyButton_OnMouseClick;

            Button closeButton = CoopUi.AddButton(new Rect(rightX + rightWidth - 68, windowHeight - 28, 64, 18), mainPanel);
            closeButton.Label.Text = "CLOSE";
            closeButton.BackgroundColor = new Color(0.35f, 0.15f, 0.15f, 1f);
            closeButton.OnMouseClick += (sender, pos) => CloseWindow();

            SelectSize(CoopSkins.GetLocalSize());

            Color32[] currentTints = CoopSkinTint.GetLocal();
            for (int i = 0; i < CoopSkinTint.FieldCount; i++)
                selectedTints[i] = currentTints[i];
            SelectField(0);

            // Start on the current skin, scrolled into view
            int currentKey = CoopSkins.GetLocalSkinKey();
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].Skin != null && rows[i].Skin.Key == currentKey)
                {
                    Select(rows[i].Skin);
                    scrollBar.ScrollIndex = Mathf.Max(0, i - visibleRows / 2);
                    break;
                }
            }

            RefreshRows();

            familiar = CoopFamiliar.Active ? CoopFamiliar.Current : null;
            if (familiar != null)
                SetUpForFamiliar();
        }

        // No look list and no size: the creature's own sprite, in its chosen colours (see CoopSkinTint.SaveFamiliar)
        void SetUpForFamiliar()
        {
            listPanel.Enabled = false;
            string[] words = { "A FAMILIAR KEEPS", "ITS OWN BODY.", "", "CHOOSE ITS", "COLOURS." };
            for (int i = 0; i < words.Length; i++)
            {
                TextLabel line = new TextLabel();
                line.Text = words[i];
                line.TextScale = 0.8f;
                line.Position = new Vector2(listAt.x + 6, listAt.y + 24 + i * 10);
                mainPanel.Components.Add(line);
            }

            sizeLabel.Enabled = false;
            foreach (Button button in sizeButtons)
                button.Enabled = false;

            Button usual = CoopUi.AddButton(new Rect(rightX + 26, 143, 108, 14), mainPanel);
            usual.Label.Text = "USUAL COLOURS";
            usual.Label.TextScale = 0.75f;
            usual.OnMouseClick += (sender, pos) => ShowTints(familiar.Tints);

            SkinEntry skin = CoopSkins.Get(familiar.SkinKey);
            if (skin != null)
                Select(skin);
            previewNameLabel.Text = familiar.Name;
            ShowTints(CoopSkinTint.LoadFamiliar(familiar.Kind, familiar.Tints));
        }

        void ShowTints(Color32[] tints)
        {
            for (int i = 0; i < CoopSkinTint.FieldCount; i++)
                selectedTints[i] = tints[i];
            SelectField(selectedField);
            RefreshPreview();
        }

        // Skins come ordered by category (see CoopSkins.Build); insert a heading at each change
        private void BuildRows()
        {
            rows.Clear();
            string category = null;
            foreach (SkinEntry skin in CoopSkins.All)
            {
                if (skin.Category != category)
                {
                    category = skin.Category;
                    rows.Add(new Row { Header = (category ?? "").ToUpper() });
                }
                rows.Add(new Row { Skin = skin });
            }
        }

        private void ScrollBy(int amount)
        {
            scrollBar.ScrollIndex += amount;
            RefreshRows();
        }

        private void RowClicked(int rowIndex)
        {
            int index = scrollBar.ScrollIndex + rowIndex;
            if (index < 0 || index >= rows.Count || rows[index].Skin == null)
                return;

            Select(rows[index].Skin);
            RefreshRows();
        }

        private void Select(SkinEntry skin)
        {
            selectedSkin = skin;
            previewNameLabel.Text = skin.Name;
            RefreshPreview();
        }

        private void SelectField(int field)
        {
            selectedField = field;
            RefreshFieldButtons();

            // Slider shows this field's brightness
            if (brightnessSlider != null)
            {
                settingSlider = true;
                brightnessSlider.Value = CoopSkinTint.GetBrightness(selectedTints[field]);
                settingSlider = false;
            }
        }

        private void PickColour(Color32 colour)
        {
            selectedTints[selectedField] = colour.a == 0
                ? CoopSkinTint.None
                : CoopSkinTint.WithBrightness(colour, brightnessSlider.Value);
            RefreshFieldButtons();
            RefreshPreview();
        }

        private void BrightnessChanged()
        {
            // No brightness until the field has a colour
            if (settingSlider || selectedTints[selectedField].a == 0)
                return;

            selectedTints[selectedField] = CoopSkinTint.WithBrightness(selectedTints[selectedField], brightnessSlider.Value);
            RefreshPreview();
        }

        // Field buttons show their chosen colour; the edited one is marked
        private void RefreshFieldButtons()
        {
            for (int i = 0; i < fieldButtons.Length; i++)
            {
                if (fieldButtons[i] == null)
                    continue;

                Color32 tint = selectedTints[i];
                fieldButtons[i].Label.Text = CoopSkinTint.FieldNames[i];
                fieldButtons[i].Label.TextColor = (i == selectedField) ? Color.white : new Color(0.55f, 0.55f, 0.55f, 1f);
                fieldButtons[i].Label.ShadowColor = Color.black;
                fieldButtons[i].BackgroundColor = tint.a == 0 ? sizeButtonColor : (Color)new Color32(tint.r, tint.g, tint.b, 255);
            }
        }

        // Preview plays the walk cycle with the chosen tints
        private void RefreshPreview()
        {
            DestroyTintedFrames();

            previewFrames = selectedSkin != null ? CoopSkins.GetPreviewFrames(selectedSkin) : null;
            shownFrame = -1;

            if (previewFrames == null || previewFrames.Length == 0)
            {
                previewFrames = null;
                previewPanel.BackgroundTexture = null;
                return;
            }

            if (CoopSkinTint.Any(selectedTints))
            {
                try
                {
                    Texture2D[] tinted = new Texture2D[previewFrames.Length];
                    for (int i = 0; i < previewFrames.Length; i++)
                    {
                        Texture2D plain = previewFrames[i];
                        Color32[] pixels = CoopSkinTint.TintPixels(plain.GetPixels32(), selectedTints);
                        tinted[i] = new Texture2D(plain.width, plain.height, TextureFormat.ARGB32, false);
                        tinted[i].filterMode = FilterMode.Point;
                        tinted[i].SetPixels32(pixels);
                        tinted[i].Apply(false);
                    }
                    tintedFrames = tinted;
                }
                catch (System.Exception e)
                {
                    Debug.LogWarning("[SkinSelectWindow] Could not tint the preview: " + e.Message);
                }
            }

            ShowPreviewFrame();
        }

        // Step the walk cycle at in-game enemy walk speed.
        // Unscaled time: game clock is stopped while a menu is open.
        private void ShowPreviewFrame()
        {
            if (previewFrames == null)
                return;

            int frame = (int)(Time.unscaledTime * EnemyBasics.MoveAnimSpeed) % previewFrames.Length;
            if (frame == shownFrame)
                return;
            shownFrame = frame;

            Texture2D[] frames = (tintedFrames != null && tintedFrames.Length == previewFrames.Length) ? tintedFrames : previewFrames;
            previewPanel.BackgroundTexture = frames[frame];
        }

        // Untinted frames belong to CoopSkins' cache; only destroy our tinted copies
        private void DestroyTintedFrames()
        {
            if (tintedFrames != null)
            {
                foreach (Texture2D texture in tintedFrames)
                {
                    if (texture != null)
                        Object.Destroy(texture);
                }
            }
            tintedFrames = null;
        }

        public override void Update()
        {
            base.Update();
            ShowPreviewFrame();
        }

        public override void OnPop()
        {
            base.OnPop();
            DestroyTintedFrames();
        }

        private void SelectSize(byte size)
        {
            selectedSize = size;
            for (int i = 0; i < sizeButtons.Length; i++)
                sizeButtons[i].BackgroundColor = (sizeOrder[i] == size) ? selectedColor : sizeButtonColor;
        }

        private void RefreshRows()
        {
            int first = scrollBar.ScrollIndex;
            for (int i = 0; i < visibleRows; i++)
            {
                Button button = rowButtons[i];
                int index = first + i;
                if (index < 0 || index >= rows.Count)
                {
                    button.Label.Text = "";
                    button.BackgroundColor = Color.clear;
                    continue;
                }

                Row row = rows[index];
                if (row.Skin == null)
                {
                    button.Label.Text = row.Header;
                    button.Label.TextColor = headerTextColor;
                    button.BackgroundColor = Color.clear;
                }
                else
                {
                    button.Label.Text = "  " + row.Skin.Name;
                    button.Label.TextColor = DaggerfallUI.DaggerfallDefaultTextColor;
                    button.BackgroundColor = (selectedSkin == row.Skin) ? rowSelectedColor : Color.clear;
                }
            }
        }

        private void ApplyButton_OnMouseClick(BaseScreenComponent sender, Vector2 position)
        {
            if (familiar != null)
            {
                bool usual = true;
                for (int i = 0; i < CoopSkinTint.FieldCount; i++)
                    usual &= CoopSkinTint.Same(familiar.Tints[i], selectedTints[i]);
                CoopSkinTint.SaveFamiliar(familiar.Kind, usual ? null : selectedTints);
                DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
                CloseWindow();
                return;
            }

            if (selectedSkin != null)
                CoopSkins.ApplyLocalSkin(selectedSkin.Key);
            if (selectedSize != CoopSkins.GetLocalSize())
                CoopSkins.ApplyLocalSize(selectedSize);

            Color32[] currentTints = CoopSkinTint.GetLocal();
            bool tintsChanged = false;
            for (int i = 0; i < CoopSkinTint.FieldCount; i++)
                tintsChanged |= !CoopSkinTint.Same(currentTints[i], selectedTints[i]);
            if (tintsChanged)
                CoopSkinTint.ApplyLocal(selectedTints);

            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            CloseWindow();
        }
    }
}
