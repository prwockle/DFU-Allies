using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Mirror;
using DaggerfallConnect;
using DaggerfallConnect.Save;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Utility;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.Items;
using DaggerfallWorkshop.Game.MagicAndEffects;
using DaggerfallWorkshop.Game.Player;
using DaggerfallWorkshop.Game.Questing;
using DaggerfallWorkshop.Game.Serialization;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;
using DaggerfallWorkshop.Game.Utility;

namespace CoopMod
{
    // Play as familiar: skip character creation and join as a small creature.
    //
    // Still an ordinary player underneath, with a throwaway character reshaped to the creature's level,
    // health, armour, attributes and attack. Flies, never tires; no inventory, character sheet, journal,
    // map or bed. Follows a chosen player and is brought to them whenever they change place (door,
    // dungeon, travel). Never downed: killed = real death (see PlayerProxySync.Downed).
    //
    // Creatures and their abilities: Breeds table below.
    public partial class CoopFamiliar : MonoBehaviour
    {
        public const byte KindNone = 0;
        public const byte KindImp = 1;
        public const byte KindAncestor = 2;
        public const byte KindDragonling = 3;   // retired
        public const byte KindBoar = 4;         // Daggerfall Enemy Expansion creature, only with that mod
                                                // (5 = dog, retired)

        public class Breed
        {
            public byte Kind;
            public string Name;
            public MobileTypes Creature;
            public float Power = 1f;        // scales level, health and damage
            public float Melee = 1f;        // extra damage scale, on top of Power
            public float SpellPower = 1f;   // scales spell effects
            public float SpellCost = 1f;    // scales spell cost, after SpellPower's discount
            public bool Attacks;            // bites / claws like the creature
            public byte[] Spells;           // classic spell ids (null = none)
            public bool Spirit;             // unhurtable, passes walls, ignored by enemies
            public bool Glows;              // keeps carried light
            public bool Walks;              // walks (others fly)
            public byte Size;               // CoopSkins size code
            public float SpriteScale = 1f;  // sprite scale over the body's size
            public float SpriteWidth = 1f;  // extra width scale
            public float EyeLevel;          // where the eyes are, as a fraction of body height (0 = near the top)
            public Color32[] Tints;         // reds, blues, greens, blacks (see CoopSkinTint)
            public DFCareer.Skills Language = DFCareer.Skills.None;    // only tongue spoken (and calmed)
            public string[] Traits;         // menu text

            // Possessed body (CoopFamiliar.Possession): that creature's own numbers over its kind's
            // (0 / null = kind default)
            public bool Hands;              // fights with carried weapons, like human enemies
            public int LevelOverride, HealthOverride, MagickaOverride;
            public int MinDamageOverride, MaxDamageOverride;
            public int MinMetalOverride = -1;
            public sbyte[] ArmorOverride;
            public float FlySpeed;          // m/s in the air
            public int SkinKeyOverride = -1;

            public int SkinKey
            {
                get { return SkinKeyOverride >= 0 ? SkinKeyOverride : (int)Creature * 4; }   // CoopSkins key format
            }

            public MobileEnemy Mobile
            {
                get { return GameObjectHelper.EnemyDict[(int)Creature]; }
            }

            // Creature available? (Some only exist with their mod.)
            public bool Available
            {
                get { return GameObjectHelper.EnemyDict.ContainsKey((int)Creature); }
            }

            public int Level
            {
                get { return LevelOverride > 0 ? LevelOverride : Mathf.Max(1, Mathf.RoundToInt(Mobile.Level * Power)); }
            }

            public int Health
            {
                get { return HealthOverride > 0 ? HealthOverride : Mathf.Max(1, Mathf.RoundToInt(Mobile.MaxHealth * Power)); }
            }

            public int MinDamage
            {
                get { return MinDamageOverride > 0 ? MinDamageOverride : Mathf.Max(1, (int)(Mobile.MinDamage * Power * Melee)); }
            }

            public int MaxDamage
            {
                get
                {
                    if (MaxDamageOverride > 0)
                        return Mathf.Max(MinDamage, MaxDamageOverride);
                    return Mathf.Max(MinDamage, Mathf.RoundToInt(Mobile.MaxDamage * Power * Melee));
                }
            }
        }

        static Color32 Tint(byte r, byte g, byte b, int brightness)
        {
            return CoopSkinTint.WithBrightness(new Color32(r, g, b, 255), brightness);
        }

        public static readonly Breed[] Breeds =
        {
            // Menu order. First = Daggerfall Enemy Expansion's creature with that mod's own level, health,
            // hide and bite (number = its ID there). Offered only with that mod installed.
            new Breed
            {
                Kind = KindBoar,
                Language = DFCareer.Skills.Spriggan,    // animal tongue: Language Skills Overhaul's Animal Taming
                Name = "Boar",
                Creature = (MobileTypes)278,
                Attacks = true,
                Walks = true,
                // Familiar-size body, hide tinted brown. The DEX boar is drawn 3 m square (a 100 px picture at its
                // own 1.2 scale) with the animal filling about 60% of that, so 0.8 of the body factor makes it
                // about a metre tall, at its own proportions (no extra width)
                Size = CoopSkins.SizeFamiliar,
                SpriteScale = 0.8f,
                EyeLevel = 0.55f,           // head carried low: the view sits near the sprite's eyes (~0.75 m), not its back
                Tints = new[] { CoopSkinTint.None, CoopSkinTint.None, CoopSkinTint.None, Tint(130, 80, 45, 55) },
                Traits = new[] { "Play as a boar. Small, but tough.", "", "Attacks with sharp tusks." },
            },

            new Breed
            {
                Kind = KindImp,
                Language = DFCareer.Skills.Impish,
                Name = "Imp",
                Creature = MobileTypes.Imp,
                // Wild imp claws 2-15 and could solo a dungeon. Familiar: 1-6, spells at half strength.
                Melee = 0.4f,
                SpellPower = 0.5f,
                // Half-strength spells end up about half price = free to spam. 3x that ~ 1.5x full spell cost.
                SpellCost = 3f,
                Attacks = true,
                Spells = new byte[] { 0x07, 0x0A, 0x1D, 0x2C },     // as EnemyEntity.ImpSpells
                Size = CoopSkins.SizeFamiliar,
                SpriteScale = 1.5f,         // sprite 1.5x its body
                // Greens tinted red
                Tints = new[] { CoopSkinTint.None, CoopSkinTint.None, Tint(255, 40, 40, 50), CoopSkinTint.None },
                Traits = new[] { "Free-fly as an imp.", "", "Cast simple spells, and attack with your melee blast." },
            },
            new Breed
            {
                Kind = KindAncestor,
                Name = "Ancestor",
                Creature = MobileTypes.Ghost,
                Spirit = true,
                Spells = new byte[0],       // casts, and knows Teleport To Exit only (see LearnSpells)
                Size = CoopSkins.SizeMedium,
                // Own colours a shade darker (white tint on greys only changes brightness)
                Tints = new[] { CoopSkinTint.None, CoopSkinTint.None, CoopSkinTint.None, Tint(255, 255, 255, 35) },
                Traits = new[]
                {
                    "Fly through walls and possess other creatures, assuming their form and gaining their abilities.",
                    "",
                    "press ACTION to possess",
                    "hold ACTION to un-possess",
                },
            },
        };

