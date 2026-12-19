using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;
using DaggerfallWorkshop.Game.Utility.ModSupport;

namespace CoopMod
{
    // Third-party mods used alongside DFUCoop.
    //
    // DFUCoop ships none of them. Players get each from its author and drop it into StreamingAssets/Mods,
    // same as single-player Daggerfall Unity. This class adds:
    //  - registry of known mods: where to get each, how it behaves in co-op
    //  - title screen window (auto-shown on first start): installed status, on/off, working load order
    //  - comparison with the host's mods on join, with an offer to match
    //
    // Mods load once at startup and can't be cleanly turned off while running, so every change here is
    // saved and applied through a restart.
    public static class CoopMods
    {
        // Co-op fit
        public enum Fit : byte
        {
            Personal,   // affects only this player's view or play: per-player choice
            Shared,     // changes world, items or rules: every player needs it
            Partial,    // like Shared, but also keeps per-player state co-op doesn't share yet
        }

        public class Entry
        {
            public string Name;
            public Fit Fit;
            public string Url;
            public string Note;
            public string[] Keys;       // normalised file names / titles it's recognised by
            public string[] After;      // entries it must load after, beyond its own declared dependencies
            public bool Loose;          // loose files copied by hand, never shows as installed
            public int Recommend;       // 0 = no; else place among the strongly recommended (1 = first)
            public Mod Mod;             // installed copy, if any (set by Refresh)
        }

        const string nexus = "https://www.nexusmods.com/daggerfallunity/mods/";
        const string github = "https://github.com/";
        const string seenPref = "CoopModsScreenSeen";

        static readonly List<Entry> entries = new List<Entry>();
        static bool hooked;

        static Entry Add(string name, Fit fit, string url, string note = null, string[] aliases = null, string[] after = null)
        {
            Entry entry = new Entry { Name = name, Fit = fit, Url = url, Note = note, After = after };
            List<string> keys = new List<string> { Normalise(name) };
            if (aliases != null)
            {
                foreach (string alias in aliases)
                    keys.Add(Normalise(alias));
            }
            entry.Keys = keys.ToArray();
            entries.Add(entry);
            return entry;
        }

