using UnityEngine;
using Mirror;
using DaggerfallWorkshop.Game;

namespace CoopMod
{
    // On the local player object (or any always-active object). Finds the nearest downed OTHER player in
    // range and shows a REVIVE prompt; same activate key as the bonfire.
    public class DownedRevivePrompt : MonoBehaviour
    {
        public float ActivateDistance = 3f;

        // The search is done once a frame, here; drawing uses its answer
        private PlayerProxySync promptTarget;

        void Update()
        {
            PlayerProxySync target = FindNearestDownedProxy();
            promptTarget = target;
            if (target == null)
                return;

            if (InputManager.Instance.ActionStarted(InputManager.Actions.ActivateCenterObject))
                target.RequestRevive();
        }

        void OnGUI()
        {
            // (OnGUI also runs for layout and every mouse or key event: only the drawing one matters)
            if (Event.current.type != EventType.Repaint || promptTarget == null)
                return;

            // Just under the crosshair
            PlayerProxySync.DrawDaggerfallText("REVIVE", Screen.height * 0.52f, Screen.height * 0.032f, new Color(1f, 0.92f, 0.6f, 1f));
        }

        private PlayerProxySync FindNearestDownedProxy()
        {
            GameObject player = GameManager.Instance.PlayerObject;
            if (player == null || NetworkClient.localPlayer == null)
                return null;

            // Familiars can't revive, nor can a player who is down themselves
            if (CoopFamiliar.Active)
                return null;
            PlayerProxySync mine = CoopSkins.LocalProxy();
            if (mine != null && (mine.IsDowned || mine.IsAwaitingRespawn))
                return null;

            PlayerProxySync nearest = null;
            float nearestDist = ActivateDistance;

            // Use the proxies' own list; searching the scene every frame (several times while drawing) gets
            // expensive in a big modded city
            foreach (PlayerProxySync proxy in PlayerProxySync.AllPlayers)
            {
                if (proxy == null || proxy.isLocalPlayer || !proxy.IsDowned || proxy.IsAwaitingRespawn)
                    continue;

                float dist = Vector3.Distance(player.transform.position, proxy.transform.position);
                if (dist <= nearestDist)
                {
                    nearest = proxy;
                    nearestDist = dist;
                }
            }

            return nearest;
        }
    }
}