        // Every skill that can calm an enemy
        static readonly DFCareer.Skills[] Tongues =
        {
            DFCareer.Skills.Etiquette, DFCareer.Skills.Streetwise, DFCareer.Skills.Orcish, DFCareer.Skills.Harpy,
            DFCareer.Skills.Giantish, DFCareer.Skills.Dragonish, DFCareer.Skills.Nymph, DFCareer.Skills.Daedric,
            DFCareer.Skills.Spriggan, DFCareer.Skills.Centaurian, DFCareer.Skills.Impish,
        };

        // Familiar calms only its own kind
        static bool MayPacify(PlayerEntity player, DFCareer.Skills languageSkill)
        {
            return Current == null || (Current.Language != DFCareer.Skills.None && languageSkill == Current.Language);
        }

        public static Breed Get(byte kind)
        {
            foreach (Breed breed in Breeds)
            {
                if (breed.Kind == kind)
                    return breed;
            }
            return null;
        }

        public static CoopFamiliar Instance;

        // Local player's breed, null for an ordinary player
        public static Breed Current { get; private set; }

        public static bool Active
        {
            get { return Current != null; }
        }

        // Local player is a familiar without light
        public static bool Lightless
        {
            get { return Current != null && !Current.Glows; }
        }

        public const float RespawnSeconds = 60f;    // struck down: seconds until it returns
        const float flySpeed = 8f;                  // m/s, about a running player
        const float standardFlySpeed = 4f;          // LevitateMotor default, restored on exit
        const float regenSeconds = 5f;              // regen: 1 health per this many seconds (no other healing)
        const int magickaPerSecond = 1;
        const float attackInterval = 2f;            // minimum between attacks
        const float attackWindup = 0.25f;           // click to hit; view zooms in meanwhile
        const float attackRecover = 0.5f;           // zoom back out
        const float attackZoom = 0.21f;             // FOV removed by the zoom (95 -> 75)
        const float fallbackReach = 2.25f;

        static readonly HashSet<string> blockedMessages = new HashSet<string>
        {
            DaggerfallUIMessages.dfuiOpenInventoryWindow,
            DaggerfallUIMessages.dfuiOpenCharacterSheetWindow,
            DaggerfallUIMessages.dfuiOpenQuestJournalWindow,
            DaggerfallUIMessages.dfuiOpenNotebookWindow,
            DaggerfallUIMessages.dfuiOpenSpellBookWindow,
            DaggerfallUIMessages.dfuiOpenUseMagicItemWindow,
            DaggerfallUIMessages.dfuiOpenTravelMapWindow,
            DaggerfallUIMessages.dfuiOpenRestWindow,
            DaggerfallUIMessages.dfuiOpenTransportWindow,
            DaggerfallUIMessages.dfuiOpenPlayerHistoryWindow,
        };

        // Windows opened outside the messages above (talk, shops, save screen)
        static readonly HashSet<string> blockedWindows = new HashSet<string>
        {
            "DaggerfallInventoryWindow",
            "DaggerfallCharacterSheetWindow",
            "DaggerfallQuestJournalWindow",
            "DaggerfallSpellBookWindow",
            "DaggerfallUseMagicItemWindow",
            "DaggerfallTravelMapWindow",
            "DaggerfallRestWindow",
            "DaggerfallTransportWindow",
            "DaggerfallTalkWindow",
            "DaggerfallTradeWindow",
            "DaggerfallMerchantServicePopupWindow",
            "DaggerfallMerchantRepairPopupWindow",
            "DaggerfallGuildServicePopupWindow",
            "DaggerfallWitchesCovenPopupWindow",
            "DaggerfallQuestOfferWindow",
            "DaggerfallTavernWindow",
            "DaggerfallBankingWindow",
            "DaggerfallUnitySaveGameWindow",
            "SkinSelectWindow",
            "PlayerPaperDollWindow",
        };

        // Blocked window, or another mod's subclass of one (looting/inventory mods rename the stock window)
        static bool IsBlockedWindow(IUserInterfaceWindow window)
        {
            for (Type type = window.GetType(); type != null && type != typeof(object); type = type.BaseType)
            {
                if (blockedWindows.Contains(type.Name))
                {
                    // An Ancestor following no one may travel
                    if (type.Name == "DaggerfallTravelMapWindow" && MayTravel)
                        return false;
                    return true;
                }
            }
            return false;
        }

        // What the player is called in messages and menus: the Ancestor, floating or in a borrowed body, is a ghost
        public static string Word
        {
            get { return Active && (Current.Spirit || Possessing) ? "ghost" : "familiar"; }
        }

        // FastTravel: an Ancestor's journey takes no time and costs nothing
        public static bool TravelsFree
        {
            get { return Current != null && Current.Spirit; }
        }

        // Ancestor (spirit) with no one to follow: free to use the map and fast travel, without cost or time
        public static bool MayTravel
        {
            get { return Current != null && Current.Spirit && Instance != null && Instance.followNetId == 0; }
        }

        Breed startingAs;           // title screen choice made, game not started yet
        StartGameBehaviour.PlayerStartingEquipment usualEquipment;
        StartGameBehaviour.PlayerStartingSpells usualSpells;

        uint followNetId;           // followed player (0 = none)
        bool asking;                // waiting for that player's position
        bool askedByChoice;         // ...requested by this player, not from falling behind
        float askingUntil;
        bool travelling;
        float nextFollowCheck;
        float nextTick;
        float nextRegen;
        float nextRefusal;

        float nextAttack;
        float attackStarted = -1f;  // zoom start
        bool blowPending;

