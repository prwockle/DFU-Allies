using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Mirror;
using DaggerfallConnect;
using DaggerfallConnect.Utility;
using DaggerfallConnect.Arena2;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Utility;

namespace CoopMod
{
    public class SkinEntry
    {
        public int Key;
        public string Name;
        public string Category;
        public int EnemyId;
        public MobileGender Gender;
        public int Archive;
        public bool Human;

        // One of the eight human looks (see CoopSkins.HumanLooks): fixed sprite sets, whatever the
        // animation-source enemy is dressed in. 0 for other skins.
        public int MaleArchive;
        public int FemaleArchive;

        // Mounted form when decided by look rather than enemy (0 = by enemy)
        public int Rider;
        public Texture2D Preview;
        public Texture2D[] PreviewFrames;
    }

    /// <summary>
    /// Skins are DFU enemy sprite sets (enemy id + gender). Built from GameObjectHelper.EnemyDict.
    /// </summary>
    public static class CoopSkins
    {
        // Enemy ids excluded from the skin list (MobileTypes values players shouldn't be)
        public static readonly HashSet<int> ExcludedEnemyIds = new HashSet<int>();

        public const string CategoryHumanoid = "Humanoid";
        public const string CategoryMonster = "Monster";
        public const string CategoryMods = "From Mods";

        // Player size options. Index is what gets saved and synced.
        public const byte SizeMedium = 0;
        public const byte SizeBig = 1;
        public const byte SizeSmall = 2;
        public const byte SizeFamiliar = 3;     // not in the menu: three-quarter-size familiars (see CoopFamiliar)

        public static float SizeFactor(byte size)
        {
            switch (size)
            {
                // ~6'5" and 5'5" next to the 6' default
                case SizeBig: return 1.07f;
                case SizeSmall: return 0.92f;
                case SizeFamiliar: return 0.75f;
                default: return 1f;
            }
        }

        private static List<SkinEntry> entries;
        private static Dictionary<int, SkinEntry> byKey;

        public static IList<SkinEntry> All
        {
            get
            {
                Build();
                return entries;
            }
        }

        public static bool IsNetworked
        {
            get { return NetworkClient.localPlayer != null; }
        }

        public static SkinEntry Get(int key)
        {
            Build();
            SkinEntry e;
            if (byKey.TryGetValue(key, out e))
                return e;

            // Skin saved under the old by-class list: that class's look
            int classId = key / 4, sex = key % 4;
            MobileEnemy worn;
            if (key >= 0 && (sex == 1 || sex == 2) && classId >= (int)MobileTypes.Mage && classId <= (int)MobileTypes.Knight
                && GameObjectHelper.EnemyDict.TryGetValue(classId, out worn)
                && byKey.TryGetValue(LookKey(worn.MaleTexture, sex), out e))
                return e;

            // Any other creature: not in the menu, but worn by players possessing one (see
            // CoopFamiliar.Possession), so every game needs it to draw them
            MobileEnemy any;
            if (key >= 0 && sex <= 2 && !ExcludedEnemyIds.Contains(classId) && GameObjectHelper.EnemyDict.TryGetValue(classId, out any))
            {
                bool human = any.Affinity == MobileAffinity.Human;
                MobileGender gender = sex == 2 ? MobileGender.Female : sex == 1 ? MobileGender.Male : MobileGender.Unspecified;
                int archive = sex == 2 && any.FemaleTexture > 0 ? any.FemaleTexture : any.MaleTexture;
                AddTo(new List<SkinEntry>(), classId, EnemyName(classId), gender, sex, archive, human, CategoryMonster);
                if (byKey.TryGetValue(key, out e))
                    return e;
            }
            return null;
        }

        // Random skin for players without one: humanoid class sprites only
        public static int RandomKey()
        {
            Build();
            List<SkinEntry> pool = entries.FindAll(e => e.Human);
            if (pool.Count == 0)
                pool = entries;
            if (pool.Count == 0)
                return -1;
            return pool[UnityEngine.Random.Range(0, pool.Count)].Key;
        }

        public static MobileEnemy ToMobileEnemy(SkinEntry entry)
        {
            MobileEnemy e = GameObjectHelper.EnemyDict[entry.EnemyId];
            e.Gender = entry.Gender;
            if (entry.MaleArchive != 0)
            {
                e.MaleTexture = entry.MaleArchive;
                e.FemaleTexture = entry.FemaleArchive;
            }
            e.Reactions = MobileReactions.Passive;
            return e;
        }

