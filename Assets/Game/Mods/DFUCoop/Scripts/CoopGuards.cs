using System.Collections.Generic;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.Questing;
using DaggerfallWorkshop.Game.Utility;
using DaggerfallWorkshop.Utility;

namespace CoopMod
{
    // Guards that help. Stock street guards are crowd NPCs that only fight lawbreaking players and ignore
    // anything else attacking a player. Here a guard near an enemy hunting a player is swapped for a real
    // fighter on the players' side; when the threat is gone he rejoins the crowd where he stands.
    //
    // Each game does this for the enemies it runs (enemy sync gives each enemy to one game), so one threat
    // summons one set of guards; others see them through enemy sync.
    public static class CoopGuards
    {
        const float LookInterval = 1f;
        const float Reach = 24f;            // guard-to-enemy distance to intervene
        const float StandDown = 8f;         // seconds with nothing hostile nearby before returning to patrol
        const float StandDownReach = 32f;
        const int MostAtOnce = 3;

        class Called
        {
            public GameObject Guard;        // the fighter
            public MobilePersonNPC Walker;  // his crowd NPC
            public float QuietSince;
        }

        static float nextLook;
        static readonly List<Vector3> threats = new List<Vector3>();
        static readonly List<Vector3> hostile = new List<Vector3>();
        static readonly List<Called> called = new List<Called>();

        // Every frame (from CoopEnemySync)
        public static void Tick()
        {
            if (!GameManager.HasInstance || Time.unscaledTime < nextLook || GameManager.IsGamePaused)
                return;
            nextLook = Time.unscaledTime + LookInterval;

            GameManager game = GameManager.Instance;
            if (game.PlayerEnterExit == null || game.PlayerEnterExit.IsPlayerInside || CoopSpawnRedirect.InPurgatory
                || game.StreamingWorld == null)
            {
                called.Clear();     // left the streets: summoned guards stay behind
                return;
            }

            DaggerfallLocation location = game.StreamingWorld.CurrentPlayerLocationObject;
            PopulationManager population = location != null ? location.GetComponent<PopulationManager>() : null;

            // Everything hostile to players, any game; and the part this game runs
            threats.Clear();
            hostile.Clear();
            foreach (DaggerfallEntityBehaviour behaviour in ActiveGameObjectDatabase.GetActiveEnemyBehaviours())
            {
                EnemyEntity enemy = behaviour.Entity as EnemyEntity;
                if (enemy == null || enemy.CurrentHealth <= 0 || enemy.Team == MobileTeams.CityWatch || enemy.Team == MobileTeams.PlayerAlly)
                    continue;

                EnemyMotor motor = behaviour.GetComponent<EnemyMotor>();
                if (motor == null || !motor.IsHostile)
                    continue;

                hostile.Add(behaviour.transform.position);

                // Run by another game, which summons its own guards
                CoopEnemy shared = behaviour.GetComponent<CoopEnemy>();
                if (shared != null && !shared.IsOwner)
                    continue;

                // DFU won't let enemies fight quest foes, so a guard could only watch
                QuestResourceBehaviour quest = behaviour.GetComponent<QuestResourceBehaviour>();
                if (quest != null && !quest.IsAttackableByAI)
                    continue;

                threats.Add(behaviour.transform.position);
            }

            StandDownTheIdle();

            if (population == null || threats.Count == 0 || called.Count >= MostAtOnce)
                return;

            foreach (PopulationManager.PoolItem item in population.PopulationPool)
            {
                if (called.Count >= MostAtOnce)
                    break;

                MobilePersonNPC npc = item.npc;
                if (npc == null || !npc.isActiveAndEnabled || !npc.IsGuard)
                    continue;

                Vector3 post = npc.transform.position;
                if (!AnyWithin(threats, post, Reach))
                    continue;

                // Same swap DFU does when guards come for the player, but as an ally: players' team, no grudge
                GameObject[] watch = GameObjectHelper.CreateFoeGameObjects(post, MobileTypes.Knight_CityWatch, 1, MobileReactions.Passive, null, true);
                if (watch == null || watch.Length == 0 || watch[0] == null)
                    continue;

                GameObject guard = watch[0];
                guard.transform.forward = npc.transform.forward;
                guard.SetActive(true);
                npc.gameObject.SetActive(false);

                called.Add(new Called { Guard = guard, Walker = npc, QuietSince = Time.unscaledTime });
            }
        }

        // Fighters with nothing left to fight return to the streets
        static void StandDownTheIdle()
        {
            for (int i = called.Count - 1; i >= 0; i--)
            {
                Called one = called[i];
                if (one.Guard == null)
                {
                    called.RemoveAt(i);     // killed, or unloaded with the place
                    continue;
                }

                DaggerfallEntityBehaviour behaviour = one.Guard.GetComponent<DaggerfallEntityBehaviour>();
                EnemyEntity entity = behaviour != null ? behaviour.Entity as EnemyEntity : null;
                if (entity == null || entity.CurrentHealth <= 0)
                {
                    called.RemoveAt(i);     // dying: leave the body
                    continue;
                }

                Vector3 where = one.Guard.transform.position;
                if (AnyWithin(hostile, where, StandDownReach))
                {
                    one.QuietSince = Time.unscaledTime;
                    continue;
                }
                if (Time.unscaledTime - one.QuietSince < StandDown)
                    continue;

                // Restore his crowd NPC, if the crowd hasn't recycled it meanwhile
                MobilePersonNPC walker = one.Walker;
                if (walker != null && !walker.gameObject.activeSelf && walker.Motor != null)
                {
                    walker.Motor.transform.position = where;
                    walker.gameObject.SetActive(true);
                    walker.Motor.InitMotor();
                }

                Object.Destroy(one.Guard);
                called.RemoveAt(i);
            }
        }

        static bool AnyWithin(List<Vector3> spots, Vector3 point, float distance)
        {
            foreach (Vector3 spot in spots)
            {
                if ((spot - point).sqrMagnitude <= distance * distance)
                    return true;
            }
            return false;
        }
    }
}
