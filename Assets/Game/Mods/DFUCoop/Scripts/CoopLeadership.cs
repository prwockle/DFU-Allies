using Mirror;
using UnityEngine;
using DaggerfallConnect;
using DaggerfallConnect.Arena2;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.MagicAndEffects;
using DaggerfallWorkshop.Game.MagicAndEffects.MagicEffects;

namespace CoopMod
{
    // Leadership, the 36th skill (Personality): keeping a group going.
    //
    // Daggerfall gives no stamina back while awake. In company it does: whenever 2+ players are within 20 m
    // in the same place, the best leader among them trickles stamina back into everyone near them every game
    // minute. Trickle is x2 per five Leadership points: a beginner's group still tires; a master leader's
    // group never collapses short of non-stop sprinting. Only the strongest leader in range counts (no stacking).
    //
    // Leadership rises with time in company: each game minute near another player counts as one skill use.
    // Icon-only effect for the leader's aura: does nothing itself (the stamina comes from CoopLeadership.Tick)
    public class CoopLeadershipAura : IncumbentEffect
    {
        public static readonly string EffectKey = "Coop-LeadershipAura";
        public const string AuraName = "Leader's Aura";

        public override void SetProperties()
        {
            properties.Key = EffectKey;
            properties.SupportDuration = true;
            properties.AllowedTargets = TargetTypes.CasterOnly;
            properties.AllowedElements = ElementTypes.Magic;
            properties.AllowedCraftingStations = MagicCraftingStations.None;
            properties.MagicSkill = DFCareer.MagicSkills.Thaumaturgy;
        }

        public override string GroupName => AuraName;
        public override TextFile.Token[] SpellMakerDescription => SpellBookDescription;
        public override TextFile.Token[] SpellBookDescription => CoopSpells.Describe(
            AuraName,
            "Being in company with a leader",
            "keeps your stamina coming back.");

        protected override bool IsLikeKind(IncumbentEffect other)
        {
            return other is CoopLeadershipAura;
        }

        // A fresh one only tops up the one running
        protected override void AddState(IncumbentEffect incumbent)
        {
            incumbent.RoundsRemaining = Mathf.Max(incumbent.RoundsRemaining, RoundsRemaining);
        }
    }

    public static class CoopLeadership
    {
        // Range for the leader's effect, and for company that trains Leadership
        public const float Reach = 20f;

        // Stamina per game minute per step of the leader's bonus. Master (Leadership 100, x40) = 88/min,
        // equal to the cost of sprinting.
        const float trickle = 2.2f;

        static float nextCheck;
        static uint lastMinute;
        static int bonus;

        // An effect on the player's own effect list, so it shows with the other spell icons while the leader's
        // trickle works. Short, and renewed each check; it ends a few seconds after the company breaks up.
        static void ShowAura()
        {
            EntityEffectManager effects = GameManager.Instance.PlayerEffectManager;
            if (effects == null)
                return;

            CoopLeadershipAura aura = effects.FindIncumbentEffect<CoopLeadershipAura>() as CoopLeadershipAura;
            if (aura != null && aura.RoundsRemaining > 2)
                return;

            EffectBundleSettings bundle = new EffectBundleSettings
            {
                Version = EntityEffectBroker.CurrentSpellVersion,
                BundleType = BundleTypes.Spell,
                TargetType = TargetTypes.CasterOnly,
                ElementType = ElementTypes.Magic,
                Name = CoopLeadershipAura.AuraName,
                IconIndex = 12,
                Icon = new SpellIcon { index = 12 },
                Effects = new[]
                {
                    new EffectEntry(CoopLeadershipAura.EffectKey, new EffectSettings { DurationBase = 4, DurationPlus = 0, DurationPerLevel = 1 }),
                },
            };
            effects.AssignBundle(new EntityEffectBundle(bundle, GameManager.Instance.PlayerEntityBehaviour),
                AssignBundleFlags.BypassSavingThrows | AssignBundleFlags.BypassChance);
        }

        // Leader bonus for a Leadership value: x2 per five points (none below five)
        public static int BonusFor(int leadership)
        {
            return 2 * (leadership / 5);
        }

        // The Leadership a player leads with: only a character with it as a primary skill leads (everyone has
        // some of the skill, which kept the aura on in any company). Everyone still trains it.
        public static int Leading(PlayerEntity player)
        {
            DFCareer career = player.Career;
            bool leader = career != null && (career.PrimarySkill1 == DFCareer.Skills.Leadership
                || career.PrimarySkill2 == DFCareer.Skills.Leadership || career.PrimarySkill3 == DFCareer.Skills.Leadership);
            return leader ? player.Skills.GetLiveSkillValue(DFCareer.Skills.Leadership) : 0;
        }

        // Every frame (from CoopMods.LateTick)
        public static void Tick()
        {
            if (Time.unscaledTime < nextCheck)
                return;
            nextCheck = Time.unscaledTime + 1f;

            bonus = 0;
            if (!GameManager.HasInstance || CoopWorldState.Instance == null || !NetworkClient.isConnected)
                return;
            PlayerEntity player = GameManager.Instance.PlayerEntity;
            PlayerProxySync me = CoopSkins.LocalProxy();
            if (player == null || me == null || CoopSpawnRedirect.InPurgatory || me.IsDowned || me.IsAwaitingRespawn)
                return;

            // Who's in range, and the best leader among them (incl. this player)
            string here = CoopEnemySync.ComputeAreaKey();
            Vector3 position = GameManager.Instance.PlayerObject.transform.position;
            int best = Leading(player);
            bool inCompany = false;
            foreach (PlayerProxySync other in PlayerProxySync.AllPlayers)
            {
                if (other == null || other.isLocalPlayer || other.IsAwaitingRespawn)
                    continue;
                if (!CoopEnemySync.SameArea(other.WhereKey, here) || Vector3.Distance(other.transform.position, position) > Reach)
                    continue;
                inCompany = true;
                best = Mathf.Max(best, other.Leadership);
            }
            if (!inCompany)
                return;
            bonus = BonusFor(best);
            if (bonus > 0)
                ShowAura();

            // Once per game minute: one skill use, plus the stamina trickle
            uint minute = DaggerfallUnity.Instance.WorldTime.DaggerfallDateTime.ToClassicDaggerfallTime();
            if (minute == lastMinute)
                return;
            bool first = lastMinute == 0;
            lastMinute = minute;
            if (first || GameManager.IsGamePaused || player.IsResting)
                return;

            player.TallySkill(DFCareer.Skills.Leadership, 1);
            if (bonus > 0 && player.CurrentFatigue < player.MaxFatigue)
                player.IncreaseFatigue(Mathf.RoundToInt(trickle * bonus));
        }
    }
}