        public static bool HasSpellAnimation(SkinEntry entry)
        {
            if (entry == null)
                return false;
            MobileEnemy e = ToMobileEnemy(entry);
            return e.SpellAnimFrames != null && e.SpellAnimFrames.Length > 0;
        }

        public static bool HasPrimaryAttackAnimation(SkinEntry entry)
        {
            if (entry == null)
                return false;
            MobileEnemy e = ToMobileEnemy(entry);
            return e.PrimaryAttackAnimFrames != null && e.PrimaryAttackAnimFrames.Length > 0;
        }

        public static bool HasRangedAttackAnimation(SkinEntry entry)
        {
            if (entry == null)
                return false;
            MobileEnemy e = ToMobileEnemy(entry);
            return e.RangedAttackAnimFrames != null && e.RangedAttackAnimFrames.Length > 0;
        }

        // Human looks, each as female and male skin, in menu order.
        //
        // 18 human enemy classes share 8 sprite sets, and mods reshuffle who wears what (Roleplay & Realism:
        // knight = horned armour, archer = tunic, bard = bare chest...). So a skin is a look - the man's and
        // woman's sprite sets under a name of its own - not a class. Animation timing comes from whichever
        // class wears those sprites in this game; the sprites shown are always the look's.
        private struct HumanLook
        {
            public readonly string Name;
            public readonly int Male, Female;       // texture archives
            public readonly MobileTypes Owner;      // class wearing it in an unmodded game
            public readonly int Rider;              // DEX rider it becomes on a horse

            public HumanLook(string name, int male, int female, MobileTypes owner, int rider)
            {
                Name = name;
                Male = male;
                Female = female;
                Owner = owner;
                Rider = rider;
            }
        }

        private static readonly HumanLook[] HumanLooks =
        {
            new HumanLook("Acrobat", 484, 483, MobileTypes.Acrobat, DexThiefRider),             // green hood
            new HumanLook("Barbarian", 482, 481, MobileTypes.Archer, DexKnightRider),           // helmet and little else
            new HumanLook("Battlemage", 476, 475, MobileTypes.Spellsword, DexSpellswordRider),  // hood, staff or sword, armoured legs
            new HumanLook("Fighter (Heavy)", 488, 487, MobileTypes.Knight, DexKnightRider),     // plate and mail
            new HumanLook("Fighter (Light)", 480, 479, MobileTypes.Assassin, DexArcherRider),   // helmet, tunic and cape
            new HumanLook("Knight", 478, 477, MobileTypes.Sorcerer, DexKnightRider),            // dark plate, horned or winged helmet
            new HumanLook("Rogue", 490, 489, MobileTypes.Battlemage, DexRogueRider),            // hood and jerkin
            new HumanLook("Spellcaster", 486, 485, MobileTypes.Mage, DexSpellswordRider),       // robe and staff
        };

        // Look skin keys, separate from enemy keys: the man's sprite set, then 1 = man, 2 = woman
        private const int LookKeyBase = 20000;

        private static int LookKey(int maleArchive, int sex)
        {
            return (LookKeyBase + maleArchive) * 4 + sex;
        }

        private static void AddLook(HumanLook look)
        {
            // Whoever wears these sprites in this game; fallback: the class they were made for
            int wearer = -1;
            for (int id = (int)MobileTypes.Mage; id <= (int)MobileTypes.Knight; id++)
            {
                MobileEnemy candidate;
                if (GameObjectHelper.EnemyDict.TryGetValue(id, out candidate)
                    && candidate.MaleTexture == look.Male && candidate.FemaleTexture == look.Female)
                {
                    wearer = id;
                    break;
                }
            }
            if (wearer < 0)
                wearer = (int)look.Owner;
            if (!GameObjectHelper.EnemyDict.ContainsKey(wearer))
                return;

            for (int sex = 2; sex >= 1; sex--)
            {
                SkinEntry s = new SkinEntry();
                s.Key = LookKey(look.Male, sex);
                s.Name = look.Name + (sex == 2 ? " <F>" : " <M>");
                s.Category = CategoryHumanoid;
                s.EnemyId = wearer;
                s.Gender = sex == 2 ? MobileGender.Female : MobileGender.Male;
                s.Archive = sex == 2 ? look.Female : look.Male;
                s.Human = true;
                s.MaleArchive = look.Male;
                s.FemaleArchive = look.Female;
                s.Rider = Ride(look.Rider, AsSkin);

                entries.Add(s);
                byKey.Add(s.Key, s);
            }
        }

