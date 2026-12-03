using System.Collections;
using UnityEngine;
using Mirror;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Utility;

namespace CoopMod
{
    // On the Bonfire object. Player within ActivateDistance presses Activate (DFU's normal interact key).
    public class BonfireActivator : MonoBehaviour
    {
        public float ActivateDistance = 3f;

        // Seconds after a window closes before the bonfire takes a click again (the click that closed it
        // must not open it back up)
        const float clickBuffer = 3f;
        float lastWindowOpen = -100f;
        float nextHint;

        // DFU campfire (first room of Privateer's Hold): animated flat from the lights texture archive
        const int campfireArchive = 210;
        const int campfireRecord = 1;

        // A flat brings no light or sound of its own (the game's dungeon layout adds both)
        const float lightRange = 14f;
        const float lightIntensity = 1.3f;
        const float soundReach = 12f;
        Light glow;

        IEnumerator Start()
        {
            // DFU builds flats from game files at runtime (so a copy taken from a running game won't survive a
            // restart): wait until the files are available
            while (DaggerfallUnity.Instance == null || !DaggerfallUnity.Instance.IsReady)
                yield return null;

            // Place the fire where the placeholder sprite is, then hide the placeholder
            SpriteRenderer placeholder = GetComponent<SpriteRenderer>();
            Vector3 basePosition = transform.position;
            if (placeholder != null)
                basePosition = new Vector3(placeholder.bounds.center.x, placeholder.bounds.min.y, placeholder.bounds.center.z);

            // Sibling, not child: this object is stretched, and a child would be too
            GameObject fire = GameObjectHelper.CreateDaggerfallBillboardGameObject(campfireArchive, campfireRecord, transform.parent);
            fire.name = "Bonfire flames";

            // Flat origin is its centre: raise by half its height to sit on the ground
            Billboard billboard = fire.GetComponent<Billboard>();
            float height = billboard != null ? billboard.Summary.Size.y : 1f;
            // ...plus another half: the placeholder dips slightly below the floor
            fire.transform.position = basePosition + Vector3.up * height;

            if (placeholder != null)
                placeholder.enabled = false;

            AddGlow(fire);
            AddCrackle(fire);
        }

        void AddGlow(GameObject fire)
        {
            glow = fire.AddComponent<Light>();
            glow.type = LightType.Point;
            glow.color = new Color(1f, 0.62f, 0.32f);
            glow.range = lightRange;
            glow.intensity = lightIntensity;
            glow.shadows = LightShadows.Soft;
        }

        // As the game does for its own torches and fires
        void AddCrackle(GameObject fire)
        {
            DaggerfallAudioSource sound = fire.AddComponent<DaggerfallAudioSource>();
            sound.AudioSource.dopplerLevel = 0;
            sound.AudioSource.rolloffMode = AudioRolloffMode.Linear;
            sound.AudioSource.maxDistance = soundReach;
            sound.SetSound(SoundClips.Burning, AudioPresets.LoopIfPlayerNear);
        }

        void Update()
        {
            if (glow != null)
                glow.intensity = lightIntensity * (0.85f + 0.3f * Mathf.PerlinNoise(Time.time * 5f, 0.3f));

            GameObject player = GameManager.Instance.PlayerObject;
            if (player == null)
                return;

            // Purgatory stays loaded after leaving, and real-world coordinates can pass through the bonfire's spot
            if (!CoopSpawnRedirect.InPurgatory)
                return;

            // Start chosen, about to happen
            if (CoopSpawnHelper.Departing)
                return;

            if (DaggerfallUI.UIManager.WindowCount > 0 || GameManager.IsGamePaused)
                lastWindowOpen = Time.unscaledTime;

            float dist = Vector3.Distance(player.transform.position, transform.position);
            if (dist > ActivateDistance)
                return;

            bool buffering = Time.unscaledTime - lastWindowOpen < clickBuffer;
            if (!buffering && Time.unscaledTime >= nextHint && NetworkClient.localPlayer != null)
            {
                nextHint = Time.unscaledTime + 0.4f;
                KeyCode key = InputManager.Instance.GetBinding(InputManager.Actions.ActivateCenterObject);
                DaggerfallUI.SetMidScreenText("Press " + key + " at the bonfire to choose where to begin", 0.8f);
            }

            if (buffering || !InputManager.Instance.ActionStarted(InputManager.Actions.ActivateCenterObject))
                return;

            if (NetworkClient.localPlayer == null)
            {
                DaggerfallUI.Instance.PopupMessage("Host or join a session first.");
                return;
            }

            PlayerProxySync proxy = NetworkClient.localPlayer.GetComponent<PlayerProxySync>();
            if (proxy != null)
            {
                lastWindowOpen = Time.unscaledTime;
                proxy.RequestSpawnCheck();
            }
        }
    }
}
