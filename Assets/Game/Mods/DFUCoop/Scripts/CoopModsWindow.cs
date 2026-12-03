using System.Collections.Generic;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;
using DaggerfallWorkshop.Game.Utility.ModSupport;

namespace CoopMod
{
    // Supported mods: installed, enabled, and where to get the rest.
    // Click an installed mod to toggle it; click a missing one twice to open its page.
    // Nothing applies until SAVE & RESTART (mods only load at startup).
    public class CoopModsWindow : DaggerfallPopupWindow
    {
        const int width = 304;
        const int height = 188;
        const int rowsPerPage = 12;
        const float rowHeight = 11f;
        const float listTop = 18f;

        static readonly Color gold = new Color(1f, 0.8f, 0.3f, 1f);     // strongly recommended

        class Row
        {
            public string Name;
            public CoopMods.Entry Entry;    // null = no registry entry
            public Mod Mod;                 // null = not installed
        }

        readonly List<Row> rows = new List<Row>();
        readonly Dictionary<Mod, bool> wanted = new Dictionary<Mod, bool>();

        Panel mainPanel = new Panel();
        readonly List<Button> rowButtons = new List<Button>();
        readonly List<TextLabel> rowNames = new List<TextLabel>();
        readonly List<TextLabel> rowStates = new List<TextLabel>();
        TextLabel pageLabel = new TextLabel();
        TextLabel infoLabel = new TextLabel();
        Button saveButton;
        int page;
        Row lastClicked;

        public CoopModsWindow(IUserInterfaceManager uiManager, IUserInterfaceWindow previous = null)
            : base(uiManager, previous)
        {
        }

        protected override void Setup()
        {
            BuildRows();

            mainPanel.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.VerticalAlignment = VerticalAlignment.Middle;
            mainPanel.Size = new Vector2(width, height);
            mainPanel.BackgroundColor = new Color(0.08f, 0.08f, 0.08f, 0.97f);
            NativePanel.Components.Add(mainPanel);

            TextLabel title = new TextLabel();
            title.Text = "CO-OP MODS";
            title.Position = new Vector2(0, 5);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            mainPanel.Components.Add(title);

            for (int i = 0; i < rowsPerPage; i++)
            {
                int index = i;
                Button button = CoopUi.AddPlainButton(new Rect(8, listTop + i * rowHeight, width - 16, rowHeight - 1), mainPanel);
                button.OnMouseClick += (s, p) => ClickRow(index);
                rowButtons.Add(button);

                TextLabel name = new TextLabel();
                name.Position = new Vector2(3, 2);
                name.TextScale = 0.75f;
                button.Components.Add(name);
                rowNames.Add(name);

                TextLabel state = new TextLabel();
                state.Position = new Vector2(width - 16 - 78, 2);
                state.TextScale = 0.75f;
                button.Components.Add(state);
                rowStates.Add(state);
            }

            infoLabel.Position = new Vector2(8, listTop + rowsPerPage * rowHeight + 2);
            infoLabel.TextScale = 0.7f;
            infoLabel.MaxWidth = width - 16;
            infoLabel.WrapText = true;
            infoLabel.WrapWords = true;
            infoLabel.TextColor = new Color(0.85f, 0.85f, 0.7f, 1f);
            if (!CoopMods.Available)
            {
                // Nothing loaded at all (not the same as nothing installed)
                infoLabel.Text = "The game's mod loader is not running, so no mods are loaded and none can be shown as installed."
#if UNITY_EDITOR
                    + " In the Unity Editor, press Play from the DaggerfallUnityStartup scene."
#endif
                    ;
            }
            else
            {
                infoLabel.Text = "Click a mod to switch it on or off. Click a missing one twice to open its page. Gold = strongly recommended.";
            }
            mainPanel.Components.Add(infoLabel);

            float buttonsY = height - 20;
            Button previous = CoopUi.AddButton(new Rect(8, buttonsY, 30, 14), mainPanel);
            previous.Label.Text = "<";
            previous.BackgroundColor = new Color(0.2f, 0.2f, 0.2f, 1f);
            previous.OnMouseClick += (s, p) => Turn(-1);

            Button next = CoopUi.AddButton(new Rect(40, buttonsY, 30, 14), mainPanel);
            next.Label.Text = ">";
            next.BackgroundColor = new Color(0.2f, 0.2f, 0.2f, 1f);
            next.OnMouseClick += (s, p) => Turn(1);

            pageLabel.Position = new Vector2(76, buttonsY + 4);
            pageLabel.TextScale = 0.75f;
            mainPanel.Components.Add(pageLabel);

            saveButton = CoopUi.AddButton(new Rect(width - 8 - 62 - 4 - 100, buttonsY, 100, 14), mainPanel);
            saveButton.Label.Text = "SAVE & RESTART";
            saveButton.Label.TextScale = 0.8f;
            saveButton.OnMouseClick += (s, p) => Save();

            Button close = CoopUi.AddButton(new Rect(width - 8 - 62, buttonsY, 62, 14), mainPanel);
            close.Label.Text = "CLOSE";
            close.Label.TextScale = 0.8f;
            close.BackgroundColor = new Color(0.3f, 0.15f, 0.15f, 1f);
            close.OnMouseClick += (s, p) => CloseWindow();

            Redraw();
        }

