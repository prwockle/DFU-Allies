// DEX Enemy Toggler
// Patch for Daggerfall Enemy Expansion (written for v1.3.4): one checkbox per enemy it adds.
//
// DEX adds its enemies by rewriting the random encounter tables (20 enemies per dungeon type and climate)
// whenever the player enters a dungeon or changes climate. This mod leaves DEX and its data untouched: it
// listens for the same events, runs right after, and removes disabled enemies from the tables about to be
// used, replacing each with the nearest still-enabled enemy in the same list.
//
// Can't reach: enemies a quest or another mod requests by name.

using System.Collections.Generic;
using UnityEngine;
using DaggerfallConnect;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Utility.ModSupport;
using DaggerfallWorkshop.Game.Utility.ModSupport.ModSettings;
using DaggerfallWorkshop.Utility;

namespace DexEnemyToggle
{
    public class DexEnemyToggleMod : MonoBehaviour
    {
        struct Enemy
        {
            public readonly int Id;
            public readonly string Key;         // name in the mod settings
            public readonly string Section;

            public Enemy(int id, string key, string section)
            {
                Id = id;
                Key = key;
                Section = section;
            }
        }

        // Daggerfall Enemy Expansion v1.3.4 enemies, by its IDs
        static readonly Enemy[] enemies =
        {
            new Enemy(256, "Goblin", "Monsters"),
            new Enemy(257, "Homunculus", "Monsters"),
            new Enemy(258, "LizardMan", "Monsters"),
            new Enemy(259, "LizardWarrior", "Monsters"),
            new Enemy(260, "Bat", "Monsters"),
            new Enemy(261, "Medusa", "Monsters"),
            new Enemy(262, "Wolf", "Monsters"),
            new Enemy(263, "SnowWolf", "Monsters"),
            new Enemy(264, "HellHound", "Monsters"),
            new Enemy(265, "Grotesque", "Monsters"),
            new Enemy(266, "SkeletalSoldier", "Monsters"),
            new Enemy(267, "Dog", "Monsters"),
            new Enemy(268, "Nymph", "Monsters"),
            new Enemy(269, "Minotaur", "Monsters"),
            new Enemy(270, "IronGolem", "Monsters"),
            new Enemy(271, "BloodSpider", "Monsters"),
            new Enemy(272, "Troll", "Monsters"),
            new Enemy(273, "GloomWraith", "Monsters"),
            new Enemy(274, "FadedGhost", "Monsters"),
            new Enemy(275, "VengefulKingLysandus", "Monsters"),
            new Enemy(276, "FireDaemon", "Monsters"),
            new Enemy(277, "Ghoul", "Monsters"),
            new Enemy(278, "Boar", "Monsters"),
            new Enemy(279, "LandDreugh", "Monsters"),
            new Enemy(280, "MountainLion", "Monsters"),
            new Enemy(281, "Mudcrab", "Monsters"),
            new Enemy(282, "Ogre", "Monsters"),
            new Enemy(283, "WillOWisp", "Monsters"),
            new Enemy(284, "IceGolem", "Monsters"),
            new Enemy(285, "DremoraChurl", "Monsters"),
            new Enemy(286, "StoneGolem", "Monsters"),
            new Enemy(287, "DireGhoul", "Monsters"),
            new Enemy(288, "Scamp", "Monsters"),
            new Enemy(289, "CenturionSphere", "Monsters"),
            new Enemy(290, "SteamCenturion", "Monsters"),
            new Enemy(384, "Druid", "Humans"),
            new Enemy(385, "Guard", "Humans"),
            new Enemy(386, "KnightRider", "Humans"),
            new Enemy(387, "RogueRider", "Humans"),
            new Enemy(388, "NecromancerAcolyte", "Humans"),
            new Enemy(389, "RogueDruid", "Humans"),
            new Enemy(390, "BountyHunter", "Humans"),
            new Enemy(391, "RoyalKnight", "Humans"),
            new Enemy(392, "ThiefRider", "Humans"),
            new Enemy(393, "NecromancerGlaivier", "Humans"),
            new Enemy(394, "NecromancerAssassin", "Humans"),
            new Enemy(395, "DarkSlayer", "Humans"),
            new Enemy(396, "WitchDefender", "Humans"),
            new Enemy(397, "SpellswordRider", "Humans"),
            new Enemy(398, "ArcherRider", "Humans"),
        };

