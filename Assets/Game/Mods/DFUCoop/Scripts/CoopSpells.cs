using System.Collections.Generic;
using UnityEngine;
using DaggerfallConnect;
using DaggerfallConnect.Arena2;
using DaggerfallConnect.Save;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.MagicAndEffects;
using DaggerfallWorkshop.Game.MagicAndEffects.MagicEffects;
using DaggerfallWorkshop.Game.Serialization;
using DaggerfallWorkshop.Game.Utility;

namespace CoopMod
{
    // Co-op spells, granted by primary skills (never by class name):
    //   - Heal Other (Restoration): heals the ally within arm's reach in front, as much as Balyna's Balm
    //     heals its caster. Can't heal the caster.
    //   - Detect Ally (Thaumaturgy): for a while, a faint glow through walls shows every other player in the
    //     same place (see CoopAllyGlow).
    //   - Teleport To Ally (Thaumaturgy): pick a companion, arrive beside them (see CoopTeleport).
    // New characters get them on creation; older characters on next load.
    // Anyone can also make them at a spellmaker.
    public static class CoopSpells
    {
        public const string HealOtherName = "Heal Other";
        public const string DetectAllyName = "Detect Ally";
        public const string TeleportToAllyName = "Teleport To Ally";
        public const string TeleportAllyName = "Teleport Ally";
        public const string TeleportToExitName = "Teleport To Exit";

        // Balyna's Balm, the healer's starting heal
        const int balynasBalm = 97;

        [RuntimeInitializeOnLoadMethod]
        static void Hook()
        {
            StartGameBehaviour.OnNewGame += Grant;
            SaveLoadManager.OnLoad += saveData => Grant();
        }

        // Re-checked every few seconds, plus at start and load, so whatever removed a granted spell in between
        // (e.g. another mod setting up a new character's spells) doesn't win
        static float nextCheck;

        public static void Tick()
        {
            if (Time.unscaledTime < nextCheck)
                return;
            nextCheck = Time.unscaledTime + 5f;
            if (!GameManager.HasInstance || !GameManager.Instance.IsPlayingGame()
                || (SaveLoadManager.HasInstance && SaveLoadManager.Instance.LoadInProgress))
                return;
            Grant();
        }

        static void Grant()
        {
            if (!GameManager.HasInstance || CoopFamiliar.Active)
                return;
            PlayerEntity player = GameManager.Instance.PlayerEntity;
            if (player == null || player.Career == null || GameManager.Instance.EntityEffectBroker == null)
                return;

            if (IsPrimary(player.Career, DFCareer.Skills.Restoration) && !Knows(player, CoopHealOther.EffectKey))
            {
                player.AddSpell(HealOtherSpell());
                Debug.Log("[CoopSpells] Granted Heal Other.");
            }
            if (IsPrimary(player.Career, DFCareer.Skills.Thaumaturgy) && !Knows(player, CoopDetectAlly.EffectKey))
            {
                player.AddSpell(DetectAllySpell());
                Debug.Log("[CoopSpells] Granted Detect Ally.");
            }
            if (IsPrimary(player.Career, DFCareer.Skills.Thaumaturgy) && !Knows(player, CoopTeleportToAlly.EffectKey))
            {
                player.AddSpell(TeleportToAllySpell());
                Debug.Log("[CoopSpells] Granted Teleport To Ally.");
            }
            if (IsPrimary(player.Career, DFCareer.Skills.Thaumaturgy) && !Knows(player, CoopTeleportAlly.EffectKey))
            {
                player.AddSpell(TeleportAllySpell());
                Debug.Log("[CoopSpells] Granted Teleport Ally.");
            }
        }

        static bool IsPrimary(DFCareer career, DFCareer.Skills skill)
        {
            return career.PrimarySkill1 == skill || career.PrimarySkill2 == skill || career.PrimarySkill3 == skill;
        }

        static bool Knows(PlayerEntity player, string effectKey)
        {
            foreach (EffectBundleSettings spell in player.GetSpells())
            {
                if (spell.Effects == null)
                    continue;
                foreach (EffectEntry entry in spell.Effects)
                {
                    if (entry.Key == effectKey)
                        return true;
                }
            }
            return false;
        }

