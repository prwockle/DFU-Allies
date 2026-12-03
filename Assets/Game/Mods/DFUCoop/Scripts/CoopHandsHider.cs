using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace CoopMod
{
    // First-person hands, weapons and shields that other mods draw over the game on their own, not through
    // FPSWeapon: put away while the player sees their own body (vanity camera, shoulder view).
    //
    //  - Weapon Widget (FPSWeaponClone): its own copy of the first-person weapon, with a ShowWeapon switch.
    //  - Shield Widget: the shield on the left, with a flag for third-person cameras.
    //  - Handheld Torches: the torch in hand, same kind of flag.
    //  - Readied Spellcasting Hands: both hands while a spell is ready (no switch: its script is turned off).
    //
    // Found by name with reflection; a mod that isn't there, or looks different, is left alone.
    public static class CoopHandsHider
    {
        class Target
        {
            public string typeName;
            public string field;
            public bool hiddenValue;
            public Target(string typeName, string field, bool hiddenValue)
            {
                this.typeName = typeName;
                this.field = field;
                this.hiddenValue = hiddenValue;
            }
        }

        class Switched
        {
            public UnityEngine.Object owner;
            public FieldInfo field;
            public bool was;
        }

        const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        static readonly Target[] targets =
        {
            new Target("FPSWeaponClone", "ShowWeapon", false),
            new Target("ShieldWidget", "isInThirdPerson", true),
            new Target("HandheldTorches", "isInThirdPerson", true),
        };

        const string readiedHands = "DaggerfallWorkshop.Game.Modded_FPSSpellCasting_Ready";

        static bool hidden;
        static readonly List<Switched> switched = new List<Switched>();
        static readonly List<Behaviour> turnedOff = new List<Behaviour>();

        // Call every frame the player is in the game: only a change does anything
        public static void Apply(bool hide)
        {
            if (hide == hidden)
                return;
            hidden = hide;

            try
            {
                if (hide)
                    Hide();
                else
                    Show();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[CoopHandsHider] " + e.Message);
            }
        }

        static Type FindType(string name)
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type type = assembly.GetType(name, false);
                if (type != null)
                    return type;
            }
            return null;
        }

        static void Hide()
        {
            switched.Clear();
            turnedOff.Clear();

            foreach (Target target in targets)
            {
                Type type = FindType(target.typeName);
                if (type == null || !typeof(UnityEngine.Object).IsAssignableFrom(type))
                    continue;

                FieldInfo field = type.GetField(target.field, any);
                if (field == null || field.FieldType != typeof(bool))
                    continue;

                foreach (UnityEngine.Object owner in UnityEngine.Object.FindObjectsOfType(type))
                {
                    Switched entry = new Switched();
                    entry.owner = owner;
                    entry.field = field;
                    entry.was = (bool)field.GetValue(owner);
                    switched.Add(entry);
                    field.SetValue(owner, target.hiddenValue);
                }
            }

            Type readiedType = FindType(readiedHands);
            if (readiedType != null && typeof(Behaviour).IsAssignableFrom(readiedType))
            {
                foreach (UnityEngine.Object found in UnityEngine.Object.FindObjectsOfType(readiedType))
                {
                    Behaviour behaviour = found as Behaviour;
                    if (behaviour != null && behaviour.enabled)
                    {
                        behaviour.enabled = false;
                        turnedOff.Add(behaviour);
                    }
                }
            }

            Debug.Log("[CoopHandsHider] put away " + switched.Count + " first-person drawer(s) from other mods, turned off " + turnedOff.Count);
        }

        static void Show()
        {
            foreach (Switched entry in switched)
            {
                if (entry.owner != null)
                    entry.field.SetValue(entry.owner, entry.was);
            }
            switched.Clear();

            foreach (Behaviour behaviour in turnedOff)
            {
                if (behaviour != null)
                    behaviour.enabled = true;
            }
            turnedOff.Clear();
        }
    }
}
