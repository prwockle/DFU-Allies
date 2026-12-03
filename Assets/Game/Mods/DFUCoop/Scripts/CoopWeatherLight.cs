using System.Collections.Generic;
using UnityEngine;
using DaggerfallWorkshop.Game;

namespace CoopMod
{
    // Rain and snow lit by their surroundings.
    //
    // DFU draws rain/snow with an unlit particle material: at midnight in a storm every drop shines like noon.
    // Scale their colour by the light where the player stands - sky (sun or moon, plus the hour/weather
    // ambient, lightning included) and the player's own torch, which lights the nearest drops.
    public static class CoopWeatherLight
    {
        const float darkest = 0.07f;        // never fully invisible: water always catches a little light
        const float torchLight = 0.35f;
        const float checkSeconds = 0.2f;
        const float lightListSeconds = 3f;

        static float nextCheck, nextLightList;
        static readonly List<Light> skyLights = new List<Light>();
        static readonly Dictionary<ParticleSystem, ParticleSystem.MinMaxGradient> baseColours = new Dictionary<ParticleSystem, ParticleSystem.MinMaxGradient>();
        static float applied = -1f;

        // Every frame (from CoopMods.LateTick)
        public static void Tick()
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

        static float Brightness()
        {
            if (Time.unscaledTime >= nextLightList)
            {
                nextLightList = Time.unscaledTime + lightListSeconds;
                skyLights.Clear();
                foreach (Light light in Object.FindObjectsOfType<Light>())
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

        static void Apply(GameObject root, float brightness)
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