        // Menu shows exactly these skins, in this order. Other enemy sprites aren't offered.
        private static void Build()
        {
            if (entries != null)
                return;

            entries = new List<SkinEntry>();
            byKey = new Dictionary<int, SkinEntry>();

            foreach (HumanLook look in HumanLooks)
                AddLook(look);
            AddListed(MobileTypes.Orc, "Orc", MobileGender.Unspecified, CategoryHumanoid);
            AddListed(MobileTypes.OrcSergeant, "Orc Sergeant", MobileGender.Unspecified, CategoryHumanoid);
            AddListed(MobileTypes.OrcShaman, "Orc Shaman", MobileGender.Unspecified, CategoryHumanoid);
            AddListed(MobileTypes.OrcWarlord, "Orc Warlord", MobileGender.Unspecified, CategoryHumanoid);
            AddListed(MobileTypes.Knight_CityWatch, "City Watch", MobileGender.Male, CategoryHumanoid);

            AddListed(MobileTypes.DaedraLord, "Daedra Lord", MobileGender.Unspecified, CategoryMonster);
            AddListed(MobileTypes.DaedraSeducer, "Daedra Seducer", MobileGender.Unspecified, CategoryMonster);
            AddListed(MobileTypes.Vampire, "Vampire", MobileGender.Unspecified, CategoryMonster);
            AddListed(MobileTypes.VampireAncient, "Ancient Vampire", MobileGender.Unspecified, CategoryMonster);
            AddListed(MobileTypes.Daedroth, "Daedroth", MobileGender.Unspecified, CategoryMonster);
            AddListed(MobileTypes.Gargoyle, "Gargoyle", MobileGender.Unspecified, CategoryMonster);

            AddModHumans();

            // Not in the menu: familiar players only (see CoopFamiliar)
            foreach (CoopFamiliar.Breed breed in CoopFamiliar.Breeds)
            {
                MobileEnemy familiar;
                if (GameObjectHelper.EnemyDict.TryGetValue((int)breed.Creature, out familiar))
                    AddTo(new List<SkinEntry>(), familiar.ID, breed.Name, MobileGender.Unspecified, 0, familiar.MaleTexture, false, CategoryMonster);
            }
        }

        // Human enemies added by other mods (Daggerfall Enemy Expansion's acolytes, bounty hunters...) can be
        // worn too. Nothing copied or changed: the mod registers them with the game, sprites included, and the
        // skin is that enemy. No mod = nothing listed; every player needs the mod to see such a skin.
        //
        // Daggerfall Enemy Expansion (DEX) sorting, by its enemy IDs:
        //  - riders not offered: they're the mounted form (see RiderFor)
        //  - a few humans are recolours of stock ones: left out
        //  - one creature offered alongside the humans
        //  - stock barbarians and monks, which DEX redraws, offered only here
        const string DexName = "Daggerfall Enemy Expansion";
        const int DexKnightRider = 386, DexRogueRider = 387, DexThiefRider = 392, DexSpellswordRider = 397, DexArcherRider = 398;
        static readonly int[] dexRiders = { DexKnightRider, DexRogueRider, DexThiefRider, DexSpellswordRider, DexArcherRider };
        static readonly int[] dexRecolours = { 384, 385, 389 };     // Druid, Guard, Rogue Druid
        static readonly int[] dexCreatures = { 259 };               // Lizard Warrior

        // Stock barbarians and monks have no sprites of their own (they borrow other classes' looks), so as
        // skins they'd duplicate. DEX gives them their own; offered with the mod skins.
        static readonly MobileTypes[] dexRedrawnClasses = { MobileTypes.Barbarian, MobileTypes.Monk };

        // Mounted rider per skin. DEX has 5 riders, each male and female, so skins share. A skin keeps its
        // own sex or maps to a fixed rider; anything unlisted (including future additions) = male knight.
        const int AsSkin = 0, AsMale = 1, AsFemale = 2;

        static int Ride(int rider, int sex)
        {
            return rider * 4 + sex;
        }

