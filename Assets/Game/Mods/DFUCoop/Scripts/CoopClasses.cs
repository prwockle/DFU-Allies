using System.Collections.Generic;
using UnityEngine;
using DaggerfallConnect;
using DaggerfallConnect.Arena2;
using DaggerfallConnect.Save;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.MagicAndEffects;
using DaggerfallWorkshop.Game.Player;
using DaggerfallWorkshop.Game.Utility;

namespace CoopMod
{
    // Mod classes, listed after the stock ones (and Classes Expanded's).
    //
    // Built like a custom class - class stored in the save, background quiz from the most similar stock
    // class, reputations as the custom class screen sets them - without filling in the screen.
    //
    // Merchant: trader, talker, leader. Starting spells only from schools among their primary and major
    // skills (Thaumaturgy, Alteration), not the Spellsword set a magic custom class gets.
    public static class CoopClasses
    {
        public const string MerchantName = "Merchant";

        // Stock classes (the ones with background quizzes)
        const int classicClassCount = 18;

        static readonly string[] merchantDescription =
        {
            "The Merchant is a denizen of Tamriel who has dedicated",
            "their life to appraising artifacts and peddling goods",
            "to make a living. They are adept socialites, excellent",
            "people-persons, and can convince even the strictest",
            "nobleman to part with their money. They also make for",
            "great leaders of groups, preferring to avoid violent",
            "conflict, but will rely on their followers and bodyguards",
            "to do the dirty work for them in difficult situations.",
            "",
            "Do you want to play as a Merchant?",
        };

        [RuntimeInitializeOnLoadMethod]
        static void Hook()
        {
            StartGameBehaviour.OnNewGame += StartingSpells;
            DaggerfallWorkshop.Game.Serialization.SaveLoadManager.OnLoad += OnGameLoaded;
        }

        public static List<DFCareer> ExtraClasses()
        {
            return new List<DFCareer> { Merchant() };
        }

        public static bool IsExtra(DFCareer career)
        {
            return career != null && career.Name == MerchantName && career.PrimarySkill1 == DFCareer.Skills.Leadership;
        }

        public static TextFile.Token[] Description(DFCareer career)
        {
            return DaggerfallUnity.Instance.TextProvider.CreateTokens(TextFile.Formatting.JustifyCenter, merchantDescription);
        }

        static DFCareer Merchant()
        {
            DFCareer c = new DFCareer();
            c.Name = MerchantName;

            // Custom class screen maths: 6 HP/level is two below the usual 8, 2 difficulty points each; one
            // advantage, Increased Magery (spell points = Intelligence), 2 points
            c.HitPointsPerLevel = 6;
            int difficultyPoints = -2 * (8 - c.HitPointsPerLevel) + magery;
            c.AdvancementMultiplier = 0.3f + (2.7f * (difficultyPoints + 12) / 52f);

            c.Strength = 40;
            c.Intelligence = 52;
            c.Willpower = 49;
            c.Agility = 47;
            c.Endurance = 48;
            c.Personality = 70;
            c.Speed = 44;
            c.Luck = 50;

            c.PrimarySkill1 = DFCareer.Skills.Leadership;
            c.PrimarySkill2 = DFCareer.Skills.Mercantile;
            c.PrimarySkill3 = DFCareer.Skills.Thaumaturgy;
            c.MajorSkill1 = DFCareer.Skills.Etiquette;
            c.MajorSkill2 = DFCareer.Skills.Alteration;
            c.MajorSkill3 = DFCareer.Skills.Streetwise;
            c.MinorSkill1 = DFCareer.Skills.Illusion;
            c.MinorSkill2 = DFCareer.Skills.BluntWeapon;
            c.MinorSkill3 = DFCareer.Skills.Lockpicking;
            c.MinorSkill4 = DFCareer.Skills.Medical;
            c.MinorSkill5 = DFCareer.Skills.Daedric;
            c.MinorSkill6 = DFCareer.Skills.Orcish;

            GiveMagery(c);

            CopyLimits(c);
            return c;
        }

        // Merchant equipment limits = Bard's (read from the installed Bard, so class mods apply). Equipment
        // only; magic is the Merchant's own.
        const string limitsLikeClass = "Bard";

        static void CopyLimits(DFCareer c)
        {
            DFCareer like = FindClassicClass(limitsLikeClass);
            if (like != null)
            {
                c.ForbiddenArmors = like.ForbiddenArmors;
                c.ForbiddenShields = like.ForbiddenShields;
                c.ForbiddenMaterials = like.ForbiddenMaterials;
                c.ForbiddenProficiencies = like.ForbiddenProficiencies;
                c.ExpertProficiencies = like.ExpertProficiencies;
            }
            else
            {
                // Classic Bard's limits, if the file isn't found
                c.ForbiddenArmors = DFCareer.ArmorFlags.Plate;
                c.ForbiddenShields = DFCareer.ShieldFlags.KiteShield | DFCareer.ShieldFlags.TowerShield;
            }
        }