        static void Build()
        {
            if (entries.Count > 0)
                return;

            const string looseFiles = "Also has loose files to copy by hand - follow its author's instructions.";

            // World and its contents
            Add("World of Daggerfall", Fit.Shared, github + "drcarademono/world-of-daggerfall", "Needs Location Loader and Daggerfall Expanded Textures.");
            Add("World of Daggerfall - Biomes", Fit.Shared, github + "drcarademono/wod-biomes", null, new[] { "wod biomes", "wod-biomes" });
            Add("World of Daggerfall - Terrain", Fit.Shared, github + "drcarademono/wod-terrain", null, new[] { "wod terrain", "wod-terrain" });
            Add("Location Loader", Fit.Shared, github + "KABoissonneault/DFU-LocationLoader");
            Add("Wilderness Overhaul", Fit.Shared, nexus + "390");
            Add("Basic Roads", Fit.Shared, github + "ajrb/dfunity-mods", null, new[] { "basicroads" });
            Add("Beautiful Cities of Daggerfall", Fit.Shared, nexus + "720", null, new[] { "beautiful cities" });
            Add("Beautiful Villages of Daggerfall", Fit.Shared, nexus + "566", null, new[] { "beautiful villages" });
            Add("Beautiful Cities - Archaeologists Guild Patch", Fit.Shared, nexus + "720", null, null, new[] { "Beautiful Cities of Daggerfall", "Archaeologists" });
            Add("Beautiful Villages - Archaeologists Guild Patch", Fit.Shared, nexus + "566", null, null, new[] { "Beautiful Villages of Daggerfall", "Archaeologists" });
            Add("Lively Cities", Fit.Shared, nexus + "239", "Needs NPC Flat Replacer, Daggerfall Expanded Textures and RMB Resource Pack.");
            Add("Finding My Religion", Fit.Shared, nexus + "344");
            Add("Fixed Desert Architecture", Fit.Shared, nexus + "333", null, new[] { "desert architecture" });
            Add("Fixed Dungeon Exteriors", Fit.Shared, nexus + "225");
            Add("Windmills of Daggerfall", Fit.Shared, nexus + "33");
            Add("Low Poly Trees", Fit.Shared, nexus + "380", null, new[] { "lowpolytrees" });
            Add("Daggerfall Expanded Textures", Fit.Shared, nexus + "307", "Many of the world mods need this.", new[] { "det" });
            Add("RMB Resource Pack", Fit.Shared, nexus + "528");
            Add("NPC Flat Replacer", Fit.Shared, nexus + "549", null, new[] { "flat replacer" });
            Add("Harvestable Crops", Fit.Shared, nexus + "41", null, new[] { "harvestablecrops" });
            Add("DET Harvestable Crops", Fit.Shared, nexus + "882", null, null, new[] { "Harvestable Crops", "Daggerfall Expanded Textures" });
            Add("DIEP - Rosy's Resources", Fit.Shared, nexus + "1053", "Use version 1.0 (under old files) with Beautiful Cities and Villages.", new[] { "rosys resources", "daggerfall interior enrichment project" });
            Add("New Paintings", Fit.Shared, nexus + "417");

            // Rules, items, quests
            Add("Roleplay and Realism", Fit.Shared, nexus + "16", null, new[] { "roleplayrealism", "roleplay realism", "roleplay & realism" });
            Add("Roleplay and Realism - Items", Fit.Shared, nexus + "61", null, new[] { "roleplayrealismitems", "roleplay realism items", "roleplay & realism - items", "roleplayrealism-items" });
            Add("Physical Combat And Armor Overhaul", Fit.Shared, nexus + "76", "Rewrites combat sums. Enemy sync has not been tried against it yet.", new[] { "physicalcombatandarmoroverhaul" });
            Add("Meaner Monsters", Fit.Shared, nexus + "69");
            Add("Archaeologists", Fit.Shared, github + "ajrb/dfunity-mods");
            Add("Diverse Weapons", Fit.Shared, nexus + "242", "Its weapons only exist for players who have it.");
            Add("Field Alchemical Kit", Fit.Shared, nexus + "156");
            Add("Spell Scrolls", Fit.Shared, nexus + "770");
            Add("Unleveled Loot", Fit.Shared, nexus + "135", "Needs Roleplay and Realism and its Items mod.");
            Add("Guaranteed Ingredient Lootdrops", Fit.Shared, nexus + "680");
            Add("Advanced Wilderness Encounters", Fit.Shared, nexus + "671");
            Add("Quest Actions Extension", Fit.Shared, nexus + "677", null, new[] { "questactionsextension" });
            Add("Daggerfall Unity Quest Pack 1", Fit.Shared, nexus + "2", "Needs Quest Actions Extension.", new[] { "quest pack 1", "questpack1" }, new[] { "Quest Actions Extension" });

            // Works; some part stays per player
            Add("Locked Loot Containers", Fit.Shared, github + "magicono43/DFU-Mod_Locked-Loot-Containers", "Chests are the same for everyone in a dungeon, as the first player in finds them; opening or breaking one opens it for all. Made for v1.05 of the mod.", new[] { "lockedlootcontainers" });
            Add("Kleptomania - A Thief And Stealing Mod", Fit.Shared, nexus + "492", "What one player steals is gone from the place for everyone. Made for v1.00 of the mod.", new[] { "kleptomania" });
            Add("Decorator", Fit.Shared, github + "KDS-KDS/Decorator", "What is placed in a house is there for everyone, and anyone in the party may rearrange it. Made for v0.2.2 of the mod.");
            Add("Language Skills Overhaul", Fit.Shared, nexus + "257", "A creature one player talks down is calmed for everyone.");
            Add("Handheld Torches", Fit.Shared, nexus + "780", "Carried lights show on other players; dropped and thrown torches are shared.");
            Add("First-Person-Lighting", Fit.Personal, nexus + "719", "Its alchemical flares are seen by everyone as a moving light.", new[] { "first person lighting" });

            // Per-player choice
            Add("Ambient Text", Fit.Personal, nexus + "303", null, new[] { "ambienttext" });
            Add("Bloodfall", Fit.Personal, nexus + "325");
            Add("Convenient Quest Log", Fit.Personal, nexus + "189");
            Add("Darker Dungeons", Fit.Shared, nexus + "286", "Dungeon lights doused, lit or taken are the same for everyone; the first player in decides how a dungeon starts.", new[] { "darkerdungeons" });
            Add("Improved Interior Lighting", Fit.Personal, nexus + "144");
            Add("Dynamic Skies", Fit.Personal, nexus + "376");
            Add("Dynamic Skies - Pixel Edition", Fit.Personal, nexus + "376", null, new[] { "dynamic skies pixel edition" }, new[] { "Dynamic Skies" });
            Add("Famous Faces of the Iliac Bay", Fit.Personal, nexus + "229", "Needs NPC Flat Replacer, Daggerfall Expanded Textures and RMB Resource Pack.", new[] { "famous faces" });
            Add("Low Poly Skakmat", Fit.Personal, nexus + "501");
            Add("Immersive Footsteps", Fit.Personal, nexus + "706");
            Add("Map Hours", Fit.Personal, nexus + "796");
            Add("Readied Spellcasting Hands", Fit.Personal, nexus + "91");
            Add("Weapon Widget", Fit.Personal, nexus + "860");
            Add("Shield Widget", Fit.Personal, nexus + "733");
            Add("Vanilla Combat Event Handler", Fit.Personal, nexus + "881");
            Add("Combat Log", Fit.Personal, nexus + "881");
            Add("Real Grass", Fit.Personal, nexus + "20", null, new[] { "realgrass" });
            Add("Retro-Frame", Fit.Personal, nexus + "586", "The party status boxes and its name plate adjust to it. Shows only in retro mode at 4:3.", new[] { "retro frame" });
            Add("Scrollable Interaction Modes", Fit.Personal, nexus + "505");
            Add("Sneak and Crouch Combined", Fit.Personal, nexus + "140");
            Add("Transparent Windows", Fit.Personal, nexus + "302", null, null, new[] { "DIEP - Rosy's Resources" });
            Add("Useful Console Commands", Fit.Personal, nexus + "312");
            Add("Usable Starting Equipment", Fit.Personal, nexus + "232", null, new[] { "usablestartingequipment" });
            Add("Harmony", Fit.Personal, nexus + "1192", "A code library that some other mods need.", new[] { "daggerfall.harmony", "daggerfall harmony" });
            Add("Climbing Overhaul", Fit.Personal, nexus + "1356");
            Add("True Billboard Pitch", Fit.Personal, nexus + "1203", null, new[] { "truebillboardpitch" });
            Add("SphincterVision Colors for Men", Fit.Personal, nexus + "1054");
            Add("SphincterVision Colors for Women", Fit.Personal, nexus + "1054");
            Add("Nine's Suthay-raht", Fit.Personal, nexus + "278", null, new[] { "nine's suthay-raht - morrowind" });
            Add("Vanilla Clothing Reworked", Fit.Personal, nexus + "1384", "Loose texture files, copied in by hand.").Loose = true;
            Add("Better Ambience", Fit.Personal, nexus + "139", "Its footsteps replace the game's, as Immersive Footsteps' do: turn one of the two off in its settings.");
            Add("Dynamic Music", Fit.Personal, nexus + "425", looseFiles);
            Add("Dual Wield", Fit.Personal, nexus + "1521", "Other players see only the main-hand weapon.");
            Add("Dramatic Deaths", Fit.Personal, nexus + "984", "Each enemy's death plays out in the game that runs it; the others see it fall once that game is done.");
            Add("Aquatic Sprites", Fit.Personal, nexus + "276");
            Add("Parallax Dungeon Doors", Fit.Personal, nexus + "988", looseFiles);
            Add("Regional NPCs", Fit.Personal, nexus + "668", "Needs NPC Flat Replacer. Loose flat replacement files come in sets by texture mod: copy those for the mods you have (Vanilla, DET, RMB).", new[] { "regional npcs - resources" });

            // New wearables and creature behaviour: same for everyone, since items change hands and each enemy
            // runs in one player's game
            Add("Cloth Hats and Gloves", Fit.Shared, nexus + "1264");
            Add("Masquerade Framework", Fit.Shared, nexus + "1491", "Needed by Masquerade Masks.");
            Add("Masquerade Masks", Fit.Shared, nexus + "1491", "New items. Needs Masquerade Framework.");
            Add("Tamriel Atelier", Fit.Shared, nexus + "1291");
            Add("Tamriel Atelier - Sprites (Female)", Fit.Shared, nexus + "1291", null, null, new[] { "Tamriel Atelier" });
            Add("Tamriel Atelier - Sprites (Male)", Fit.Shared, nexus + "1291", null, null, new[] { "Tamriel Atelier" });
            Add("Monster University", Fit.Shared, nexus + "728", null, new[] { "monster-university" });
            Add("Daggerfall Enemy Expansion", Fit.Shared, nexus + "372", "New enemies, the Boar familiar and more skins. Every player needs it, or they cannot be shown the ones another player meets.");
            Add("DEX Enemy Toggler", Fit.Shared, nexus + "372", "Switches chosen Enemy Expansion enemies off. Use the host's choices: a dungeon's enemies are rolled by whoever enters it first.", new[] { "dex enemy toggle" }, new[] { "Daggerfall Enemy Expansion" });
            Add("RUDEX", Fit.Shared, nexus + "1210", "Rebalanced enemies and themed dungeon spawns for Enemy Expansion. Loads after it.", null, new[] { "Daggerfall Enemy Expansion" });
            Add("Dungeons of Daggerfall", Fit.Shared, nexus + "1272", "Changes how dungeons are laid out. Every player needs it, or they are not in the same dungeon.");
            Add("Wandering NPCs", Fit.Shared, nexus + "1362", "Travellers are seen by everyone nearby; trading and encounters stay with the player whose game made the traveller. Camp fires are not shared. Needs town sync on.");

            // Characters. Nothing to share: class and race travel with the character.
            Add("Classes Redone", Fit.Personal, nexus + "446", looseFiles);
            Add("Classes Expanded", Fit.Personal, nexus + "462", looseFiles);
            Add("Background Question And History Fixes", Fit.Personal, nexus + "436", looseFiles);
            Add("Races Framework Redone", Fit.Personal, nexus + "326", "Players without a race mod see a plain portrait for that race.");
            Add("Orc Race Redone", Fit.Personal, nexus + "326", null, null, new[] { "Races Framework Redone" });
            Add("Imperial Race", Fit.Personal, nexus + "841", null, null, new[] { "Races Framework Redone" });
            Add("Vanilla Friendly Spell Icons", Fit.Personal, nexus + "499", "Two loose files, copied in by hand.").Loose = true;

            // Mods with the most co-op code written for them, most important first (readme section 4)
            Recommend("Retro-Frame", "Daggerfall Enemy Expansion", "Locked Loot Containers", "Darker Dungeons", "Handheld Torches", "First-Person-Lighting");
        }