        static readonly Dictionary<int, int> riderOfSkin = new Dictionary<int, int>
        {
            // Eight human looks carry their own (see HumanLooks). Classes DEX redrew:
            { (int)MobileTypes.Barbarian, Ride(DexKnightRider, AsSkin) }, { (int)MobileTypes.Monk, Ride(DexThiefRider, AsSkin) },
            { (int)MobileTypes.Knight_CityWatch, Ride(DexKnightRider, AsSkin) },

            // Orcs and monsters
            { (int)MobileTypes.Daedroth, Ride(DexKnightRider, AsMale) }, { (int)MobileTypes.Gargoyle, Ride(DexKnightRider, AsMale) },
            { (int)MobileTypes.OrcWarlord, Ride(DexKnightRider, AsMale) }, { (int)MobileTypes.OrcSergeant, Ride(DexKnightRider, AsMale) },
            { (int)MobileTypes.Orc, Ride(DexArcherRider, AsMale) },
            { (int)MobileTypes.OrcShaman, Ride(DexSpellswordRider, AsFemale) },
            { (int)MobileTypes.Vampire, Ride(DexSpellswordRider, AsFemale) }, { (int)MobileTypes.DaedraSeducer, Ride(DexSpellswordRider, AsFemale) },
            { (int)MobileTypes.VampireAncient, Ride(DexRogueRider, AsMale) },

            // DEX's own (by its IDs): Lizard Warrior, Necromancer Acolyte, Bounty Hunter, Necromancer Glaivier,
            // Necromancer Assassin, Dark Slayer, Witch Defender
            { 259, Ride(DexRogueRider, AsMale) },
            { 388, Ride(DexSpellswordRider, AsFemale) },
            { 390, Ride(DexRogueRider, AsMale) },
            { 393, Ride(DexRogueRider, AsMale) },
            { 394, Ride(DexRogueRider, AsFemale) },
            { 395, Ride(DexRogueRider, AsSkin) },
            { 396, Ride(DexSpellswordRider, AsFemale) },
        };

        static string EnemyName(int id)
        {
            string name;
            try
            {
                name = TextManager.Instance.GetLocalizedEnemyName(id);
            }
            catch (System.Exception)
            {
                name = null;
            }
            return string.IsNullOrEmpty(name) ? "Enemy " + id : name;
        }

        private static void AddModHumans()
        {
            bool dex = CoopMods.IsRunning(DexName);

            if (dex)
            {
                foreach (MobileTypes type in dexRedrawnClasses)
                {
                    AddListed(type, type + " (DEX) <F>", MobileGender.Female, CategoryMods);
                    AddListed(type, type + " (DEX) <M>", MobileGender.Male, CategoryMods);
                }
            }

            List<int> ids = new List<int>();
            foreach (KeyValuePair<int, MobileEnemy> pair in GameObjectHelper.EnemyDict)
            {
                if (System.Enum.IsDefined(typeof(MobileTypes), pair.Key) || pair.Value.Affinity != MobileAffinity.Human
                    || ExcludedEnemyIds.Contains(pair.Key))
                    continue;
                if (dex && (System.Array.IndexOf(dexRiders, pair.Key) >= 0 || System.Array.IndexOf(dexRecolours, pair.Key) >= 0))
                    continue;
                ids.Add(pair.Key);
            }
            ids.Sort();

            foreach (int id in ids)
            {
                MobileEnemy enemy = GameObjectHelper.EnemyDict[id];
                string name = EnemyName(id);

                // Not flagged human: that flag marks skins eligible for random assignment
                if (enemy.FemaleTexture > 0 && enemy.FemaleTexture != enemy.MaleTexture)
                {
                    AddTo(entries, id, name + " <F>", MobileGender.Female, 2, enemy.FemaleTexture, false, CategoryMods);
                    AddTo(entries, id, name + " <M>", MobileGender.Male, 1, enemy.MaleTexture, false, CategoryMods);
                }
                else
                {
                    AddTo(entries, id, name, MobileGender.Male, 1, enemy.MaleTexture, false, CategoryMods);
                }
            }

            if (!dex)
                return;

            foreach (int id in dexCreatures)
            {
                MobileEnemy creature;
                if (GameObjectHelper.EnemyDict.TryGetValue(id, out creature))
                    AddTo(entries, id, EnemyName(id), MobileGender.Unspecified, 0, creature.MaleTexture, false, CategoryMods);
            }

            // Riders: wearable, not pickable
            List<SkinEntry> unlisted = new List<SkinEntry>();
            foreach (int id in dexRiders)
            {
                MobileEnemy rider;
                if (!GameObjectHelper.EnemyDict.TryGetValue(id, out rider))
                    continue;
                AddTo(unlisted, id, EnemyName(id), MobileGender.Female, 2, rider.FemaleTexture > 0 ? rider.FemaleTexture : rider.MaleTexture, false, CategoryMods);
                AddTo(unlisted, id, EnemyName(id), MobileGender.Male, 1, rider.MaleTexture, false, CategoryMods);
            }
        }