        static DFCareer FindClassicClass(string name)
        {
            for (int i = 0; i < classicClassCount; i++)
            {
                string path = System.IO.Path.Combine(DaggerfallUnity.Instance.Arena2Path, string.Format("CLASS{0:00}.CFG", i));
                if (!System.IO.File.Exists(path))
                    continue;
                ClassFile file = new ClassFile();
                if (file.Load(path) && file.Career != null && file.Career.Name == name)
                    return file.Career;
            }
            return null;
        }

        // Increased Magery: spell points = Intelligence, so the Merchant's Thaumaturgy (Detect Ally, Teleport To
        // Ally) is castable within the first few levels. Worth 2 difficulty points on the custom class screen.
        const int magery = 2;

        static void GiveMagery(DFCareer c)
        {
            c.SpellPointMultiplier = DFCareer.SpellPointMultipliers.Times_1_00;
            c.SpellPointMultiplierValue = 1f;
        }

        // Upgrade Merchants from older saves (equipment limits, magery)
        static void OnGameLoaded(DaggerfallWorkshop.Game.Serialization.SaveData_v1 saveData)
        {
            PlayerEntity player = GameManager.HasInstance ? GameManager.Instance.PlayerEntity : null;
            if (player == null || !IsExtra(player.Career))
                return;
            CopyLimits(player.Career);
            if (player.Career.SpellPointMultiplierValue < 1f)
            {
                GiveMagery(player.Career);
                player.Career.AdvancementMultiplier = 0.3f + (2.7f * (-2 * (8 - player.Career.HitPointsPerLevel) + magery + 12) / 52f);
            }
        }

        // Class picked from the list: set up the character like a custom class
        public static void Apply(CharacterDocument document, DFCareer career, List<DFCareer> classList)
        {
            document.isCustom = true;
            document.career = career;

            // Background quiz of the most similar stock class
            List<DFCareer> classic = classList.GetRange(0, Mathf.Min(classicClassCount, classList.Count));
            document.classIndex = BiogFile.GetClassAffinityIndex(career, classic);

            document.reputationMerchants = 3;
            document.reputationCommoners = 5;
            document.reputationScholars = -7;
            document.reputationNobility = 0;
            document.reputationUnderworld = -1;
        }

        // New Merchant: only spells of their own schools, plus the stock starting spells of those schools
        static void StartingSpells()
        {
            if (!GameManager.HasInstance)
                return;
            PlayerEntity player = GameManager.Instance.PlayerEntity;
            EntityEffectBroker broker = GameManager.Instance.EntityEffectBroker;
            if (player == null || broker == null || !IsExtra(player.Career))
                return;

            HashSet<DFCareer.MagicSkills> schools = new HashSet<DFCareer.MagicSkills>();
            foreach (DFCareer.Skills skill in new[] { player.Career.PrimarySkill1, player.Career.PrimarySkill2, player.Career.PrimarySkill3,
                                                      player.Career.MajorSkill1, player.Career.MajorSkill2, player.Career.MajorSkill3 })
            {
                if (System.Enum.IsDefined(typeof(DFCareer.MagicSkills), (int)skill))
                    schools.Add((DFCareer.MagicSkills)(int)skill);
            }

            // What the game gave them as a magic custom class
            EffectBundleSettings[] given = player.GetSpells();
            for (int i = given.Length - 1; i >= 0; i--)
            {
                if (!OfSchools(given[i], schools, broker))
                {
                    Debug.Log("[CoopClasses] " + player.Career.Name + ": left out the starting spell " + given[i].Name + ".");
                    player.DeleteSpell(i);
                }
            }

            // All classes' starting spells, filtered to the right schools
            TextAsset starting = Resources.Load<TextAsset>("StartingSpells");
            if (starting == null)
                return;
            List<CareerStartingSpells> sets = DaggerfallWorkshop.Game.Serialization.SaveLoadManager.Deserialize(
                typeof(List<CareerStartingSpells>), starting.text) as List<CareerStartingSpells>;
            if (sets == null)
                return;

            HashSet<int> added = new HashSet<int>();
            foreach (CareerStartingSpells set in sets)
            {
                foreach (StartingSpell spell in set.SpellsList)
                {
                    if (!added.Add(spell.SpellID))
                        continue;
                    SpellRecord.SpellRecordData record;
                    EffectBundleSettings bundle;
                    if (!broker.GetClassicSpellRecord(spell.SpellID, out record)
                        || !broker.ClassicSpellRecordDataToEffectBundleSettings(record, BundleTypes.Spell, out bundle))
                        continue;
                    if (OfSchools(bundle, schools, broker) && !Knows(player, bundle.Name))
                        player.AddSpell(bundle);
                }
            }
        }

        static bool OfSchools(EffectBundleSettings spell, HashSet<DFCareer.MagicSkills> schools, EntityEffectBroker broker)
        {
            if (spell.Effects == null || spell.Effects.Length == 0)
                return false;
            foreach (EffectEntry entry in spell.Effects)
            {
                IEntityEffect template = broker.GetEffectTemplate(entry.Key);
                if (template == null || !schools.Contains(template.Properties.MagicSkill))
                    return false;
            }
            return true;
        }

        static bool Knows(PlayerEntity player, string name)
        {
            foreach (EffectBundleSettings spell in player.GetSpells())
            {
                if (spell.Name == name)
                    return true;
            }
            return false;
        }
    }
}