        public static void EnsureExists()
        {
            if (Instance != null)
                return;

            GameObject go = new GameObject("CoopFamiliar");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<CoopFamiliar>();
        }

        void Awake()
        {
            StartGameBehaviour.OnStartGame += OnStartGame;
            SaveLoadManager.OnLoad += OnGameLoaded;

            // No hands: no climbing; paperdoll shows the creature
            PlayerMotor.CoopNoClimbing = () => Active;
            PlayerHeightChanger.CoopNoCrouching = () => Active;
            DaggerfallWorkshop.Game.Formulas.FormulaHelper.CoopMayPacify = MayPacify;
            PaperDollRenderer.CoopPaperDollFigure = () => Active ? Portrait(Current.Kind) : null;
        }

        void OnDestroy()
        {
            StartGameBehaviour.OnStartGame -= OnStartGame;
            SaveLoadManager.OnLoad -= OnGameLoaded;

            if (Instance == this)
                Instance = null;
        }

        // ------------------------------------------------------------------
        // Becoming a familiar
        // ------------------------------------------------------------------

        // Title screen choice. Starts a new game like finishing character creation, with a generated character
        // of the player's naming (blank = the kind's own name).
        public static void Begin(byte kind, string name)
        {
            EnsureExists();

            Breed breed = Get(kind);
            StartGameBehaviour startGame = GameManager.Instance.StartGameBehaviour;
            if (breed == null || !breed.Available || startGame == null || Instance.startingAs != null)
                return;

            // Stock creature: career from the monster list; mod creature: the mod's career
            int creatureId = breed.Mobile.ID;
            DFCareer career = Enum.IsDefined(typeof(MonsterCareers), creatureId)
                ? DaggerfallEntity.GetMonsterCareerTemplate((MonsterCareers)creatureId)
                : DaggerfallEntity.GetCustomCareerTemplate(creatureId);
            if (career == null)
            {
                Debug.LogWarning("[CoopFamiliar] No career found for " + breed.Name + ".");
                return;
            }

            // Nothing equippable. (Copy: a mod's career is shared with its wild creatures.)
            career = (DFCareer)typeof(object).GetMethod("MemberwiseClone",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(career, null);
            career.ForbiddenArmors = DFCareer.ArmorFlags.Leather | DFCareer.ArmorFlags.Chain | DFCareer.ArmorFlags.Plate;
            career.ForbiddenShields = DFCareer.ShieldFlags.Buckler | DFCareer.ShieldFlags.RoundShield
                | DFCareer.ShieldFlags.KiteShield | DFCareer.ShieldFlags.TowerShield;
            career.ForbiddenMaterials = (DFCareer.MaterialFlags)0x3ff;
            career.ForbiddenProficiencies = DFCareer.ProficiencyFlags.ShortBlades | DFCareer.ProficiencyFlags.LongBlades
                | DFCareer.ProficiencyFlags.Axes | DFCareer.ProficiencyFlags.BluntWeapons | DFCareer.ProficiencyFlags.MissileWeapons;
            career.ExpertProficiencies = 0;

            CharacterDocument character = new CharacterDocument();
            name = (name ?? "").Trim();
            character.name = name.Length > 0 ? name : breed.Name;
            character.career = career;
            character.workingStats.SetPermanentFromCareer(career);
            character.startingStats.SetPermanentFromCareer(career);

            // Monster skills = level, flat across all skills
            short skill = (short)Mathf.Min(100, breed.Level * 5 + 30);
            for (int i = 0; i < DaggerfallSkills.Count; i++)
            {
                character.workingSkills.SetPermanentSkillValue(i, skill);
                character.startingSkills.SetPermanentSkillValue(i, skill);
            }

            // Own kind's tongue only, maxed: calms its own kind, nobody else (see MayPacify). Personality zeroed
            // too - Language Skills Overhaul adds a tenth of it to every attempt.
            foreach (DFCareer.Skills tongue in Tongues)
            {
                short value = (short)(tongue == breed.Language ? 100 : 0);
                character.workingSkills.SetPermanentSkillValue(tongue, value);
                character.startingSkills.SetPermanentSkillValue(tongue, value);
            }
            character.workingStats.SetPermanentStatValue(DFCareer.Stats.Personality, 9);
            character.startingStats.SetPermanentStatValue(DFCareer.Stats.Personality, 9);

            // No starting gear, gold or spells
            Instance.usualEquipment = startGame.AssignStartingEquipment;
            Instance.usualSpells = startGame.AssignStartingSpells;
            startGame.AssignStartingEquipment = (playerEntity, document) => { };
            startGame.AssignStartingSpells = (playerEntity, document) => { };

            Instance.startingAs = breed;
            startGame.CharacterDocument = character;
            startGame.StartMethod = StartGameBehaviour.StartMethods.NewCharacter;
        }

        void OnStartGame(object sender, EventArgs e)
        {
            StartGameBehaviour startGame = sender as StartGameBehaviour;
            Breed breed = startingAs;
            startingAs = null;

            if (breed != null && startGame != null)
            {
                startGame.AssignStartingEquipment = usualEquipment;
                startGame.AssignStartingSpells = usualSpells;
            }

            // Any other start (save, normal character) = ordinary player
            bool mine = breed != null && startGame != null && startGame.LastStartMethod == StartGameBehaviour.StartMethods.NewCharacter;
            SetBreed(mine ? breed : null);
            if (mine)
                Shape(true);
        }

        void OnGameLoaded(SaveData_v1 saveData)
        {
            SetBreed(null);
        }

        void SetBreed(Breed breed)
        {
            if (Current == breed)
                return;

            Breed was = Current;
            Current = breed;
            ForgetBody();
            followNetId = 0;
            asking = false;
            travelling = false;
            blowPending = false;
            savedSpot = null;
            EndZoom();
            Debug.Log("[CoopFamiliar] " + (breed != null ? "Playing as a familiar: " + breed.Name + "." : "No longer a familiar."));

            // The ancestor's god mode, no-clip and flight must not carry over into the next start (EXIT, then
            // another kind): any kind that isn't a spirit starts without them
            if ((was != null && was.Spirit) || (breed != null && !breed.Spirit))
                SetSpirit(false);

            if (breed != null)
            {
                // Walkers (the boar) start on the ground at the usual speed; fliers and spirits are set flying by Update
                LevitateMotor flier = Levitation();
                if (flier != null && breed.Walks && !breed.Spirit)
                {
                    flier.IsLevitating = false;
                    flier.LevitateMoveSpeed = standardFlySpeed;
                }
                return;
            }

            // Back to ordinary player: grounded, own looks
            LevitateMotor levitate = Levitation();
            if (levitate != null)
            {
                levitate.IsLevitating = false;
                levitate.LevitateMoveSpeed = standardFlySpeed;
            }

            // The player object outlives the familiar: its height and eye level go back here (there is no proxy
            // to do it when the next character starts outside a session, so they stayed crouched to others)
            SetHeight(1f);
            PlayerHeightChanger heightChanger = GameManager.Instance.PlayerObject.GetComponent<PlayerHeightChanger>();
            if (heightChanger != null)
                heightChanger.CoopSetEyeLevel(0f);

            PlayerProxySync proxy = CoopSkins.LocalProxy();
            if (proxy != null)
            {
                proxy.RequestFamiliarKind(KindNone);
                proxy.RequestSkin(CoopSkins.LoadSavedSkin());
                proxy.RequestSkinSize(CoopSkins.LoadSavedSize());
                proxy.RequestSkinTints(CoopSkinTint.LoadSaved());
            }
        }

        // Creature's level, health and armour over the throwaway character
        void Shape(bool fresh)
        {
            Breed breed = Current;
            PlayerEntity me = GameManager.Instance.PlayerEntity;
            MobileEnemy mobile = breed.Mobile;

            me.Level = breed.Level;
            me.MaxHealth = breed.Health;
            me.MinMetalToHit = breed.MinMetalOverride >= 0 ? (WeaponMaterialTypes)breed.MinMetalOverride : mobile.MinMetalToHit;
            for (int i = 0; i < me.ArmorValues.Length; i++)
            {
                me.ArmorValues[i] = breed.ArmorOverride != null && i < breed.ArmorOverride.Length
                    ? breed.ArmorOverride[i]
                    : (sbyte)(mobile.ArmorValue * 5);
            }

            // Monster-style spell points; for a player this goes through the career
            if (breed.Spells != null && me.Career != null)
            {
                int wanted = breed.MagickaOverride > 0 ? breed.MagickaOverride : 10 * breed.Level + 100;
                me.Career.SpellPointMultiplierValue = wanted / (float)Mathf.Max(1, me.Stats.LiveIntelligence) + 0.001f;
            }

            if (!fresh)
                return;

            me.CurrentHealth = me.MaxHealth;
            me.Items.Clear();
            me.WagonItems.Clear();
            me.OtherItems.Clear();
            me.GoldPieces = 0;

            if (breed.Spells != null)
                LearnSpells(breed, me);

            // No quests or jobs
            foreach (ulong uid in QuestMachine.Instance.GetAllQuests())
                QuestMachine.Instance.RemoveQuest(uid);
        }

        // As EnemyEntity.SetEnemySpells
        static void LearnSpells(Breed breed, PlayerEntity me)
        {
            me.Skills.SetPermanentSkillValue(DFCareer.Skills.Destruction, 80);
            me.Skills.SetPermanentSkillValue(DFCareer.Skills.Restoration, 80);
            me.Skills.SetPermanentSkillValue(DFCareer.Skills.Illusion, 80);
            me.Skills.SetPermanentSkillValue(DFCareer.Skills.Alteration, 80);
            me.Skills.SetPermanentSkillValue(DFCareer.Skills.Thaumaturgy, 80);
            me.Skills.SetPermanentSkillValue(DFCareer.Skills.Mysticism, 80);

            // DFU requires the spellbook to cast, even though the pack can't be opened
            me.Items.AddItem(ItemBuilder.CreateItem(ItemGroups.MiscItems, (int)MiscItems.Spellbook));

            foreach (byte spellId in breed.Spells)
            {
                SpellRecord.SpellRecordData spellData;
                GameManager.Instance.EntityEffectBroker.GetClassicSpellRecord(spellId, out spellData);
                if (spellData.index == -1)
                    continue;

                EffectBundleSettings bundle;
                if (!GameManager.Instance.EntityEffectBroker.ClassicSpellRecordDataToEffectBundleSettings(spellData, BundleTypes.Spell, out bundle))
                    continue;

                if (breed.SpellPower != 1f && bundle.Effects != null)
                {
                    for (int i = 0; i < bundle.Effects.Length; i++)
                        bundle.Effects[i].Settings = Weaken(bundle.Effects[i].Settings, breed.SpellPower);
                }

                me.AddSpell(bundle);
            }

            // The Ancestor's own: the way out of a dungeon
            if (breed.Kind == KindAncestor)
                me.AddSpell(CoopSpells.TeleportToExitSpell());

            me.CurrentMagicka = me.MaxMagicka;
        }

        // Spell effect scaled down: lower magnitude; effects without magnitude get shorter duration and lower chance
        static EffectSettings Weaken(EffectSettings settings, float power)
        {
            bool hasMagnitude = settings.MagnitudeBaseMax > 0 || settings.MagnitudePlusMax > 0;
            if (hasMagnitude)
            {
                settings.MagnitudeBaseMin = Scaled(settings.MagnitudeBaseMin, power);
                settings.MagnitudeBaseMax = Scaled(settings.MagnitudeBaseMax, power);
                settings.MagnitudePlusMin = Scaled(settings.MagnitudePlusMin, power);
                settings.MagnitudePlusMax = Scaled(settings.MagnitudePlusMax, power);
            }
            else
            {
                settings.DurationBase = Scaled(settings.DurationBase, power);
                settings.DurationPlus = Scaled(settings.DurationPlus, power);
                settings.ChanceBase = Scaled(settings.ChanceBase, power);
                settings.ChancePlus = Scaled(settings.ChancePlus, power);
            }
            return settings;
        }

        static int Scaled(int value, float power)
        {
            return value <= 0 ? value : Mathf.Max(1, Mathf.RoundToInt(value * power));
        }

        // tgm, tcl and notarget, as the console does them
        static void SetSpirit(bool on)
        {
            if (!GameManager.HasInstance || GameManager.Instance.PlayerEntity == null)
                return;

            PlayerEntity me = GameManager.Instance.PlayerEntity;
            me.GodMode = on;
            me.NoClipMode = on;
            me.NoTargetMode = on;

            // God mode doesn't stop drowning (the breath running out sets health to zero outright)
            me.IsWaterBreathing = on;

            CharacterController controller = GameManager.Instance.PlayerController;
            int layer = LayerMask.NameToLayer(on ? "NoclipLayer" : "Player");
            if (controller != null && layer >= 0 && controller.gameObject.layer != layer)
                controller.gameObject.layer = layer;
        }

        // ------------------------------------------------------------------
        // Hooks for the rest of the game
        // ------------------------------------------------------------------

        // DaggerfallUI: drop this "open window" message?
        public static bool BlocksMessage(string message)
        {
            if (!Active || string.IsNullOrEmpty(message) || !blockedMessages.Contains(message))
                return false;

            // Only book a caster may open
            if (Current.Spells != null && message == DaggerfallUIMessages.dfuiOpenSpellBookWindow)
                return false;
            if (message == DaggerfallUIMessages.dfuiOpenTravelMapWindow && MayTravel)
                return false;

            if (Instance != null)
                Instance.Refuse();
            return true;
        }

        // FormulaHelper: spell cost for this familiar, from DFU's figure
        public static int SpellPointCost(int cost)
        {
            Breed breed = Current;
            return breed != null ? Mathf.Max(cost, Mathf.RoundToInt(cost * breed.SpellCost)) : cost;
        }

        // FormulaHelper: damage of one blow
        public static int RollDamage()
        {
            Breed breed = Current;
            return breed != null ? UnityEngine.Random.Range(breed.MinDamage, breed.MaxDamage + 1) : 1;
        }

        // Menu / status box picture: front view, familiar colours
        static readonly Dictionary<byte, Texture2D> portraits = new Dictionary<byte, Texture2D>();

        public static Texture2D Portrait(byte kind)
        {
            // Possessing: still the ghost's face
            if (kind == KindPossessed)
                kind = KindAncestor;

            Texture2D portrait;
            if (portraits.TryGetValue(kind, out portrait) && portrait != null)
                return portrait;

            Breed breed = Get(kind);
            Texture2D plain = breed != null ? CoopSkins.GetPreview(CoopSkins.Get(breed.SkinKey)) : null;
            if (plain == null)
                return null;

            try
            {
                portrait = new Texture2D(plain.width, plain.height, TextureFormat.ARGB32, false);
                portrait.filterMode = FilterMode.Point;
                portrait.SetPixels32(CoopSkinTint.TintPixels(plain.GetPixels32(), breed.Tints));
                portrait.Apply(false);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[CoopFamiliar] Could not colour the " + breed.Name + "'s portrait: " + e.Message);
                portrait = plain;
            }

            portraits[kind] = portrait;
            return portrait;
        }

        // Front view walking, in the familiar's colours, for the title screen cards (null = no frames)
        static readonly Dictionary<byte, Texture2D[]> portraitFrames = new Dictionary<byte, Texture2D[]>();

        public static Texture2D[] PortraitFrames(byte kind)
        {
            if (kind == KindPossessed)
                kind = KindAncestor;

            Texture2D[] frames;
            if (portraitFrames.TryGetValue(kind, out frames) && frames != null && frames.Length > 0 && frames[0] != null)
                return frames;

            Breed breed = Get(kind);
            Texture2D[] plain = breed != null ? CoopSkins.GetPreviewFrames(CoopSkins.Get(breed.SkinKey)) : null;
            if (plain == null || plain.Length == 0)
                return null;

            frames = new Texture2D[plain.Length];
            for (int i = 0; i < plain.Length; i++)
            {
                try
                {
                    Texture2D tinted = new Texture2D(plain[i].width, plain[i].height, TextureFormat.ARGB32, false);
                    tinted.filterMode = FilterMode.Point;
                    tinted.SetPixels32(CoopSkinTint.TintPixels(plain[i].GetPixels32(), breed.Tints));
                    tinted.Apply(false);
                    frames[i] = tinted;
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[CoopFamiliar] Could not colour a walking frame of the " + breed.Name + ": " + e.Message);
                    frames[i] = plain[i];
                }
            }

            portraitFrames[kind] = frames;
            return frames;
        }

        void Refuse()
        {
            if (Time.unscaledTime < nextRefusal)
                return;
            nextRefusal = Time.unscaledTime + 2f;
            DaggerfallUI.AddHUDText("A " + Word + " has no use for that.");
        }

        static LevitateMotor Levitation()
        {
            if (!GameManager.HasInstance || GameManager.Instance.PlayerMotor == null)
                return null;
            return GameManager.Instance.PlayerMotor.GetComponent<LevitateMotor>();
        }

        static bool AtHud()
        {
            IUserInterfaceWindow top = DaggerfallUI.UIManager.TopWindow;
            return top == null || top is DaggerfallHUD;
        }

        // ------------------------------------------------------------------
        // Being a familiar
        // ------------------------------------------------------------------

        void LateUpdate()
        {
            CoopMods.LateTick();
        }

        void Update()
        {
            CoopMods.Tick();
            UpdateNightVision();

            if (!Active || !GameManager.HasInstance || GameManager.Instance.PlayerEntity == null)
                return;
            if (!SaveLoadManager.HasInstance || SaveLoadManager.Instance.LoadInProgress)
                return;

            Breed breed = Current;

            // Anything opened outside DaggerfallUI's messages
            IUserInterfaceWindow top = DaggerfallUI.UIManager.TopWindow;
            if (top != null && IsBlockedWindow(top)
                && !(breed.Spells != null && top is DaggerfallSpellBookWindow))
            {
                DaggerfallUI.UIManager.PopWindow();
                Refuse();
            }

            // Possess / leave / body death (CoopFamiliar.Possession) changes what this player is: rest waits a frame.
            if (UpdatePossession(breed))
                return;

            // Always flying; struck down = hovers in place. (Downed only stops legs, which a familiar doesn't use.)
            PlayerProxySync mine = CoopSkins.LocalProxy();
            if (mine != null)
                mine.ReportFollowing(followNetId);
            bool struckDown = !breed.Spirit
                && ((mine != null && mine.IsDowned) || GameManager.Instance.PlayerEntity.CurrentHealth <= 0);

            LevitateMotor levitate = Levitation();
            if (levitate != null && !breed.Walks)
            {
                if (!levitate.IsLevitating)
                    levitate.IsLevitating = true;
                levitate.LevitateMoveSpeed = struckDown ? 0f : breed.FlySpeed > 0f ? breed.FlySpeed : flySpeed;
            }
            else if (levitate != null && breed.Walks && levitate.IsLevitating && Possessing)
            {
                levitate.IsLevitating = false;
            }

            if (breed.Spirit)
                SetSpirit(true);

            UpdateAttack(breed);

            if (Time.unscaledTime < nextTick)
                return;
            nextTick = Time.unscaledTime + 1f;

            Shape(false);
            LookAfterBody(breed);
            WearSkin(breed);
            KeepUp();
        }

        // No torch, but a faint self-only light. Flagged like First-Person Lighting's own light so light sensing
        // (that mod's, and the dungeon humans' - see CoopDungeonHumans) ignores it.
        const float nightVisionRange = 9f;
        const float nightVisionIntensity = 0.6f;
        static readonly Color nightVisionColour = new Color(0.75f, 0.8f, 0.9f);
        Light nightVision;

        void UpdateNightVision()
        {
            Camera camera = GameManager.HasInstance ? GameManager.Instance.MainCamera : null;
            bool wanted = Active && camera != null;
            if (!wanted)
            {
                if (nightVision != null && nightVision.enabled)
                    nightVision.enabled = false;
                return;
            }

            if (nightVision == null || nightVision.transform.parent != camera.transform)
            {
                if (nightVision != null)
                    Destroy(nightVision.gameObject);
                GameObject go = new GameObject("FamiliarNightVision");
                go.transform.SetParent(camera.transform, false);
                nightVision = go.AddComponent<Light>();
                nightVision.type = LightType.Point;
                nightVision.shadows = LightShadows.None;
                nightVision.hideFlags = HideFlags.HideInInspector;
                nightVision.range = nightVisionRange;
                nightVision.intensity = nightVisionIntensity;
                nightVision.color = nightVisionColour;
            }
            if (!nightVision.enabled)
                nightVision.enabled = true;
        }

        // No bed/potions/temples: never tires, immune to disease and poison, slow regen
        void LookAfterBody(Breed breed)
        {
            PlayerEntity me = GameManager.Instance.PlayerEntity;
            me.CurrentFatigue = me.MaxFatigue;

            var effects = GameManager.Instance.PlayerEffectManager;
            if (effects != null)
            {
                effects.CureAllDiseases();
                effects.CureAllPoisons();
            }

            PlayerProxySync proxy = CoopSkins.LocalProxy();
            bool down = proxy != null && proxy.IsDowned;
            if (down || GameManager.IsGamePaused || me.CurrentHealth <= 0)
                return;

            // Possessed body heals no faster than in the wild
            if (!Possessing && me.CurrentHealth < me.MaxHealth && Time.unscaledTime >= nextRegen)
            {
                nextRegen = Time.unscaledTime + regenSeconds;
                me.CurrentHealth = me.CurrentHealth + 1;
            }

            if (breed.Spells != null && me.CurrentMagicka < me.MaxMagicka)
                me.CurrentMagicka = Mathf.Min(me.MaxMagicka, me.CurrentMagicka + magickaPerSecond);
        }

        // Creature sprite, size and colours, overriding the player's own skin choices
        void WearSkin(Breed breed)
        {
            PlayerProxySync proxy = CoopSkins.LocalProxy();
            if (proxy == null)
                return;

            if (proxy.FamiliarKind != breed.Kind)
                proxy.RequestFamiliarKind(breed.Kind);
            if (proxy.SkinKey != breed.SkinKey)
                proxy.RequestSkin(breed.SkinKey);
            if (proxy.SkinSize != breed.Size)
                proxy.RequestSkinSize(breed.Size);

            // The colours chosen in the appearance window, if any (a possessed body keeps its own)
            Color32[] wanted = breed.Kind == KindPossessed ? breed.Tints : CoopSkinTint.LoadFamiliar(breed.Kind, breed.Tints);
            Color32[] worn = proxy.SkinTints;
            for (int i = 0; i < CoopSkinTint.FieldCount; i++)
            {
                if (!worn[i].Equals(wanted[i]))
                {
                    proxy.RequestSkinTints(wanted);
                    break;
                }
            }
        }

        // ------------------------------------------------------------------
        // Attacking
        // ------------------------------------------------------------------

        // DFU weapon handling is off for familiars (see WeaponManager.Update). Attack = creature cry, view
        // lunges in, blow lands at the lunge's peak.
        void UpdateAttack(Breed breed)
        {
            Camera cam = GameManager.Instance.MainCamera;
            if (cam == null)
                return;

            if (attackStarted >= 0f)
            {
                float elapsed = Time.time - attackStarted;

                if (blowPending && elapsed >= attackWindup)
                {
                    blowPending = false;
                    LandBlow(cam);
                }

                if (elapsed >= attackWindup + attackRecover)
                {
                    EndZoom();
                }
                else
                {
                    // Speeds up into the hit (sharp peak = the blow), springs back, then settles
                    float lunge = elapsed < attackWindup
                        ? elapsed / attackWindup
                        : 1f - (elapsed - attackWindup) / attackRecover;
                    cam.fieldOfView = DaggerfallUnity.Settings.FieldOfView * (1f - attackZoom * lunge * lunge);
                }
            }

            if (!breed.Attacks || Time.time < nextAttack || GameManager.IsGamePaused || !AtHud())
                return;
            if (!InputManager.Instance.HasAction(InputManager.Actions.SwingWeapon))
                return;

            // Not while downed, casting, or clicking the large HUD
            PlayerProxySync proxy = CoopSkins.LocalProxy();
            if (proxy != null && proxy.IsDowned)
                return;
            if (GameManager.Instance.PlayerEffectManager != null && GameManager.Instance.PlayerEffectManager.HasReadySpell)
                return;
            if (GameManager.Instance.PlayerSpellCasting != null && GameManager.Instance.PlayerSpellCasting.IsPlayingAnim)
                return;
            if (GameManager.Instance.PlayerMouseLook.cursorActive && DaggerfallUI.Instance.DaggerfallHUD != null
                && DaggerfallUI.Instance.DaggerfallHUD.LargeHUD.ActiveMouseOverLargeHUD)
                return;

            nextAttack = Time.time + attackInterval;
            attackStarted = Time.time;
            blowPending = true;

            // Others hear it; their copy of this creature plays the strike
            GameObject player = GameManager.Instance.PlayerObject;
            DaggerfallAudioSource source = player != null ? player.GetComponentInChildren<DaggerfallAudioSource>() : null;
            if (source != null)
                source.PlayOneShot((SoundClips)breed.Mobile.AttackSound, 0f, 1f);
            if (proxy != null)
                proxy.ShowAttack();
        }

        void EndZoom()
        {
            if (attackStarted < 0f)
                return;
            attackStarted = -1f;

            Camera cam = GameManager.HasInstance ? GameManager.Instance.MainCamera : null;
            if (cam != null)
                cam.fieldOfView = DaggerfallUnity.Settings.FieldOfView;
        }

        // Hits whatever is in front, like a bare-handed strike (FormulaHelper swaps in creature damage)
        static void LandBlow(Camera cam)
        {
            WeaponManager weapons = GameManager.Instance.WeaponManager;
            if (weapons == null)
                return;

            int mask = Physics.DefaultRaycastLayers;
            foreach (string layerName in new[] { "Player", "Automap", "NoclipLayer" })
            {
                int layer = LayerMask.NameToLayer(layerName);
                if (layer >= 0)
                    mask &= ~(1 << layer);
            }

            float reach = weapons.ScreenWeapon != null && weapons.ScreenWeapon.Reach > 0f ? weapons.ScreenWeapon.Reach : fallbackReach;
            RaycastHit hit;
            Ray ray = new Ray(cam.transform.position, CoopAim.Forward(cam));
            if (Physics.SphereCast(ray, weapons.SphereCastRadius, out hit, reach, mask, QueryTriggerInteraction.Ignore))
            {
                // Doors and levers first, as for anyone's bare-handed strike: a familiar can bash its way through
                if (!weapons.WeaponEnvDamage(null, hit))
                    weapons.WeaponDamage(null, false, false, hit.transform, hit.point, CoopAim.Forward(cam));
            }
        }

        // ------------------------------------------------------------------
        // Following a player
        // ------------------------------------------------------------------

        public PlayerProxySync Followed
        {
            get
            {
                if (followNetId == 0)
                    return null;

                Transform found = PlayerProxySync.TransformOf(followNetId);
                return found != null ? found.GetComponent<PlayerProxySync>() : null;
            }
        }

        // Pick the followed player. goNow = teleport to them immediately.
        public void Follow(PlayerProxySync player, bool goNow)
        {
            if (!Active || player == null || player.isLocalPlayer)
                return;

            followNetId = player.netId;
            DaggerfallUI.AddHUDText("You are following " + NameOf(player) + ".");

            if (goNow)
                Ask(player, true);
            else
                nextFollowCheck = 0f;
        }

        // Struck-down wait over: return at full health next to the followed player.
        public void Recover()
        {
            PlayerEntity me = GameManager.Instance.PlayerEntity;
            me.CurrentHealth = me.MaxHealth;
            DaggerfallUI.AddHUDText("You return.");

            PlayerProxySync player = Followed;
            if (player != null)
                Ask(player, true);
        }

        static string NameOf(PlayerProxySync player)
        {
            return string.IsNullOrEmpty(player.StatusName) ? "another player" : player.StatusName;
        }

        // ---- Esc menu (FamiliarMenuWindow) ----

        // Name of the followed player, null if none (or gone)
        public static string FollowedName
        {
            get
            {
                PlayerProxySync player = Instance != null ? Instance.Followed : null;
                return player != null ? NameOf(player) : null;
            }
        }

        public static void ClearFollow()
        {
            if (Instance == null || Instance.followNetId == 0)
                return;
            Instance.followNetId = 0;
            Instance.asking = false;
            DaggerfallUI.AddHUDText("You follow no one.");
        }

        public static void WarpToFollowed()
        {
            PlayerProxySync player = Instance != null ? Instance.Followed : null;
            if (player == null)
            {
                DaggerfallUI.AddHUDText("You are following no one.");
                return;
            }
            Instance.Ask(player, true);
        }

        // Tether: how far from the followed player before being brought back. Kept between sessions.
        const string tetherPref = "CoopFamiliarTether";
        public const int TetherClose = 0, TetherFar = 1, TetherNone = 2;

        public static int TetherMode
        {
            get { return Mathf.Clamp(PlayerPrefs.GetInt(tetherPref, TetherNone), 0, 2); }
            set { PlayerPrefs.SetInt(tetherPref, Mathf.Clamp(value, 0, 2)); }
        }

        static float TetherMeters
        {
            get { return TetherMode == TetherClose ? 10f : TetherMode == TetherFar ? 50f : 0f; }
        }

        // Once a second: is the followed player somewhere else?
        void KeepUp()
        {
            if (asking && Time.unscaledTime > askingUntil)
                asking = false;

            if (followNetId == 0 || asking || travelling || Time.unscaledTime < nextFollowCheck)
                return;

            PlayerProxySync player = Followed;
            if (player == null)
            {
                followNetId = 0;
                DaggerfallUI.AddHUDText("The player you were following has left. Activate another to follow them.");
                return;
            }

            PlayerProxySync mine = CoopSkins.LocalProxy();
            if (mine == null || mine.IsDowned)
                return;

            // Empty key = player not in the world (Purgatory or mid-transition)
            string theirs = player.WhereKey;
            if (theirs == "")
                return;

            if (!Elsewhere(CoopEnemySync.ComputeAreaKey(), theirs))
            {
                // Same place, but strayed past the tether: back to them
                float limit = TetherMeters;
                if (limit > 0f && GameManager.Instance.PlayerObject != null
                    && Vector3.Distance(GameManager.Instance.PlayerObject.transform.position, player.transform.position) > limit)
                {
                    Ask(player, true);
                }
                return;
            }

            Ask(player, false);
        }

        // Different dungeon/building, indoors vs outdoors, or outdoors and too far to walk
        static bool Elsewhere(string mine, string theirs)
        {
            return !CoopEnemySync.SameArea(mine, theirs);
        }

        void Ask(PlayerProxySync player, bool byChoice)
        {
            NetworkIdentity me = NetworkClient.localPlayer;
            if (me == null || travelling)
                return;

            asking = true;
            askedByChoice = byChoice;
            askingUntil = Time.unscaledTime + 6f;
            player.CmdAskWhereabouts(me.netId);
        }

        // ------------------------------------------------------------------
        // Co-op save/load: a familiar keeps no save file, only where it was at the last co-op save
        // (in memory: gone when the game closes)
        // ------------------------------------------------------------------

        static string savedSpot;        // position, as sent between players
        static string savedSpotKey;     // area key

        // This player's own position in save-game format, with what's needed to rebuild a building
        public static PlayerPositionData_v1 DescribePosition()
        {
            SerializablePlayer player = GameManager.Instance.PlayerObject.GetComponent<SerializablePlayer>();
            PlayerEnterExit enterExit = GameManager.Instance.PlayerEnterExit;

            PlayerPositionData_v1 position = player.GetPlayerPositionData();
            if (enterExit.IsPlayerInsideBuilding)
            {
                position.exteriorDoors = enterExit.ExteriorDoors;
                position.buildingDiscoveryData = enterExit.BuildingDiscoveryData;
            }
            return position;
        }

        public static void RememberSpot()
        {
            if (!Active)
                return;
            string key = CoopEnemySync.ComputeAreaKey();
            if (key == "")
                return;
            try
            {
                savedSpot = SaveLoadManager.Serialize(typeof(PlayerPositionData_v1), DescribePosition(), false);
                savedSpotKey = key;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[CoopFamiliar] Could not remember this spot: " + ex.Message);
            }
        }

        public static void ReturnToSpot()
        {
            if (Active && Instance != null && savedSpot != null)
                Instance.StartCoroutine(Instance.BackToSpot());
        }

        IEnumerator BackToSpot()
        {
            float waited = 0f;
            while (travelling && waited < 30f)
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }
            if (travelling || !Active || savedSpot == null)
                yield break;

            // Drop any question in flight; the others are still loading
            asking = false;
            nextFollowCheck = Time.unscaledTime + 8f;
            PlayerPositionData_v1 position = (PlayerPositionData_v1)SaveLoadManager.Deserialize(typeof(PlayerPositionData_v1), savedSpot);
            if (position != null)
                yield return Travel(position, savedSpotKey);
        }

