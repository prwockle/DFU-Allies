// Dungeon Humans
// Human enemies in dungeons see by light, and wander.
//
// Light sensing. In dungeons, humans see the player only when the player is lit (torch, lamp, candle, light
// spell, or a carried light). Their own position doesn't matter: one in the dark sees you stepping into
// light (and may shoot); one in the light can't see you in the dark beyond. In the dark nobody sees anybody
// until they touch: a touched human sees you until you get away. Stealth, sneaking and Chameleon still apply
// on top.
//
// Wandering. With nothing to chase they rest, then walk somewhere (a corridor, through a door - they open
// doors, with sound - the next room), and rest again, staying near their start. The normal combat AI takes
// over the moment they notice someone.
//
// Monsters are unchanged; quest-placed humans stay put (but still see by light). Nothing changes outside
// dungeons.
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
using DaggerfallWorkshop.Game.Utility.ModSupport;
using DaggerfallWorkshop.Game.Utility.ModSupport.ModSettings;

namespace DungeonHumans
{
    public class DungeonHumansMod : MonoBehaviour
    {
        static Mod mod;
        public static bool SeeByLight = true;
        public static bool Wander = true;

        float nextScan;
        static float nextLightCheck;
        static bool playerLit;
        static readonly List<Light> lights = new List<Light>();
        static float nextLightList;

        [Invoke(StateManager.StateTypes.Game, 0)]
        public static void Init(InitParams initParams)
        {
            mod = initParams.Mod;

            mod.LoadSettingsCallback = LoadSettings;
            mod.LoadSettings();

            if (AlliesBuildPresent())
            {
                Debug.Log("[Dungeon Humans] This game has its own dungeon humans (Daggerfall: Iliac Bay Allies). Staying out of its way.");
            }
            else
            {
                GameObject go = new GameObject(mod.Title);
                DontDestroyOnLoad(go);
                go.AddComponent<DungeonHumansMod>();
            }

            mod.IsReady = true;
        }

        static void LoadSettings(ModSettings settings, ModSettingsChange change)
        {
            SeeByLight = settings.GetValue<bool>("Humans", "SeeByLight");
            Wander = settings.GetValue<bool>("Humans", "Wander");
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

        public static bool InDungeon
        {
            get
            {
                return GameManager.HasInstance && GameManager.Instance.PlayerEnterExit != null
                    && GameManager.Instance.PlayerEnterExit.IsPlayerInsideDungeon;
            }
        }

        // Equip dungeon humans as they appear
        void Update()
        {
            if (!InDungeon || Time.unscaledTime < nextScan)
                return;
            nextScan = Time.unscaledTime + 1f;

            // The game's own list of live enemies, not a search of the whole scene
            foreach (EnemyMotor motor in ActiveGameObjectDatabase.GetActiveEnemyMotors())
            {
                if (motor == null || motor.GetComponent<DungeonHuman>() != null)
                    continue;
                DaggerfallEnemy enemy = motor.GetComponent<DaggerfallEnemy>();
                if (enemy == null || enemy.MobileUnit == null || enemy.MobileUnit.Enemy.Affinity != MobileAffinity.Human)
                    continue;
                motor.gameObject.AddComponent<DungeonHuman>();
            }
        }

        // Is the player lit? (Asked by every hunting human, so worked out a few times a second for all of them.)
        public static bool PlayerLit
        {
            get
            {
                if (Time.unscaledTime >= nextLightCheck)
                {
                    nextLightCheck = Time.unscaledTime + 0.25f;
                    playerLit = WorkOutPlayerLit();
                }
                return playerLit;
            }
        }

        static bool WorkOutPlayerLit()
        {
            GameObject player = GameManager.HasInstance ? GameManager.Instance.PlayerObject : null;
            if (player == null)
                return true;

            if (Time.unscaledTime >= nextLightList)
            {
                nextLightList = Time.unscaledTime + 2f;
                lights.Clear();
                lights.AddRange(UnityEngine.Object.FindObjectsOfType<Light>());
            }

            Vector3 chest = player.transform.position + Vector3.up * 0.3f;
            int walls = 1 << LayerMask.NameToLayer("Default");
            foreach (Light light in lights)
            {
                if (light == null || !light.enabled || !light.gameObject.activeInHierarchy
                    || light.type == LightType.Directional || light.intensity < 0.05f)
                    continue;

                // Self-only lights (First-Person Lighting's "grope light") don't count: they show the player their
                // own way, not to others
                if ((light.hideFlags & HideFlags.HideInInspector) != 0 || light.name == "GropeLight")
                    continue;

                Vector3 from = light.transform.position;
                float distance = Vector3.Distance(from, chest);
                if (distance > light.range * 0.85f)
                    continue;

                // Own torch or light
                if (light.transform.IsChildOf(player.transform))
                    return true;

                // Other lights, if no wall or shut door blocks (the ray starts a bit out from the light, clear of its holder)
                Vector3 way = (chest - from) / distance;
                if (!Physics.Linecast(from + way * 0.35f, chest, walls, QueryTriggerInteraction.Ignore))
                    return true;
            }
            return false;
        }
    }