        static void Recommend(params string[] names)
        {
            for (int i = 0; i < names.Length; i++)
            {
                string name = names[i];
                Entry entry = entries.Find(e => e.Name == name);
                if (entry != null)
                    entry.Recommend = i + 1;
                else
                    Debug.LogWarning("[CoopMods] No registry entry to recommend: " + name);
            }
        }

        public static string Normalise(string text)
        {
            if (string.IsNullOrEmpty(text))
                return "";

            StringBuilder sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (char.IsLetterOrDigit(c))
                    sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------
        // What is installed
        // ------------------------------------------------------------------

        public static bool Available
        {
            get { return ModManager.Instance != null; }
        }

        // Known mods, each with its installed copy if any
        public static List<Entry> Entries
        {
            get
            {
                Refresh();
                return entries;
            }
        }

        // Installed mods with no registry entry
        public static readonly List<Mod> Unlisted = new List<Mod>();

        public static void Refresh()
        {
            Build();
            Unlisted.Clear();
            foreach (Entry entry in entries)
                entry.Mod = null;

            if (!Available)
                return;

            foreach (Mod mod in ModManager.Instance.Mods)
            {
                if (mod == null || mod.ModInfo == null)
                    continue;

                Entry entry = Find(mod);
                if (entry != null && entry.Mod == null)
                    entry.Mod = mod;
                else if (entry == null)
                    Unlisted.Add(mod);
            }
        }

        public static Entry Find(Mod mod)
        {
            Build();
            string file = Normalise(mod.FileName);
            string title = Normalise(mod.Title);
            foreach (Entry entry in entries)
            {
                foreach (string key in entry.Keys)
                {
                    if (key == file || key == title)
                        return entry;
                }
            }
            return null;
        }

        static Entry FindByName(string name)
        {
            string key = Normalise(name);
            foreach (Entry entry in entries)
            {
                if (Array.IndexOf(entry.Keys, key) >= 0)
                    return entry;
            }
            return null;
        }

        public static Fit FitOf(Mod mod)
        {
            Entry entry = Find(mod);
            return entry != null ? entry.Fit : Fit.Shared;      // unreviewed mods assumed to matter
        }

        // Problems the game reports for an enabled mod: missing/disabled requirement, version too old.
        // Load order complaints skipped - those are fixed automatically (see FixOrderIfNeeded).
        public static List<string> Problems(Mod mod)
        {
            List<string> problems = new List<string>();
            if (!Available || mod == null || !mod.Enabled)
                return problems;

            try
            {
                bool orderIssues = false;
                ModManager.Instance.CheckModDependencies(mod, problems, ref orderIssues);

                if (orderIssues)
                {
                    // Game's order complaint: one fixed sentence around the other mod's title
                    string wording = ModManager.GetText("dependencyWithIncorrectPosition");
                    foreach (Mod other in ModManager.Instance.Mods)
                    {
                        if (other != null && other.ModInfo != null)
                            problems.Remove(string.Format(wording, other.Title));
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[CoopMods] Could not check what " + mod.Title + " needs: " + e.Message);
            }
            return problems;
        }

        // Any enabled mod loading before something it must follow?
        public static bool OrderNeedsFixing()
        {
            if (!Available)
                return false;

            List<string> scratch = new List<string>();
            foreach (Mod mod in ModManager.Instance.Mods)
            {
                if (mod == null || mod.ModInfo == null || !mod.Enabled)
                    continue;

                bool orderIssues = false;
                try
                {
                    ModManager.Instance.CheckModDependencies(mod, scratch, ref orderIssues);
                }
                catch (Exception)
                {
                }
                if (orderIssues)
                    return true;
            }
            return false;
        }

        // Called by the mod loader at startup before any mod runs. New mods land wherever their file name sorts,
        // often ahead of their dependencies; sort and save automatically instead of by hand.
        public static void FixOrderIfNeeded()
        {
            try
            {
                if (!OrderNeedsFixing())
                    return;

                FixOrder();
                ModManager.WriteModSettings();
                Debug.Log("[CoopMods] Some mods were set to load before the mods they need; the load order has been put right.");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[CoopMods] Could not check the mod load order: " + e.Message);
            }
        }

        // ------------------------------------------------------------------
        // Saving a choice of mods
        // ------------------------------------------------------------------

        // Order every mod after its needs: declared dependencies first, then the extra "after" rules above
        // (requirements from mod pages that the files don't declare).
        public static void FixOrder()
        {
            if (!Available)
                return;

            ModManager.Instance.AutoSortMods();
            Refresh();

            List<Mod> order = new List<Mod>(ModManager.Instance.GetAllMods());
            for (int pass = 0; pass < order.Count + 2; pass++)
            {
                bool moved = false;
                foreach (Entry entry in entries)
                {
                    if (entry.Mod == null || entry.After == null)
                        continue;

                    foreach (string earlierName in entry.After)
                    {
                        Entry earlier = FindByName(earlierName);
                        if (earlier == null || earlier.Mod == null)
                            continue;

                        int late = order.IndexOf(entry.Mod);
                        int early = order.IndexOf(earlier.Mod);
                        if (late >= 0 && early > late)
                        {
                            order.RemoveAt(early);
                            order.Insert(late, earlier.Mod);
                            moved = true;
                        }
                    }
                }
                if (!moved)
                    break;
            }

            for (int i = 0; i < order.Count; i++)
                order[i].LoadPriority = i;
            ModManager.Instance.SortMods();
        }

        // Save enabled set and order, then restart to apply
        public static void SaveAndRestart()
        {
            FixOrder();
            if (!ModManager.WriteModSettings())
                Debug.LogWarning("[CoopMods] The mod choices could not be saved.");
            PlayerPrefs.SetInt(seenPref, 1);
            PlayerPrefs.Save();
            Restart();
        }

        public static void Restart()
        {
#if UNITY_EDITOR
            Debug.Log("[CoopMods] Mod choices saved. Stop and start Play mode for them to take effect.");
            UnityEditor.EditorApplication.isPlaying = false;
#else
            try
            {
                System.Diagnostics.Process.Start(System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[CoopMods] Could not start the game again by itself: " + e.Message);
            }
            Application.Quit();
#endif
        }

        // ------------------------------------------------------------------
        // Small adjustments to other mods, made from outside while they run
        // ------------------------------------------------------------------

        // Mod with this file name or title installed and enabled?
        public static bool IsRunning(string name)
        {
            if (!Available)
                return false;

            string key = Normalise(name);
            foreach (Mod mod in ModManager.Instance.Mods)
            {
                if (mod != null && mod.ModInfo != null && mod.Enabled
                    && (Normalise(mod.FileName) == key || Normalise(mod.Title) == key))
                    return true;
            }
            return false;
        }

        static float nextTweak;
        static Type retroFrameType;
        static bool retroFrameSearched;

        // Every frame from CoopFamiliar (exists from startup); works once a second
        public static void Tick()
        {
            if (Time.unscaledTime < nextTweak)
                return;
            nextTweak = Time.unscaledTime + 1f;

            try
            {
                TweakRetroFrameName();
            }
            catch (Exception e)
            {
                // Different mod layout: leave it untouched
                Debug.LogWarning("[CoopMods] Could not adjust Retro-Frame's name label: " + e.Message);
                nextTweak = float.MaxValue;
            }
        }

        // Retro-Frame, adjusted from outside (files untouched; reaches into the running mod):
        //  - Portrait name is grey and sized by full name length, cutting long names. Lighter colour, first
        //    name only.
        //  - Frame turns itself off on player death, expecting a load/new game. In co-op "death" is usually
        //    downed + revived, so turn it back on.
        static string retroFullName, retroFirstName = "";
        static BaseScreenComponent retroFramePanel;
        static TextLabel retroFrameName;
        static Panel retroFrameHead;
        static System.Reflection.FieldInfo retroFrameStarted;

        static void TweakRetroFrameName()
        {
            if (!GameManager.HasInstance || GameManager.Instance.PlayerEntity == null)
                return;

            if (retroFramePanel == null)
            {
                if (retroFrameType == null)
                {
                    if (retroFrameSearched && Time.unscaledTime > 120f)
                        return;
                    retroFrameSearched = true;

                    foreach (System.Reflection.Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        retroFrameType = assembly.GetType("RetroFrame.RetroFrameMod", false);
                        if (retroFrameType != null)
                            break;
                    }
                    if (retroFrameType == null)
                        return;
                }

                const System.Reflection.BindingFlags anyStatic = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                const System.Reflection.BindingFlags anyInstance = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;

                System.Reflection.FieldInfo panelField = retroFrameType.GetField("overlayPanel", anyStatic);
                object panel = panelField != null ? panelField.GetValue(null) : null;
                if (panel == null)
                    return;

                retroFramePanel = panel as BaseScreenComponent;
                System.Reflection.FieldInfo labelField = panel.GetType().GetField("nameLabel", anyInstance);
                retroFrameName = labelField != null ? labelField.GetValue(panel) as TextLabel : null;
                retroFrameStarted = panel.GetType().GetField("Started", anyInstance);
                System.Reflection.FieldInfo headField = panel.GetType().GetField("headPanel", anyInstance);
                retroFrameHead = headField != null ? headField.GetValue(panel) as Panel : null;
                if (retroFrameName != null)
                    retroFrameName.TextColor = new Color(0.95f, 0.9f, 0.75f, 1f);
            }

            // Turned off by a death that didn't happen
            if (retroFramePanel != null && !retroFramePanel.Enabled && retroFrameStarted != null
                && (bool)retroFrameStarted.GetValue(retroFramePanel)
                && GameManager.Instance.StateManager.GameInProgress
                && GameManager.Instance.PlayerEntity.CurrentHealth > 0
                && !(GameManager.Instance.PlayerDeath != null && GameManager.Instance.PlayerDeath.DeathInProgress)
                && !(DaggerfallWorkshop.Game.Serialization.SaveLoadManager.HasInstance && DaggerfallWorkshop.Game.Serialization.SaveLoadManager.Instance.LoadInProgress))
                retroFramePanel.Enabled = true;
        }

        // Every frame, after all mod Updates and before drawing. Retro-Frame writes and sizes the full name in
        // its Update, so swap in the first name here.
        public static void LateTick()
        {
            CoopModGuards.Tick();
            CoopDungeonHumans.Tick();
            CoopLeadership.Tick();
            CoopSpells.Tick();
            CoopWeatherLight.Tick();
            CoopGlue.Tick();

            if (!GameManager.HasInstance || GameManager.Instance.PlayerEntity == null)
                return;

            // Familiar portrait = the creature, not the underlying character's face
            if (retroFrameHead != null && CoopFamiliar.Active && CoopFamiliar.Current != null)
            {
                Texture2D portrait = CoopFamiliar.Portrait(CoopFamiliar.Current.Kind);
                if (portrait != null)
                {
                    retroFrameHead.BackgroundTexture = portrait;
                    retroFrameHead.Enabled = true;
                }
            }

            if (retroFrameName == null)
                return;

            try
            {
                string full = GameManager.Instance.PlayerEntity.Name;
                if (!object.ReferenceEquals(full, retroFullName))
                {
                    // (Same string object = same name: nothing to work out, nothing to allocate)
                    retroFullName = full;
                    string first = (full ?? "").Trim();
                    int space = first.IndexOf(' ');
                    retroFirstName = space > 0 ? first.Substring(0, space) : first;
                }
                string name = retroFirstName;
                if (retroFrameName.Text != name)
                    retroFrameName.Text = name;

                // Mod's own sizes, by shown text length
                if (!DaggerfallUnity.Settings.SDFFontRendering)
                {
                    float scale = 3.5f * (name.Length <= 5 ? 1.2f : (name.Length <= 7 ? 1f : 0.75f));
                    if (!Mathf.Approximately(retroFrameName.TextScale, scale))
                        retroFrameName.TextScale = scale;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[CoopMods] Could not adjust Retro-Frame's name label: " + e.Message);
                retroFrameName = null;
            }
        }

        // ------------------------------------------------------------------
        // Title screen
        // ------------------------------------------------------------------

        public static void Hook()
        {
            if (hooked)
                return;
            hooked = true;
            DaggerfallStartWindow.OnStartFirstVisible += OnTitleScreen;
        }

        // First time reaching the title screen: show the supported mods
        static void OnTitleScreen()
        {
            if (!Available || PlayerPrefs.GetInt(seenPref, 0) != 0)
                return;

            PlayerPrefs.SetInt(seenPref, 1);
            PlayerPrefs.Save();
            ShowWindow();
        }

        public static void ShowWindow()
        {
            IUserInterfaceManager uiManager = DaggerfallUI.UIManager;
            uiManager.PushWindow(new CoopModsWindow(uiManager, uiManager.TopWindow));
        }

        // ------------------------------------------------------------------
        // Host and joining player
        // ------------------------------------------------------------------

        // Host's enabled mods, one per line: file name, tab, version, tab, title - in load order
        public static string Describe()
        {
            if (!Available)
                return "";

            StringBuilder sb = new StringBuilder();
            foreach (Mod mod in ModManager.Instance.GetAllMods())
            {
                if (mod == null || !mod.Enabled || mod.ModInfo == null)
                    continue;
                sb.Append(mod.FileName).Append('\t').Append(mod.ModInfo.ModVersion ?? "").Append('\t').Append(mod.Title ?? mod.FileName).Append('\n');
            }
            return sb.ToString();
        }

        class HostMod
        {
            public string File;
            public string Version;
            public string Title;
        }

        static List<HostMod> Parse(string described)
        {
            List<HostMod> mods = new List<HostMod>();
            foreach (string line in (described ?? "").Split('\n'))
            {
                string[] parts = line.Split('\t');
                if (parts.Length >= 3 && parts[0] != "")
                    mods.Add(new HostMod { File = parts[0], Version = parts[1], Title = parts[2] });
            }
            return mods;
        }

        static Mod LocalMod(string fileName)
        {
            foreach (Mod mod in ModManager.Instance.Mods)
            {
                if (mod != null && string.Equals(mod.FileName, fileName, StringComparison.OrdinalIgnoreCase))
                    return mod;
            }
            return null;
        }

        // Joiner's side, on receiving the host's mods. Personal mods ignored; other differences listed, with
        // an offer to match where possible.
        public static void CompareWithHost(string described)
        {
            if (!Available)
                return;

            List<HostMod> hostMods = Parse(described);
            List<string> missing = new List<string>();      // not installed here
            List<string> switchedOff = new List<string>();  // installed, not enabled
            List<string> versions = new List<string>();
            List<string> extra = new List<string>();        // enabled here, not on host

            HashSet<string> onHost = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (HostMod hostMod in hostMods)
            {
                onHost.Add(hostMod.File);

                Mod local = LocalMod(hostMod.File);
                Fit fit = local != null ? FitOf(local) : FitOfName(hostMod.File, hostMod.Title);
                if (fit == Fit.Personal)
                    continue;

                if (local == null)
                    missing.Add(hostMod.Title);
                else if (!local.Enabled)
                    switchedOff.Add(hostMod.Title);
                else if ((local.ModInfo.ModVersion ?? "") != hostMod.Version)
                    versions.Add(hostMod.Title + " (host " + hostMod.Version + ", you " + local.ModInfo.ModVersion + ")");
            }

            foreach (Mod mod in ModManager.Instance.Mods)
            {
                if (mod != null && mod.Enabled && !onHost.Contains(mod.FileName) && FitOf(mod) != Fit.Personal)
                    extra.Add(mod.Title);
            }

            if (missing.Count + switchedOff.Count + versions.Count + extra.Count == 0)
            {
                Debug.Log("[CoopMods] This game's mods match the host's.");
                return;
            }

            List<string> lines = new List<string>();
            lines.Add("YOUR MODS DIFFER FROM THE HOST'S.");
            lines.Add("");
            AddLines(lines, "The host has, you don't:", missing);
            AddLines(lines, "The host has, yours is off:", switchedOff);
            AddLines(lines, "Different versions:", versions);
            AddLines(lines, "You have, the host doesn't:", extra);

            Debug.LogWarning("[CoopMods] " + string.Join(" | ", lines.ToArray()));

            IUserInterfaceManager uiManager = DaggerfallUI.UIManager;
            DaggerfallMessageBox box = new DaggerfallMessageBox(uiManager, uiManager.TopWindow);

            // Can toggle mods for the player; can't fetch missing ones or other versions.
            bool canMatch = switchedOff.Count + extra.Count > 0;
            if (canMatch)
            {
                lines.Add("");
                lines.Add(missing.Count + versions.Count > 0
                    ? "Switch yours on and off to match as far as possible, and restart?"
                    : "Switch yours on and off to match, and restart?");
                box.SetText(lines.ToArray());
                box.AddButton(DaggerfallMessageBox.MessageBoxButtons.Yes);
                box.AddButton(DaggerfallMessageBox.MessageBoxButtons.No);
                box.OnButtonClick += (sender, button) =>
                {
                    sender.CloseWindow();
                    if (button == DaggerfallMessageBox.MessageBoxButtons.Yes)
                        MatchHost(hostMods);
                };
            }
            else
            {
                lines.Add("");
                lines.Add("MODS on the title screen says where to get them.");
                box.SetText(lines.ToArray());
                box.ClickAnywhereToClose = true;
            }
            box.Show();
        }

        static Fit FitOfName(string fileName, string title)
        {
            Build();
            string file = Normalise(fileName);
            string normalTitle = Normalise(title);
            foreach (Entry entry in entries)
            {
                foreach (string key in entry.Keys)
                {
                    if (key == file || key == normalTitle)
                        return entry.Fit;
                }
            }
            return Fit.Shared;
        }

        static void AddLines(List<string> lines, string heading, List<string> names)
        {
            if (names.Count == 0)
                return;

            lines.Add(heading);
            const int shown = 6;
            for (int i = 0; i < names.Count && i < shown; i++)
                lines.Add("  " + names[i]);
            if (names.Count > shown)
                lines.Add("  ... and " + (names.Count - shown) + " more");
        }

        // Switch to the host's set in the host's order; personal mods unchanged
        static void MatchHost(List<HostMod> hostMods)
        {
            Dictionary<string, int> hostOrder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < hostMods.Count; i++)
                hostOrder[hostMods[i].File] = i;

            List<Mod> mods = new List<Mod>(ModManager.Instance.GetAllMods());
            foreach (Mod mod in mods)
            {
                if (mod != null && FitOf(mod) != Fit.Personal)
                    mod.Enabled = hostOrder.ContainsKey(mod.FileName);
            }

            // Host's mods first in host order; everything else after, unchanged
            List<Mod> ordered = new List<Mod>(mods);
            ordered.Sort((a, b) =>
            {
                int ia, ib;
                bool ha = hostOrder.TryGetValue(a.FileName, out ia);
                bool hb = hostOrder.TryGetValue(b.FileName, out ib);
                if (ha && hb) return ia - ib;
                if (ha != hb) return ha ? -1 : 1;
                return mods.IndexOf(a) - mods.IndexOf(b);
            });
            for (int i = 0; i < ordered.Count; i++)
                ordered[i].LoadPriority = i;
            ModManager.Instance.SortMods();

            SaveAndRestart();
        }
    }
}