        // Mounted look: one of DEX's horse riders (see riderOfSkin). Null without the mod - same look on and off a horse.
        public static SkinEntry RiderFor(SkinEntry onFoot)
        {
            if (onFoot == null || System.Array.IndexOf(dexRiders, onFoot.EnemyId) >= 0)
                return null;

            int ride = onFoot.Rider;
            if (ride == 0 && !riderOfSkin.TryGetValue(onFoot.EnemyId, out ride))
                ride = Ride(DexKnightRider, AsMale);

            int sex = ride % 4;
            if (sex == AsSkin)
                sex = onFoot.Gender == MobileGender.Female ? AsFemale : AsMale;

            Build();
            SkinEntry entry;
            return byKey.TryGetValue((ride / 4) * 4 + sex, out entry) ? entry : null;
        }

        // Mod sprites come through texture replacement as unreadable textures. Readable copies (menu tints the preview).
        public static Texture2D[] ImportedFrames(int archive, int record, int most)
        {
            List<Texture2D> frames = new List<Texture2D>();
            for (int frame = 0; frame < most; frame++)
            {
                Texture2D imported;
                if (!DaggerfallWorkshop.Utility.AssetInjection.TextureReplacement.TryImportTexture(archive, record, frame, out imported) || imported == null)
                    break;

                RenderTexture target = RenderTexture.GetTemporary(imported.width, imported.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                RenderTexture before = RenderTexture.active;
                Graphics.Blit(imported, target);
                RenderTexture.active = target;

                Texture2D copy = new Texture2D(imported.width, imported.height, TextureFormat.ARGB32, false);
                copy.ReadPixels(new Rect(0, 0, imported.width, imported.height), 0, 0);
                copy.Apply(false);
                copy.filterMode = FilterMode.Point;

                RenderTexture.active = before;
                RenderTexture.ReleaseTemporary(target);
                frames.Add(copy);
            }
            return frames.Count > 0 ? frames.ToArray() : null;
        }

        private static void AddListed(MobileTypes type, string name, MobileGender gender, string category)
        {
            int id = (int)type;
            MobileEnemy e;
            if (ExcludedEnemyIds.Contains(id) || !GameObjectHelper.EnemyDict.TryGetValue(id, out e))
                return;

            bool human = e.Affinity == MobileAffinity.Human;
            if (!human)
                AddTo(entries, id, name, MobileGender.Unspecified, 0, e.MaleTexture, false, category);
            else if (gender == MobileGender.Female)
                AddTo(entries, id, name, MobileGender.Female, 2, e.FemaleTexture, true, category);
            else
                AddTo(entries, id, name, MobileGender.Male, 1, e.MaleTexture, true, category);
        }

        private static void AddTo(List<SkinEntry> list, int enemyId, string name, MobileGender gender, int genderCode, int archive, bool human, string category)
        {
            SkinEntry s = new SkinEntry();
            s.Key = enemyId * 4 + genderCode;
            s.Name = name;
            s.Category = category;
            s.EnemyId = enemyId;
            s.Gender = gender;
            s.Archive = archive;
            s.Human = human;

            if (byKey.ContainsKey(s.Key))
                return;

            list.Add(s);
            byKey.Add(s.Key, s);
        }

        // Front-facing first walk frame, for the skin menu
        public static Texture2D GetPreview(SkinEntry skin)
        {
            if (skin == null)
                return null;
            if (skin.Preview != null)
                return skin.Preview;

            DaggerfallUnity dfUnity = DaggerfallUnity.Instance;
            if (dfUnity == null || !dfUnity.IsReady)
                return null;

            string path = Path.Combine(dfUnity.Arena2Path, TextureFile.IndexToFileName(skin.Archive));
            TextureFile textureFile = new TextureFile();
            if (!textureFile.Load(path, FileUsage.UseMemory, true))
            {
                Texture2D[] imported = ImportedFrames(skin.Archive, EnemyBasics.MoveAnims[0].Record, 1);
                skin.Preview = imported != null ? imported[0] : null;
                return skin.Preview;
            }

            int record = EnemyBasics.MoveAnims[0].Record;
            if (record < 0 || record >= textureFile.RecordCount)
                record = 0;

            DFSize sz;
            Color32[] colors = textureFile.GetColor32(record, 0, 0, 0, out sz);

            Texture2D texture = new Texture2D(sz.Width, sz.Height, TextureFormat.ARGB32, false);
            texture.SetPixels32(colors);
            texture.Apply(true);
            texture.filterMode = FilterMode.Point;

            skin.Preview = texture;
            return texture;
        }

        // All front-facing walk frames, for the animated menu preview
        public static Texture2D[] GetPreviewFrames(SkinEntry skin)
        {
            if (skin == null)
                return null;
            if (skin.PreviewFrames != null)
                return skin.PreviewFrames;

            DaggerfallUnity dfUnity = DaggerfallUnity.Instance;
            if (dfUnity == null || !dfUnity.IsReady)
                return null;

            string path = Path.Combine(dfUnity.Arena2Path, TextureFile.IndexToFileName(skin.Archive));
            TextureFile textureFile = new TextureFile();
            if (!textureFile.Load(path, FileUsage.UseMemory, true))
            {
                skin.PreviewFrames = ImportedFrames(skin.Archive, EnemyBasics.MoveAnims[0].Record, 16);
                return skin.PreviewFrames;
            }

            int record = EnemyBasics.MoveAnims[0].Record;
            if (record < 0 || record >= textureFile.RecordCount)
                record = 0;

            int frameCount = Mathf.Max(1, textureFile.GetFrameCount(record));
            Texture2D[] frames = new Texture2D[frameCount];
            for (int frame = 0; frame < frameCount; frame++)
            {
                DFSize sz;
                Color32[] colors = textureFile.GetColor32(record, frame, 0, 0, out sz);

                Texture2D texture = new Texture2D(sz.Width, sz.Height, TextureFormat.ARGB32, false);
                texture.SetPixels32(colors);
                texture.Apply(false);
                texture.filterMode = FilterMode.Point;
                frames[frame] = texture;
            }

            skin.PreviewFrames = frames;
            return frames;
        }

        // ---- crouching ----

        // Five crouch stills: front, front quarter, side, back quarter, back. (Far side = near side flipped.)
        public class CrouchSet
        {
            public readonly Texture2D[] Views = new Texture2D[5];
        }

        // Skins with crouch art and their file names: Resources/CrouchSprites/<name>_crouch_<view>.png.bytes,
        // views f, fr, r, rb, b; same canvas and scale as the standing frames. Quarter views optional: side
        // stands in for front quarter, back for back quarter.
        static readonly Dictionary<int, string> crouchArt = new Dictionary<int, string>
        {
            // Eight human looks, by the man's sprite set
            { LookKey(484, 1), "acrobat_m" },
            { LookKey(484, 2), "acrobat_f" },
            { LookKey(482, 1), "barbarian_m" },
            { LookKey(482, 2), "barbarian_f" },
            { LookKey(476, 1), "battlemage_m" },
            { LookKey(476, 2), "battlemage_f" },
            { LookKey(488, 1), "fighter_heavy_m" },
            { LookKey(488, 2), "fighter_heavy_f" },
            { LookKey(480, 1), "fighter_light_m" },
            { LookKey(480, 2), "fighter_light_f" },
            { LookKey(478, 1), "knight_m" },
            { LookKey(478, 2), "knight_f" },
            { LookKey(490, 1), "thief_m" },             // Rogue
            { LookKey(490, 2), "rogue_f" },
            { LookKey(486, 1), "mage_m" },              // Spellcaster
            { LookKey(486, 2), "mage_f" },

            // Others, by enemy: x4, +1 for a man, 0 for a creature
            { (int)MobileTypes.Knight_CityWatch * 4 + 1, "citywatch" },
            { (int)MobileTypes.DaedraLord * 4, "daedralord" },
        };

        static readonly string[] crouchViews = { "f", "fr", "r", "rb", "b" };
        static readonly Dictionary<int, CrouchSet> crouchSets = new Dictionary<int, CrouchSet>();

        // Crouch pictures for a skin, or null
        public static CrouchSet CrouchFor(SkinEntry skin)
        {
            if (skin == null)
                return null;

            CrouchSet set;
            if (crouchSets.TryGetValue(skin.Key, out set))
                return set;

            string name;
            if (crouchArt.TryGetValue(skin.Key, out name))
            {
                set = new CrouchSet();
                for (int i = 0; i < crouchViews.Length; i++)
                {
                    TextAsset file = Resources.Load<TextAsset>("CrouchSprites/" + name + "_crouch_" + crouchViews[i] + ".png");
                    if (file == null)
                        continue;

                    Texture2D picture = new Texture2D(2, 2, TextureFormat.ARGB32, false);
                    if (!picture.LoadImage(file.bytes))
                        continue;
                    picture.filterMode = FilterMode.Point;
                    picture.wrapMode = TextureWrapMode.Clamp;
                    set.Views[i] = picture;
                }

                // Missing views borrow a neighbour; need at least front and back
                if (set.Views[2] == null)
                    set.Views[2] = set.Views[1] ?? set.Views[3];
                if (set.Views[1] == null)
                    set.Views[1] = set.Views[2];
                if (set.Views[3] == null)
                    set.Views[3] = set.Views[4] ?? set.Views[2];    // behind and to one side: back view
                if (set.Views[0] == null || set.Views[4] == null || set.Views[2] == null)
                {
                    Debug.LogWarning("[CoopSkins] Crouching pictures for " + skin.Name + " are incomplete.");
                    set = null;
                }
            }

            crouchSets[skin.Key] = set;
            return set;
        }

        // ---- persistence: one skin per character name ----

        private static string PrefKey()
        {
            var pe = GameManager.Instance.PlayerEntity;
            return pe != null ? "CoopSkin_" + pe.Name : null;
        }

        public static int LoadSavedSkin()
        {
            string key = PrefKey();
            if (key == null)
                return -1;

            SkinEntry saved = Get(PlayerPrefs.GetInt(key, -1));
            return saved != null ? saved.Key : -1;
        }

        public static byte LoadSavedSize()
        {
            string key = PrefKey();
            if (key == null)
                return SizeMedium;

            int saved = PlayerPrefs.GetInt(key + "_Size", SizeMedium);
            return (saved == SizeBig || saved == SizeSmall) ? (byte)saved : SizeMedium;
        }

        public static byte GetLocalSize()
        {
            PlayerProxySync proxy = LocalProxy();
            return proxy != null ? proxy.SkinSize : SizeMedium;
        }

        // Save the choice for this character and send it to the session
        public static void ApplyLocalSize(byte size)
        {
            string prefKey = PrefKey();
            if (prefKey != null)
            {
                PlayerPrefs.SetInt(prefKey + "_Size", size);
                PlayerPrefs.Save();
            }

            PlayerProxySync proxy = LocalProxy();
            if (proxy != null)
                proxy.RequestSkinSize(size);
        }

        // ---- local player helpers ----

        // Asked every frame by many systems: the component is looked up once per local player object
        static NetworkIdentity localProxyFor;
        static PlayerProxySync localProxy;

        public static PlayerProxySync LocalProxy()
        {
            NetworkIdentity lp = NetworkClient.localPlayer;
            if (lp == null)
                return null;

            if ((object)lp != (object)localProxyFor || localProxy == null)
            {
                localProxyFor = lp;
                localProxy = lp.GetComponent<PlayerProxySync>();
            }
            return localProxy;
        }

        public static int GetLocalSkinKey()
        {
            PlayerProxySync proxy = LocalProxy();
            return proxy != null ? proxy.SkinKey : -1;
        }

        // Save the choice for this character and send it to the session
        public static void ApplyLocalSkin(int key)
        {
            string prefKey = PrefKey();
            if (prefKey != null)
            {
                PlayerPrefs.SetInt(prefKey, key);
                PlayerPrefs.Save();
            }

            PlayerProxySync proxy = LocalProxy();
            if (proxy != null)
                proxy.RequestSkin(key);
        }
    }
}