    // Added to each dungeon human enemy by DungeonHumansMod
    public class DungeonHuman : MonoBehaviour
    {
        // Touch range: closer = seen in the dark; lost again beyond the second value
        const float touchDistance = 1.8f;
        const float looseDistance = 2.8f;

        // Max wander distance from start
        const float leash = 90f;

        // Stroll = a few legs in roughly one direction with short pauses; longer idle between strolls
        const int minLegs = 2, maxLegs = 5;
        const float legTurn = 60f;              // max turn per leg from the stroll's heading
        const float minLeg = 6f, maxLeg = 28f;  // metres

        EnemyMotor motor;
        EnemySenses senses;
        CharacterController controller;
        DaggerfallEnemy enemy;
        DaggerfallEntityBehaviour entityBehaviour;
        bool wanders;
        bool sensesHooked;
        bool touching;

        Vector3 home;
        Vector3 destination;
        bool walking;
        float restUntil;
        float walkUntil;
        Vector3 progressFrom;
        float progressCheck;
        int legsLeft;
        Vector3 heading;

        void Start()
        {
            motor = GetComponent<EnemyMotor>();
            senses = GetComponent<EnemySenses>();
            controller = GetComponent<CharacterController>();
            enemy = GetComponent<DaggerfallEnemy>();
            entityBehaviour = GetComponent<DaggerfallEntityBehaviour>();

            // Quest-placed ones stay put
            wanders = GetComponent<QuestResourceBehaviour>() == null;
            home = transform.position;
            restUntil = Time.time + UnityEngine.Random.Range(1f, 5f);
        }

        // ------------------------------------------------------------------
        // Seeing in the dark
        // ------------------------------------------------------------------

        void HookSenses()
        {
            // Senses set up their handlers in their own Start; nothing to wrap until then
            if (sensesHooked || senses == null || senses.BlockedByIllusionEffectHandler == null)
                return;
            sensesHooked = true;

            // Not noticed in the dark...
            EnemySenses.BlockedByIllusionEffectCallback original = senses.BlockedByIllusionEffectHandler;
            senses.BlockedByIllusionEffectHandler = () => original() || HiddenByDark();

            // ...and once noticed, not targetable after stepping back into the dark
            EnemySenses.CanSeeTargetCallback originalSight = senses.CanSeeTargetHandler;
            if (originalSight != null)
                senses.CanSeeTargetHandler = target => originalSight(target) && !(target == senses.Target && HiddenByDark());
        }

        // Hunted player hidden by darkness? (Treated like Chameleon: unseen, unheard, skips its stealth rolls.)
        bool HiddenByDark()
        {
            if (!DungeonHumansMod.SeeByLight || !DungeonHumansMod.InDungeon || senses.Target == null
                || senses.Target != GameManager.Instance.PlayerEntityBehaviour)
                return false;
            if (touching)
                return false;
            return !DungeonHumansMod.PlayerLit;
        }

        void Update()
        {
            HookSenses();

            // Touching: seen in the dark until they get away
            GameObject player = GameManager.HasInstance ? GameManager.Instance.PlayerObject : null;
            if (player != null)
            {
                float distance = Vector3.Distance(transform.position, player.transform.position);
                if (distance < touchDistance)
                    touching = true;
                else if (distance > looseDistance)
                    touching = false;
            }
        }

        // ------------------------------------------------------------------
        // Wandering
        // ------------------------------------------------------------------

        void FixedUpdate()
        {
            if (!DungeonHumansMod.Wander || !wanders || motor == null || senses == null || controller == null || !controller.enabled)
                return;
            if (!DungeonHumansMod.InDungeon || GameManager.Instance.DisableAI)
                return;

            // Only when combat AI is idle (same test it uses to stand still)
            bool idle = senses.Target == null || motor.GiveUpTimer <= 0 || senses.PredictedTargetPos == EnemySenses.ResetPlayerPos;
            bool busy = motor.KnockbackSpeed > 0 || motor.Bashing || enemy.MobileUnit.IsPlayingOneShot()
                || (entityBehaviour != null && entityBehaviour.Entity != null && entityBehaviour.Entity.IsParalyzed);
            if (!idle || busy)
            {
                walking = false;
                restUntil = Time.time + UnityEngine.Random.Range(3f, 8f);
                return;
            }

            if (!walking)
            {
                if (Time.time < restUntil)
                    return;
                if (!PickDestination())
                {
                    legsLeft = 0;
                    restUntil = Time.time + UnityEngine.Random.Range(0.5f, 2f);
                    return;
                }
                walking = true;
                walkUntil = Time.time + 25f;
                progressFrom = transform.position;
                progressCheck = Time.time + 1.5f;
            }

            Walk();
        }

