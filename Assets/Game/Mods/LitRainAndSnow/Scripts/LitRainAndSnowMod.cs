// Lit Rain and Snow
// Rain and snow are lit by their surroundings.
//
// Daggerfall Unity draws rain and snow with an unlit particle material: at midnight in a storm every drop
// shines as bright as at noon. This mod scales their colour by the light where the player stands - the sky
// (sun or moon, plus the hour's and the weather's ambient light, lightning included) and the player's own
// torch, which lights the nearest drops. Water always catches a little light, so they never vanish.
//
// Daggerfall: Iliac Bay Allies, the co-op build, has this built in. This mod notices it and stays out of
// its way.

using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Utility.ModSupport;
using DaggerfallWorkshop.Game.Utility.ModSupport.ModSettings;

namespace LitRainAndSnow
{
    public class LitRainAndSnowMod : MonoBehaviour
    {
        const float torchLight = 0.35f;
        const float checkSeconds = 0.2f;
        const float lightListSeconds = 3f;

        static Mod mod;
        static float darkest = 0.07f;       // never fully invisible

        float nextCheck, nextLightList;
        readonly List<Light> skyLights = new List<Light>();
        readonly Dictionary<ParticleSystem, ParticleSystem.MinMaxGradient> baseColours = new Dictionary<ParticleSystem, ParticleSystem.MinMaxGradient>();
        float applied = -1f;

        [Invoke(StateManager.StateTypes.Game, 0)]
        public static void Init(InitParams initParams)
        {
            mod = initParams.Mod;

            mod.LoadSettingsCallback = LoadSettings;
            mod.LoadSettings();

            if (AlliesBuildPresent())
            {
                Debug.Log("[Lit Rain and Snow] This game has its own lit weather (Daggerfall: Iliac Bay Allies). Staying out of its way.");
            }
            else
            {
                GameObject go = new GameObject(mod.Title);
                DontDestroyOnLoad(go);
                go.AddComponent<LitRainAndSnowMod>();
            }

            mod.IsReady = true;
        }

        static void LoadSettings(ModSettings settings, ModSettingsChange change)
        {
            darkest = Mathf.Clamp(settings.GetValue<float>("Look", "Darkest"), 0f, 0.5f);
        }

        // The co-op build's own copy of this (a class in the game's own code)
        static bool AlliesBuildPresent()
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.GetType("PlayerProxySync", false) != null)
                    return true;
            }
            return false;
        }

        void LateUpdate()
        {
            if (Time.unscaledTime < nextCheck || !GameManager.HasInstance || GameManager.Instance.PlayerObject == null)
                return;
            nextCheck = Time.unscaledTime + checkSeconds;

            PlayerWeather weather = GameManager.Instance.PlayerObject.GetComponent<PlayerWeather>();
            if (weather == null)
                return;
            bool raining = weather.RainParticles != null && weather.RainParticles.activeInHierarchy;
            bool snowing = weather.SnowParticles != null && weather.SnowParticles.activeInHierarchy;
            if (!raining && !snowing)
                return;

            float brightness = Brightness();
            if (Mathf.Abs(brightness - applied) < 0.02f)
                return;
            applied = brightness;

            if (raining)
                Apply(weather.RainParticles, brightness);
            if (snowing)
                Apply(weather.SnowParticles, brightness);
        }

        float Brightness()
        {
            if (Time.unscaledTime >= nextLightList)
            {
                nextLightList = Time.unscaledTime + lightListSeconds;
                skyLights.Clear();
                foreach (Light light in UnityEngine.Object.FindObjectsOfType<Light>())
                {
                    if (light.type == LightType.Directional)
                        skyLights.Add(light);
                }
            }

            float sky = 0f;
            foreach (Light light in skyLights)
            {
                if (light != null && light.enabled && light.gameObject.activeInHierarchy)
                    sky += light.intensity * light.color.grayscale;
            }
            float ambient = RenderSettings.ambientLight.grayscale * Mathf.Max(0.0001f, RenderSettings.ambientIntensity);

            float torch = 0f;
            EnablePlayerTorch playerTorch = GameManager.Instance.PlayerObject.GetComponent<EnablePlayerTorch>();
            if (playerTorch != null && playerTorch.PlayerTorch != null && playerTorch.PlayerTorch.activeInHierarchy)
                torch = torchLight;

            return Mathf.Clamp(sky * 0.85f + ambient * 1.5f + torch, darkest, 1f);
        }

        void Apply(GameObject root, float brightness)
        {
            foreach (ParticleSystem system in root.GetComponentsInChildren<ParticleSystem>(true))
            {
                ParticleSystem.MinMaxGradient original;
                if (!baseColours.TryGetValue(system, out original))
                {
                    original = system.main.startColor;
                    baseColours[system] = original;
                }

                ParticleSystem.MainModule main = system.main;
                switch (original.mode)
                {
                    case ParticleSystemGradientMode.Color:
                        main.startColor = Scale(original.color, brightness);
                        break;
                    case ParticleSystemGradientMode.TwoColors:
                        main.startColor = new ParticleSystem.MinMaxGradient(Scale(original.colorMin, brightness), Scale(original.colorMax, brightness));
                        break;
                }
            }
        }

        // Darker, not more transparent
        static Color Scale(Color colour, float brightness)
        {
            return new Color(colour.r * brightness, colour.g * brightness, colour.b * brightness, colour.a);
        }
    }
}