        // Reply: the player's position, in save-game format
        public void OnWhereabouts(PlayerProxySync player, string key, byte[] data)
        {
            if (!Active || !asking || player == null || player.netId != followNetId)
                return;

            asking = false;
            nextFollowCheck = Time.unscaledTime + 3f;

            if (travelling || data == null || data.Length == 0 || string.IsNullOrEmpty(key))
            {
                if (askedByChoice)
                    DaggerfallUI.AddHUDText(NameOf(player) + " isn't out in the world yet. You will go to them when they are.");
                return;
            }

            // Caught up while the request was in flight
            if (!askedByChoice && !Elsewhere(CoopEnemySync.ComputeAreaKey(), key))
                return;

            PlayerPositionData_v1 position;
            try
            {
                string json = CoopQuestSync.Decompress(data);
                position = (PlayerPositionData_v1)SaveLoadManager.Deserialize(typeof(PlayerPositionData_v1), json);
            }
            catch (Exception ex)
            {
                Debug.LogError("[CoopFamiliar] Could not read where " + NameOf(player) + " is: " + ex);
                return;
            }

            if (position == null)
                return;

            StartCoroutine(Travel(position, key));
        }

        // Go there like Recall: same dungeon/building = just move; otherwise load that area, then move.
        IEnumerator Travel(PlayerPositionData_v1 position, string theirKey)
        {
            travelling = true;

            GameManager game = GameManager.Instance;
            PlayerEnterExit enterExit = game.PlayerEnterExit;
            StreamingWorld world = game.StreamingWorld;
            SerializablePlayer player = game.PlayerObject.GetComponent<SerializablePlayer>();

            bool fromRoom = CoopSpawnRedirect.InPurgatory;
            bool sameInterior = !fromRoom && enterExit.IsPlayerInside && CoopEnemySync.ComputeAreaKey() == theirKey;

            if (sameInterior)
            {
                MoveTo(player, position);
            }
            else
            {
                // World rebuild takes a while: show a notice first
                CoopLoadingNotice.Show("You are drawn to your companion's side...");
                yield return new WaitForEndOfFrame();
                yield return null;

                // Match the outside world to the building's height on their side
                world.RestoreWorldCompensationHeight(position.worldContext == WorldContext.Interior ? position.worldCompensation.y : 0);

                if (fromRoom)
                {
                    // Purgatory keeps the world off (see CoopSpawnRedirect)
                    world.suppressWorld = false;
                }
                else if (!enterExit.IsPlayerInside)
                {
                    SaveLoadManager.CacheScene(world.SceneName);
                }
                else if (enterExit.IsPlayerInsideBuilding)
                {
                    SaveLoadManager.CacheScene(enterExit.Interior.name);
                }
                else
                {
                    enterExit.TransitionDungeonExteriorImmediate();
                }

                bool arrived = false;
                PlayerEnterExit.OnRespawnerCompleteEventHandler onArrived = () => arrived = true;
                PlayerEnterExit.OnRespawnerComplete += onArrived;

                enterExit.RestorePositionHelper(position, false, true);
                if (position.insideBuilding)
                    enterExit.BuildingDiscoveryData = position.buildingDiscoveryData;
                DaggerfallUI.Instance.FadeBehaviour.FadeHUDFromBlack();

                float waited = 0f;
                while (!arrived && waited < 30f)
                {
                    waited += Time.unscaledDeltaTime;
                    yield return null;
                }
                PlayerEnterExit.OnRespawnerComplete -= onArrived;

                if (!arrived)
                    Debug.LogWarning("[CoopFamiliar] The world took too long to load; placing the player anyway.");

                // Leaving Purgatory is a jump the floating origin didn't see (see CoopSpawnRedirect)
                if (fromRoom)
                    CoopSpawnRedirect.ResyncFloatingOrigin();

                MoveTo(player, position);

                if (!enterExit.IsPlayerInside)
                    SaveLoadManager.RestoreCachedScene(world.SceneName);
                else if (enterExit.IsPlayerInsideBuilding && enterExit.Interior != null)
                    SaveLoadManager.RestoreCachedScene(enterExit.Interior.name);

                // Indoors the spot is exact: hold it while the place loads
                if (enterExit.IsPlayerInside && CoopSpawnRedirect.Instance != null)
                {
                    Transform t = game.PlayerObject.transform;
                    CoopSpawnRedirect.Instance.ProtectAndReposition(t.position, t.rotation, 2f);
                }
            }

            travelling = false;
            nextFollowCheck = Time.unscaledTime + 4f;
        }

        static void MoveTo(SerializablePlayer player, PlayerPositionData_v1 position)
        {
            // Stand up; familiars don't crouch
            position.isCrouching = false;

            CharacterController controller = GameManager.Instance.PlayerController;
            bool wasEnabled = controller.enabled;
            controller.enabled = false;
            player.RestorePosition(position);
            controller.enabled = wasEnabled;
        }
    }
}
