// Solid Ground
// Puts the player back on top of the ground if they fall through it.
//
// Outdoors, Daggerfall Unity can finish building the terrain after the player arrives: walking uphill into a
// tile that isn't built yet, or arriving from a fast travel onto a spot whose ground hasn't appeared, drops
// the player into the void. This mod checks a few times a second and, if the player
// is well under the surface (or under all ground, with ground just above), puts them back on top and forgets
// the fall, so it costs no health.
//
// Daggerfall: Iliac Bay Allies, the co-op build, has this built in. This mod notices it and stays out of
// its way.

using System;
using System.Reflection;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Utility.ModSupport;
using DaggerfallWorkshop.Game.Utility.ModSupport.ModSettings;

namespace SolidGround
{
    public class SolidGroundMod : MonoBehaviour
    {
        const float checkInterval = 0.25f;

        static Mod mod;

        // Feet this far under the surface = fell through (not just a dip)
        static float sunkDepth = 1.5f;

        float nextCheck;
        int solidMask = -1;

        [Invoke(StateManager.StateTypes.Game, 0)]
        public static void Init(InitParams initParams)
        {
            mod = initParams.Mod;

            mod.LoadSettingsCallback = LoadSettings;
            mod.LoadSettings();

            if (AlliesBuildPresent())
            {
                Debug.Log("[Solid Ground] This game has its own ground guard (Daggerfall: Iliac Bay Allies). Staying out of its way.");
            }
            else
            {
                GameObject go = new GameObject(mod.Title);
                DontDestroyOnLoad(go);
                go.AddComponent<SolidGroundMod>();
            }

            mod.IsReady = true;
        }

        static void LoadSettings(ModSettings settings, ModSettingsChange change)
        {
            sunkDepth = Mathf.Clamp(settings.GetValue<float>("Ground", "Depth"), 0.5f, 5f);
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

        // What counts as ground: everything but the player and the map view
        int SolidMask
        {
            get
            {
                if (solidMask == -1)
                {
                    solidMask = Physics.DefaultRaycastLayers;
                    foreach (string layerName in new[] { "Player", "Automap", "NoclipLayer" })
                    {
                        int layer = LayerMask.NameToLayer(layerName);
                        if (layer >= 0)
                            solidMask &= ~(1 << layer);
                    }
                }
                return solidMask;
            }
        }

        void Update()
        {
            if (Time.unscaledTime < nextCheck)
                return;
            nextCheck = Time.unscaledTime + checkInterval;

            if (!GameManager.HasInstance || GameManager.IsGamePaused)
                return;
            GameManager game = GameManager.Instance;
            StreamingWorld world = game.StreamingWorld;
            if (game.PlayerObject == null || world == null || !world.IsInit || world.IsRepositioningPlayer)
                return;
            if (game.PlayerEnterExit == null || game.PlayerEnterExit.IsPlayerInside || game.PlayerMotor == null)
                return;

            CharacterController controller = game.PlayerController;
            Transform player = game.PlayerObject.transform;
            Vector3 position = player.position;

            // Fell out of the world before its ground was built: nothing at all underneath, the ground just above
            RaycastHit above;
            if (!Physics.Raycast(position, Vector3.down, 300f, SolidMask, QueryTriggerInteraction.Ignore)
                && Physics.Raycast(position, Vector3.up, out above, 80f, SolidMask, QueryTriggerInteraction.Ignore))
            {
                float half = controller != null ? controller.height * 0.5f : 0.9f;
                player.position = above.point + Vector3.up * (half * 1.3f);
                if (game.AcrobatMotor != null)
                    game.AcrobatMotor.ClearFallingDamage();
                Debug.Log("[Solid Ground] The player was below all ground at " + position + " - put on top at " + player.position + ".");
                return;
            }

            float ground;
            if (!GroundUnder(position, out ground))
                return;

            float halfHeight = controller != null ? controller.height * 0.5f : 0.9f;
            float feet = position.y - halfHeight;
            if (feet > ground - sunkDepth)
                return;

            player.position = new Vector3(position.x, ground + halfHeight * 1.3f, position.z);
            if (game.AcrobatMotor != null)
                game.AcrobatMotor.ClearFallingDamage();
            Debug.Log("[Solid Ground] The player was " + (ground - feet).ToString("0.0") + " m under the ground at " + position + " - put back on top.");
        }

        // Terrain height under the point, if that tile is built
        static bool GroundUnder(Vector3 position, out float height)
        {
            height = 0f;
            foreach (Terrain terrain in Terrain.activeTerrains)
            {
                if (terrain == null || terrain.terrainData == null || !terrain.gameObject.activeInHierarchy)
                    continue;

                Vector3 origin = terrain.transform.position;
                Vector3 size = terrain.terrainData.size;
                if (position.x < origin.x || position.z < origin.z || position.x > origin.x + size.x || position.z > origin.z + size.z)
                    continue;

                height = terrain.SampleHeight(position) + origin.y;
                return true;
            }
            return false;
        }
    }
}
