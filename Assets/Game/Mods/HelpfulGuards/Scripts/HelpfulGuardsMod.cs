// Helpful Guards
// Street guards come to your help when something hostile attacks you in town.
//
// Stock street guards are crowd NPCs that only fight a player who has broken the law, and ignore anything
// else attacking one. With this mod a guard who is near a hostile enemy is swapped for a real fighter on
// your side (the same swap the game does when guards come for a criminal, but as an ally with no grudge).
// When nothing hostile is left nearby the fighter returns to the crowd where he stands.
//
// Daggerfall: Iliac Bay Allies, the co-op build, has this built in. This mod notices it and stays out of
// its way.

using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.Questing;
using DaggerfallWorkshop.Game.Utility;
using DaggerfallWorkshop.Game.Utility.ModSupport;
using DaggerfallWorkshop.Game.Utility.ModSupport.ModSettings;
using DaggerfallWorkshop.Utility;

namespace HelpfulGuards
{
    public class HelpfulGuardsMod : MonoBehaviour
    {
        class Called
        {
            public GameObject Guard;        // the fighter
            public MobilePersonNPC Walker;  // his crowd NPC
            public float QuietSince;
        }

        const float lookInterval = 1f;
        const float standDown = 8f;         // seconds with nothing hostile nearby before returning to patrol
        const float standDownReach = 32f;

        static Mod mod;
        static int mostAtOnce = 3;
        static float reach = 24f;           // guard-to-enemy distance to intervene

        float nextLook;
        readonly List<Vector3> threats = new List<Vector3>();
        readonly List<Vector3> hostile = new List<Vector3>();
        readonly List<Called> called = new List<Called>();

        [Invoke(StateManager.StateTypes.Game, 0)]
        public static void Init(InitParams initParams)
        {
            mod = initParams.Mod;

            mod.LoadSettingsCallback = LoadSettings;
            mod.LoadSettings();

            if (AlliesBuildPresent())
            {
                Debug.Log("[Helpful Guards] This game has its own helpful guards (Daggerfall: Iliac Bay Allies). Staying out of its way.");
            }
            else
            {
                GameObject go = new GameObject(mod.Title);
                DontDestroyOnLoad(go);
                go.AddComponent<HelpfulGuardsMod>();
            }

            mod.IsReady = true;
        }

        static void LoadSettings(ModSettings settings, ModSettingsChange change)
        {
            mostAtOnce = Mathf.Clamp(settings.GetValue<int>("Guards", "MostAtOnce"), 1, 10);
            reach = Mathf.Clamp(settings.GetValue<int>("Guards", "Reach"), 8, 60);
        }

        static bool AlliesBuildPresent()
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.GetType("PlayerProxySync", false) != null)
                    return true;
            }
            return false;
        }

        void Update()
        {
            if (!GameManager.HasInstance || Time.unscaledTime < nextLook || GameManager.IsGamePaused)
                return;
            nextLook = Time.unscaledTime + lookInterval;

            GameManager game = GameManager.Instance;
            if (game.PlayerEnterExit == null || game.PlayerEnterExit.IsPlayerInside || game.StreamingWorld == null)
            {
                called.Clear();     // left the streets: summoned guards stay behind
                return;
            }

            DaggerfallLocation location = game.StreamingWorld.CurrentPlayerLocationObject;
            PopulationManager population = location != null ? location.GetComponent<PopulationManager>() : null;

            // Everything hostile to the player, and the part a guard can do something about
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

                // Daggerfall won't let enemies fight quest foes, so a guard could only watch
                QuestResourceBehaviour quest = behaviour.GetComponent<QuestResourceBehaviour>();
                if (quest != null && !quest.IsAttackableByAI)
                    continue;

                threats.Add(behaviour.transform.position);
            }

            StandDownTheIdle();

            if (population == null || threats.Count == 0 || called.Count >= mostAtOnce)
                return;

            foreach (PopulationManager.PoolItem item in population.PopulationPool)
            {
                if (called.Count >= mostAtOnce)
                    break;

                MobilePersonNPC npc = item.npc;
                if (npc == null || !npc.isActiveAndEnabled || !npc.IsGuard)
                    continue;

                Vector3 post = npc.transform.position;
                if (!AnyWithin(threats, post, reach))
                    continue;

                // Same swap the game does when guards come for the player, but as an ally: the player's team, no grudge
                GameObject[] watch = GameObjectHelper.CreateFoeGameObjects(post, MobileTypes.Knight_CityWatch, 1, MobileReactions.Passive, null, true);
                if (watch == null || watch.Length == 0 || watch[0] == null)
                    continue;

                GameObject guard = watch[0];
                guard.transform.forward = npc.transform.forward;
                guard.SetActive(true);
                npc.gameObject.SetActive(false);

                Called one = new Called();
                one.Guard = guard;
                one.Walker = npc;
                one.QuietSince = Time.unscaledTime;
                called.Add(one);
            }
        }

        // Fighters with nothing left to fight return to the streets
        void StandDownTheIdle()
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
                if (AnyWithin(hostile, where, standDownReach))
                {
                    one.QuietSince = Time.unscaledTime;
                    continue;
                }
                if (Time.unscaledTime - one.QuietSince < standDown)
                    continue;

                // Restore his crowd NPC, if the crowd hasn't recycled it meanwhile
                MobilePersonNPC walker = one.Walker;
                if (walker != null && !walker.gameObject.activeSelf && walker.Motor != null)
                {
                    walker.Motor.transform.position = where;
                    walker.gameObject.SetActive(true);
                    walker.Motor.InitMotor();
                }

                UnityEngine.Object.Destroy(one.Guard);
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