        void Walk()
        {
            Vector3 to = destination - transform.position;
            to.y = 0f;
            if (to.magnitude < 0.6f || Time.time > walkUntil)
            {
                Rest();
                return;
            }

            // Stuck: abandon this direction
            if (Time.time > progressCheck)
            {
                if (Vector3.Distance(progressFrom, transform.position) < 0.3f)
                {
                    Rest();
                    return;
                }
                progressFrom = transform.position;
                progressCheck = Time.time + 1.5f;
            }

            Vector3 way = to.normalized;

            // Shut door ahead: open it (audibly) unless locked
            RaycastHit hit;
            if (Physics.Raycast(transform.position, way, out hit, 1.3f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                DaggerfallActionDoor door = hit.collider.GetComponent<DaggerfallActionDoor>();
                if (door != null)
                {
                    if (door.IsLocked || door.IsMagicallyHeld)
                    {
                        Rest();
                        return;
                    }
                    if (door.IsClosed && !door.IsMoving)
                        door.ToggleDoor();
                    return;     // wait for it to swing open
                }
            }

            // Easy walk, facing the direction of travel
            float speed = (EntitySpeed() + PlayerSpeedChanger.dfWalkBase) * MeshReader.GlobalScale * 0.7f;
            transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(way, Vector3.up), 240f * Time.fixedDeltaTime);
            controller.SimpleMove(transform.forward * speed);
        }

        float EntitySpeed()
        {
            return entityBehaviour != null && entityBehaviour.Entity != null ? entityBehaviour.Entity.Stats.LiveSpeed : 50f;
        }

        void Rest()
        {
            walking = false;
            if (legsLeft > 0)
            {
                // Continue the stroll
                legsLeft--;
                restUntil = Time.time + UnityEngine.Random.Range(0.3f, 1.2f);
            }
            else
            {
                restUntil = Time.time + UnityEngine.Random.Range(2f, 7f);
            }
        }

        // A point a few strides away reachable in a straight line: floor all the way, no drop, near home
        bool PickDestination()
        {
            Vector3 eye = transform.position + Vector3.up * 0.4f;
            Vector3 towardsHome = home - transform.position;
            towardsHome.y = 0f;
            bool farOut = towardsHome.magnitude > leash;

            // New stroll: own direction, a few legs
            bool newStroll = legsLeft <= 0 || heading == Vector3.zero;
            if (newStroll)
            {
                legsLeft = UnityEngine.Random.Range(minLegs, maxLegs + 1) - 1;
                heading = Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f) * Vector3.forward;
            }

            for (int attempt = 0; attempt < 16; attempt++)
            {
                Vector3 way;
                if (farOut && attempt < 6)
                    way = Quaternion.Euler(0f, UnityEngine.Random.Range(-50f, 50f), 0f) * towardsHome.normalized;
                else if (attempt < 8)
                    way = Quaternion.Euler(0f, UnityEngine.Random.Range(-legTurn, legTurn), 0f) * heading;
                else
                    way = Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f) * Vector3.forward;

                // Longer legs tried first; corridor ends cut them short anyway
                float length = UnityEngine.Random.Range(Mathf.Lerp(minLeg, maxLeg, 0.4f * (1f - attempt / 16f)), maxLeg);
                RaycastHit hit;
                if (Physics.Raycast(eye, way, out hit, length, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                {
                    // Door = pass-through; anything else = end of the line
                    if (hit.collider.GetComponent<DaggerfallActionDoor>() != null)
                        length = Mathf.Min(length, hit.distance + 2f);
                    else
                        length = hit.distance - 0.8f;
                }
                if (length < 4f)
                    continue;

                if (!FloorAllTheWay(transform.position, way, length))
                    continue;

                Vector3 end = transform.position + way * length;
                if (!farOut && Vector3.Distance(end, home) > leash)
                    continue;

                destination = end;
                heading = way;      // stroll bends to fit the available path
                return true;
            }
            return false;
        }

        static bool FloorAllTheWay(Vector3 from, Vector3 way, float length)
        {
            for (float along = 1f; along <= length; along += 1.25f)
            {
                Vector3 above = from + way * along + Vector3.up * 0.5f;
                RaycastHit hit;
                if (!Physics.Raycast(above, Vector3.down, out hit, 2.6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    return false;
                if (hit.normal.y < 0.7f)
                    return false;
            }
            return true;
        }
    }
}