        // Missing strongly recommended first (in their order), then installed (known, then unknown), then other missing
        void BuildRows()
        {
            rows.Clear();
            List<Row> recommended = new List<Row>();
            List<Row> installed = new List<Row>();
            List<Row> missing = new List<Row>();

            foreach (CoopMods.Entry entry in CoopMods.Entries)
            {
                Row row = new Row { Name = entry.Name, Entry = entry, Mod = entry.Mod };
                if (entry.Mod != null)
                    installed.Add(row);
                else if (entry.Recommend > 0)
                    recommended.Add(row);
                else
                    missing.Add(row);
            }
            foreach (Mod mod in CoopMods.Unlisted)
                installed.Add(new Row { Name = mod.Title ?? mod.FileName, Mod = mod });

            installed.Sort((a, b) => string.Compare(a.Name, b.Name, System.StringComparison.OrdinalIgnoreCase));
            missing.Sort((a, b) => string.Compare(a.Name, b.Name, System.StringComparison.OrdinalIgnoreCase));
            recommended.Sort((a, b) => a.Entry.Recommend.CompareTo(b.Entry.Recommend));
            rows.AddRange(recommended);
            rows.AddRange(installed);
            rows.AddRange(missing);
        }

        bool IsOn(Mod mod)
        {
            bool on;
            return wanted.TryGetValue(mod, out on) ? on : mod.Enabled;
        }

        bool HasChanges()
        {
            foreach (KeyValuePair<Mod, bool> change in wanted)
            {
                if (change.Key.Enabled != change.Value)
                    return true;
            }
            return false;
        }

        // Problems the game would report for this mod if the on-screen choices were saved
        List<string> ProblemsAsChosen(Mod mod)
        {
            Dictionary<Mod, bool> actual = new Dictionary<Mod, bool>();
            foreach (KeyValuePair<Mod, bool> change in wanted)
            {
                actual[change.Key] = change.Key.Enabled;
                change.Key.Enabled = change.Value;
            }

            List<string> problems = CoopMods.Problems(mod);

            foreach (KeyValuePair<Mod, bool> was in actual)
                was.Key.Enabled = was.Value;
            return problems;
        }

        void Turn(int by)
        {
            int pages = Mathf.Max(1, (rows.Count + rowsPerPage - 1) / rowsPerPage);
            page = Mathf.Clamp(page + by, 0, pages - 1);
            Redraw();
        }

