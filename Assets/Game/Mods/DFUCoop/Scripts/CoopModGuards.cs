using System;
using System.Reflection;
using UnityEngine;
using DaggerfallConnect.Utility;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;

namespace CoopMod
{
    // Third-party mods that crash on something co-op does, caught from outside (their code untouched).
    //
    // Map Hours (v1.0): on every map position change it asks the current location's world model for its
    // dungeon name. After a random dungeon start the outside world (and that model) is never built, so it
    // throws - inside DFU's "map position changed" event. DFU then never records the new position and
    // re-raises the event every frame, and every listener after Map Hours never hears it. Its listener is
    // wrapped here: the throw is caught and the event continues.
    public static class CoopModGuards
    {
        static float nextLook;
        static bool mapHoursGuarded;

        // Every frame (from CoopMods.LateTick); searches for the mods for a while, then idles
        public static void Tick()
        {
            if (mapHoursGuarded || Time.unscaledTime < nextLook)
                return;
            nextLook = Time.unscaledTime + 3f;

            GuardMapHours();
        }

        static void GuardMapHours()
        {
            FieldInfo field = typeof(PlayerGPS).GetField("OnMapPixelChanged", BindingFlags.Static | BindingFlags.NonPublic);
            if (field == null)
            {
                mapHoursGuarded = true;     // unexpected game layout: leave it alone
                return;
            }

            PlayerGPS.OnMapPixelChangedEventHandler listeners = field.GetValue(null) as PlayerGPS.OnMapPixelChangedEventHandler;
            if (listeners == null)
                return;

            foreach (Delegate listener in listeners.GetInvocationList())
            {
                MethodInfo method = listener.Method;
                if (method == null || method.DeclaringType == null || method.DeclaringType.FullName != "MapHoursMod.MapHours")
                    continue;

                PlayerGPS.OnMapPixelChangedEventHandler original = (PlayerGPS.OnMapPixelChangedEventHandler)listener;
                PlayerGPS.OnMapPixelChanged -= original;
                PlayerGPS.OnMapPixelChanged += mapPixel =>
                {
                    try
                    {
                        original(mapPixel);
                    }
                    catch (Exception)
                    {
                        // Its opening-hours labels just skip this refresh
                    }
                };
                mapHoursGuarded = true;
                Debug.Log("[CoopModGuards] Map Hours found: its map listener is guarded.");
            }
        }
    }
}
