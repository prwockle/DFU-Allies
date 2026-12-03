using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;

namespace CoopMod
{
    // Outdoors, terrain can finish building after the player arrives: walking uphill into an unbuilt tile
    // drops them through. Periodically check the terrain under the player and put anyone well below it back on top.
    public static class CoopGroundGuard
    {
        const float checkInterval = 0.25f;

        // Feet this far under the surface = fell through (not just a dip)
        const float sunkDepth = 1.5f;

        static float nextCheck;

        // What counts as ground: everything but the players themselves and the map view
        static int solidMask = -1;
        public static int SolidMask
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

        // From the local player's Update
        public static void Tick()
        {
            if (Time.unscaledTime < nextCheck)
                return;
            nextCheck = Time.unscaledTime + checkInterval;

            if (!GameManager.HasInstance || GameManager.IsGamePaused || CoopSpawnRedirect.InPurgatory)
                return;
            GameManager game = GameManager.Instance;
            StreamingWorld world = game.StreamingWorld;
            if (world == null || !world.IsInit || world.IsRepositioningPlayer)
                return;
            if (game.PlayerEnterExit == null || game.PlayerEnterExit.IsPlayerInside || game.PlayerMotor == null)
                return;

            CharacterController controller = game.PlayerController;
            Transform player = game.PlayerObject.transform;
            Vector3 position = player.position;

            // Fell out of the world before its ground was built (or arrived beside someone in a spot that
            // wasn't): nothing at all underneath, the ground just above
            RaycastHit above;
            if (!Physics.Raycast(position, Vector3.down, 300f, SolidMask, QueryTriggerInteraction.Ignore)
                && Physics.Raycast(position, Vector3.up, out above, 80f, SolidMask, QueryTriggerInteraction.Ignore))
            {
                float half = controller != null ? controller.height * 0.5f : 0.9f;
                player.position = above.point + Vector3.up * (half * 1.3f);
                if (game.AcrobatMotor != null)
                    game.AcrobatMotor.ClearFallingDamage();
                Debug.Log($"[CoopGroundGuard] The player was below all ground at {position} - put on top at {player.position}.");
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
            Debug.Log($"[CoopGroundGuard] The player was {ground - feet:0.0} m under the ground at {position} - put back on top.");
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