        static Mod mod;
        static readonly HashSet<int> switchedOff = new HashSet<int>();
        static MobileTypes[][] stockTables;     // stock tables, before any mod rewrote them
        static bool settingsChanged;

        int frames;
        bool listening;

        [Invoke(StateManager.StateTypes.Start, 0)]
        public static void Init(InitParams initParams)
        {
            mod = initParams.Mod;

            RandomEncounterTable[] tables = RandomEncounters.EncounterTables;
            stockTables = new MobileTypes[tables.Length][];
            for (int i = 0; i < tables.Length; i++)
                stockTables[i] = tables[i].Enemies != null ? (MobileTypes[])tables[i].Enemies.Clone() : new MobileTypes[0];

            GameObject go = new GameObject(mod.Title);
            go.AddComponent<DexEnemyToggleMod>();

            mod.LoadSettingsCallback = LoadSettings;
            mod.LoadSettings();
            mod.IsReady = true;
        }

        static void LoadSettings(ModSettings settings, ModSettingsChange change)
        {
            switchedOff.Clear();
            List<string> names = new List<string>();
            foreach (Enemy enemy in enemies)
            {
                if (!settings.GetValue<bool>(enemy.Section, enemy.Key))
                {
                    switchedOff.Add(enemy.Id);
                    names.Add(enemy.Key);
                }
            }

            settingsChanged = true;
            Debug.Log("[DEX Enemy Toggler] Switched off: " + (names.Count > 0 ? string.Join(", ", names.ToArray()) : "nothing"));
        }

        void Update()
        {
            if (!listening)
            {
                // Mods subscribe to these events at startup. Waiting a few frames puts this mod last in line, after the
                // mod that fills the tables.
                if (++frames < 3)
                    return;

                listening = true;
                PlayerEnterExit.OnPreTransition += OnPreTransition;
                PlayerGPS.OnClimateIndexChanged += OnClimateIndexChanged;
                PlayerGPS.OnEnterLocationRect += OnEnterLocationRect;
                PlayerGPS.OnExitLocationRect += OnExitLocationRect;
                settingsChanged = true;
            }

            // Changed in the settings window mid-game: disabled enemies go immediately; re-enabled ones return with
            // the next dungeon or climate change
            if (settingsChanged)
            {
                settingsChanged = false;
                FilterTables();
            }
        }

        void OnPreTransition(PlayerEnterExit.TransitionEventArgs args)
        {
            FilterTables();
        }

        void OnClimateIndexChanged(int climateIndex)
        {
            FilterTables();
        }

        void OnEnterLocationRect(DFLocation location)
        {
            FilterTables();
        }

        void OnExitLocationRect()
        {
            FilterTables();
        }

        // Remove disabled enemies from every table currently loaded
        static void FilterTables()
        {
            if (switchedOff.Count == 0)
                return;

            RandomEncounterTable[] tables = RandomEncounters.EncounterTables;
            for (int t = 0; t < tables.Length; t++)
            {
                MobileTypes[] current = tables[t].Enemies;
                if (current == null)
                    continue;

                bool any = false;
                for (int i = 0; i < current.Length; i++)
                    any |= switchedOff.Contains((int)current[i]);
                if (!any)
                    continue;

                // New list: the old one may still be in use by its creator
                MobileTypes[] filtered = (MobileTypes[])current.Clone();
                for (int i = 0; i < current.Length; i++)
                {
                    if (switchedOff.Contains((int)current[i]))
                        filtered[i] = Replacement(current, t, i);
                }
                tables[t].Enemies = filtered;
            }
        }

        // Lists run weak to strong, so the nearest enabled neighbour is the closest match in strength and fits
        // the same kind of place. Nothing left in the list = stock enemy for that slot.
        static MobileTypes Replacement(MobileTypes[] list, int table, int slot)
        {
            for (int distance = 1; distance < list.Length; distance++)
            {
                int below = slot - distance;
                if (below >= 0 && !switchedOff.Contains((int)list[below]))
                    return list[below];

                int above = slot + distance;
                if (above < list.Length && !switchedOff.Contains((int)list[above]))
                    return list[above];
            }

            if (stockTables != null && table < stockTables.Length && stockTables[table].Length > 0)
                return stockTables[table][Mathf.Min(slot, stockTables[table].Length - 1)];

            return MobileTypes.Rat;
        }
    }
}