        static EffectBundleSettings HealOtherSpell()
        {
            // Same strength and icon as Balyna's Balm
            EffectSettings settings = new EffectSettings
            {
                MagnitudeBaseMin = 1, MagnitudeBaseMax = 10, MagnitudePlusMin = 1, MagnitudePlusMax = 10, MagnitudePerLevel = 1,
            };
            int iconIndex = 0;
            SpellIcon icon = new SpellIcon();

            EntityEffectBroker broker = GameManager.Instance.EntityEffectBroker;
            SpellRecord.SpellRecordData record;
            EffectBundleSettings balm;
            if (broker.GetClassicSpellRecord(balynasBalm, out record)
                && broker.ClassicSpellRecordDataToEffectBundleSettings(record, BundleTypes.Spell, out balm))
            {
                iconIndex = balm.IconIndex;
                icon = balm.Icon;
                if (balm.Effects != null)
                {
                    foreach (EffectEntry entry in balm.Effects)
                    {
                        if (entry.Key == HealHealth.EffectKey)
                            settings = entry.Settings;
                    }
                }
            }

            return new EffectBundleSettings
            {
                Version = EntityEffectBroker.CurrentSpellVersion,
                BundleType = BundleTypes.Spell,
                TargetType = TargetTypes.CasterOnly,    // effect finds the ally itself
                ElementType = ElementTypes.Magic,
                Name = HealOtherName,
                IconIndex = iconIndex,
                Icon = string.IsNullOrEmpty(icon.key) ? new SpellIcon { index = iconIndex } : icon,
                Effects = new[] { new EffectEntry(CoopHealOther.EffectKey, settings) },
            };
        }

        static EffectBundleSettings DetectAllySpell()
        {
            EffectSettings settings = new EffectSettings
            {
                DurationBase = 4, DurationPlus = 4, DurationPerLevel = 1,
            };

            return new EffectBundleSettings
            {
                Version = EntityEffectBroker.CurrentSpellVersion,
                BundleType = BundleTypes.Spell,
                TargetType = TargetTypes.CasterOnly,
                ElementType = ElementTypes.Magic,
                Name = DetectAllyName,
                IconIndex = 12,
                Icon = new SpellIcon { index = 12 },
                Effects = new[] { new EffectEntry(CoopDetectAlly.EffectKey, settings) },
            };
        }

        static EffectBundleSettings TeleportToAllySpell()
        {
            return new EffectBundleSettings
            {
                Version = EntityEffectBroker.CurrentSpellVersion,
                BundleType = BundleTypes.Spell,
                TargetType = TargetTypes.CasterOnly,
                ElementType = ElementTypes.Magic,
                Name = TeleportToAllyName,
                IconIndex = 12,
                Icon = new SpellIcon { index = 12 },
                Effects = new[] { new EffectEntry(CoopTeleportToAlly.EffectKey) },
            };
        }

        static EffectBundleSettings TeleportAllySpell()
        {
            return new EffectBundleSettings
            {
                Version = EntityEffectBroker.CurrentSpellVersion,
                BundleType = BundleTypes.Spell,
                TargetType = TargetTypes.CasterOnly,
                ElementType = ElementTypes.Magic,
                Name = TeleportAllyName,
                IconIndex = 12,
                Icon = new SpellIcon { index = 12 },
                Effects = new[] { new EffectEntry(CoopTeleportAlly.EffectKey) },
            };
        }

        // The Ancestor's way home (see CoopFamiliar.LearnSpells); free to cast, see SpellPointCost
        public static EffectBundleSettings TeleportToExitSpell()
        {
            return new EffectBundleSettings
            {
                Version = EntityEffectBroker.CurrentSpellVersion,
                BundleType = BundleTypes.Spell,
                TargetType = TargetTypes.CasterOnly,
                ElementType = ElementTypes.Magic,
                Name = TeleportToExitName,
                IconIndex = 12,
                Icon = new SpellIcon { index = 12 },
                Effects = new[] { new EffectEntry(CoopTeleportToExit.EffectKey) },
            };
        }

        // FormulaHelper: this spell's cost in spell points, from DFU's figure. Teleport To Exit is free;
        // a leader (Leadership a primary skill) pays half for Thaumaturgy and Alteration magic.
        public static int SpellPointCost(EffectEntry[] entries, DaggerfallEntity caster, int cost)
        {
            if (entries == null || entries.Length == 0 || !GameManager.HasInstance)
                return cost;
            PlayerEntity player = GameManager.Instance.PlayerEntity;
            if (player == null || (caster != null && caster != player))
                return cost;

            if (entries.Length == 1 && entries[0].Key == CoopTeleportToExit.EffectKey)
                return 0;

            if (player.Career != null && IsPrimary(player.Career, DFCareer.Skills.Leadership) && OnlySchools(entries))
                return Mathf.Max(1, cost / 2);
            return cost;
        }