        void Redraw()
        {
            int pages = Mathf.Max(1, (rows.Count + rowsPerPage - 1) / rowsPerPage);
            pageLabel.Text = (page + 1) + " / " + pages;

            for (int i = 0; i < rowsPerPage; i++)
            {
                int index = page * rowsPerPage + i;
                if (index >= rows.Count)
                {
                    rowButtons[i].BackgroundColor = Color.clear;
                    rowNames[i].Text = "";
                    rowStates[i].Text = "";
                    continue;
                }

                Row row = rows[index];
                rowNames[i].Text = row.Name;
                bool recommended = row.Entry != null && row.Entry.Recommend > 0;

                if (row.Mod == null)
                {
                    Color grey = new Color(0.55f, 0.55f, 0.55f, 1f);
                    rowButtons[i].BackgroundColor = recommended ? new Color(0.2f, 0.16f, 0.07f, 1f) : new Color(0.12f, 0.12f, 0.12f, 1f);
                    rowNames[i].TextColor = recommended ? gold : grey;
                    rowStates[i].TextColor = recommended ? gold : grey;
                    rowStates[i].Text = !CoopMods.Available ? "NOT LOADED"
                        : row.Entry != null && row.Entry.Loose ? "BY HAND"
                        : recommended ? "RECOMMENDED" : "NOT INSTALLED";
                    continue;
                }

                bool on = IsOn(row.Mod);
                bool trouble = on && ProblemsAsChosen(row.Mod).Count > 0;
                rowButtons[i].BackgroundColor = on ? new Color(0.14f, 0.26f, 0.14f, 1f) : new Color(0.2f, 0.2f, 0.2f, 1f);
                rowNames[i].TextColor = recommended ? gold : Color.white;
                rowStates[i].TextColor = trouble ? new Color(1f, 0.55f, 0.3f, 1f) : Color.white;
                rowStates[i].Text = !on ? "OFF" : (trouble ? "ON - PROBLEM" : "ON");
            }

            bool changes = HasChanges();
            saveButton.BackgroundColor = changes ? new Color(0.2f, 0.4f, 0.2f, 1f) : new Color(0.15f, 0.15f, 0.15f, 1f);
        }

        void ClickRow(int rowOnPage)
        {
            int index = page * rowsPerPage + rowOnPage;
            if (index >= rows.Count)
                return;

            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            Row row = rows[index];

            if (row.Mod == null)
            {
                // Not installed: first click describes it, second opens its download page
                if (lastClicked == row && row.Entry != null && !string.IsNullOrEmpty(row.Entry.Url))
                {
                    Application.OpenURL(row.Entry.Url);
                    infoLabel.Text = "Opened the page for " + row.Name + " in your browser. Put its mod file in StreamingAssets/Mods, then restart.";
                }
                else
                {
                    infoLabel.Text = row.Name + " - " + Describe(row) + " Click again to open its page.";
                }
                lastClicked = row;
                return;
            }

            lastClicked = row;
            wanted[row.Mod] = !IsOn(row.Mod);

            string text = row.Name + " " + (row.Mod.ModInfo.ModVersion ?? "") + " - " + Describe(row);
            List<string> problems = ProblemsAsChosen(row.Mod);
            if (IsOn(row.Mod) && problems.Count > 0)
                text += " PROBLEM: " + problems[0];
            infoLabel.Text = text;

            Redraw();
        }

        static string Describe(Row row)
        {
            if (row.Entry == null)
                return CoopInfo.ShortName + " has no notes on this mod. Treated as one every player needs.";

            string text;
            switch (row.Entry.Fit)
            {
                case CoopMods.Fit.Personal:
                    text = "Your own choice; other players don't need it.";
                    break;
                case CoopMods.Fit.Partial:
                    text = "Every player needs it. Not everything it does is shared yet.";
                    break;
                default:
                    text = "Every player in a session needs it.";
                    break;
            }

            if (row.Entry.Recommend > 0)
                text = "Strongly recommended. " + text;
            if (!string.IsNullOrEmpty(row.Entry.Note))
                text += " " + row.Entry.Note;
            return text;
        }

        void Save()
        {
            if (!HasChanges())
            {
                infoLabel.Text = "Nothing has been changed.";
                return;
            }

            DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
            foreach (KeyValuePair<Mod, bool> change in wanted)
                change.Key.Enabled = change.Value;
            CoopMods.SaveAndRestart();
        }
    }
}