        static bool OnlySchools(EffectEntry[] entries)
        {
            EntityEffectBroker broker = GameManager.Instance.EntityEffectBroker;
            foreach (EffectEntry entry in entries)
            {
                if (string.IsNullOrEmpty(entry.Key))
                    continue;
                IEntityEffect template = broker.GetEffectTemplate(entry.Key);
                if (template == null)
                    return false;
                DFCareer.MagicSkills school = template.Properties.MagicSkill;
                if (school != DFCareer.MagicSkills.Thaumaturgy && school != DFCareer.MagicSkills.Alteration)
                    return false;
            }
            return true;
        }

        public static TextFile.Token[] Describe(params string[] lines)
        {
            return DaggerfallUnity.Instance.TextProvider.CreateTokens(TextFile.Formatting.JustifyCenter, lines);
        }
    }

    // Heal Other: see CoopSpells
    public class CoopHealOther : BaseEntityEffect
    {
        public static readonly string EffectKey = "Coop-HealOther";

        // Touch spell reach
        const float reach = 3.2f;

        bool done;

        public override void SetProperties()
        {
            properties.Key = EffectKey;
            properties.SupportMagnitude = true;
            properties.AllowedTargets = TargetTypes.CasterOnly;
            properties.AllowedElements = ElementTypes.Magic;
            properties.AllowedCraftingStations = MagicCraftingStations.SpellMaker;
            properties.MagicSkill = DFCareer.MagicSkills.Restoration;
            properties.MagnitudeCosts = MakeEffectCosts(20, 28);
        }

        public override string GroupName => CoopSpells.HealOtherName;
        public override TextFile.Token[] SpellMakerDescription => SpellBookDescription;
        public override TextFile.Token[] SpellBookDescription => CoopSpells.Describe(
            CoopSpells.HealOtherName,
            "Heals the companion within reach",
            "in front of you. It cannot heal yourself.");

        public override void MagicRound()
        {
            base.MagicRound();
            if (done)
                return;
            done = true;

            // Only the caster's game applies the heal
            if (caster == null || !GameManager.HasInstance || caster != GameManager.Instance.PlayerEntityBehaviour)
                return;

            PlayerProxySync me = CoopSkins.LocalProxy();
            PlayerProxySync ally = PlayerProxySync.AllyInReach(reach);
            if (me == null || ally == null)
            {
                Debug.Log("[CoopSpells] Heal Other: no one in reach.");
                DaggerfallUI.AddHUDText("There is no one within reach to heal.");
                return;
            }
            if (ally.IsDowned || ally.IsAwaitingRespawn)
            {
                DaggerfallUI.AddHUDText(ally.StatusName + " is past a healing spell. Help them up first.");
                return;
            }

            int amount = GetMagnitude(caster);
            Debug.Log($"[CoopSpells] Heal Other: {amount} to {ally.StatusName}.");
            me.SendHeal(ally, amount);
            DaggerfallUI.AddHUDText("You heal " + ally.StatusName + ".");
        }
    }

    // Detect Ally: see CoopSpells. CoopAllyGlow draws the glow while this is active.
    public class CoopDetectAlly : IncumbentEffect
    {
        public static readonly string EffectKey = "Coop-DetectAlly";

        public override void SetProperties()
        {
            properties.Key = EffectKey;
            properties.SupportDuration = true;
            properties.AllowedTargets = TargetTypes.CasterOnly;
            properties.AllowedElements = ElementTypes.Magic;
            properties.AllowedCraftingStations = MagicCraftingStations.SpellMaker;
            properties.MagicSkill = DFCareer.MagicSkills.Thaumaturgy;
            properties.DurationCosts = MakeEffectCosts(20, 8, 200);
        }

        public override string GroupName => CoopSpells.DetectAllyName;
        public override TextFile.Token[] SpellMakerDescription => SpellBookDescription;
        public override TextFile.Token[] SpellBookDescription => CoopSpells.Describe(
            CoopSpells.DetectAllyName,
            "For a while, a faint glow shows where",
            "your companions are, even through walls.");

        protected override bool IsLikeKind(IncumbentEffect other)
        {
            return other is CoopDetectAlly;
        }

        protected override void AddState(IncumbentEffect incumbent)
        {
            incumbent.RoundsRemaining += RoundsRemaining;
        }

        public override void Start(EntityEffectManager manager, DaggerfallEntityBehaviour caster = null)
        {
            base.Start(manager, caster);
            CoopAllyGlow.Tick();
        }

        public override void Resume(EntityEffectManager.EffectSaveData_v1 effectData, EntityEffectManager manager, DaggerfallEntityBehaviour caster = null)
        {
            base.Resume(effectData, manager, caster);
            CoopAllyGlow.Tick();
        }
    }
}
