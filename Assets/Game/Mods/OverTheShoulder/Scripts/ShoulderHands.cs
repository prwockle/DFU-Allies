// Over The Shoulder View - the first-person hands.
//
// With the camera behind the player the hands, weapon and shield that Daggerfall draws on the screen have to
// go. Stock Daggerfall draws two things (the weapon, and the hands of a spell being cast) and neither has an
// off switch the mod could use without breaking something, so:
//
//  - The weapon is shrunk to nothing through the Scale it offers to mods. The game puts that back every frame,
//    so it is set again each frame, after everything else has run and before the screen is drawn.
//  - The spell hands have their pictures swapped for a clear one while the view is on; the casting itself
//    carries on as usual.
//
// Mods that draw first-person art of their own are put away too, found by name with reflection (a mod that
// isn't there, or looks different, is left alone):
//
//  - Weapon Widget (FPSWeaponClone): its own copy of the weapon, with a ShowWeapon switch.
//  - Shield Widget: the shield on the left, with a flag for third-person cameras.
//  - Handheld Torches: the torch in hand, same kind of flag.
//  - Readied Spellcasting Hands: both hands while a spell is ready (no switch: its script is turned off).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using DaggerfallWorkshop.Game;

namespace OverTheShoulder
{
    public static class ShoulderHands
    {
        class Target
        {
            public string TypeName;
            public string Field;
            public bool HiddenValue;

            public Target(string typeName, string field, bool hiddenValue)
            {
                TypeName = typeName;
                Field = field;
                HiddenValue = hiddenValue;
            }
        }

        // A setting of another mod that was changed, and what it was
        class Switched
        {
            public UnityEngine.Object Owner;
            public FieldInfo Field;
            public bool Was;
        }

        // A spell hand picture that was swapped for the clear one
        class Swapped
        {
            public Array Records;
            public int Index;
            public Texture2D Original;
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
        static readonly List<Swapped> swapped = new List<Swapped>();
        static Texture2D clear;
        static FieldInfo castAnims;
        static FieldInfo pictureField;
        static bool castAnimsSearched;

        // Call every frame the player is in the game: only a change does the heavy work
        public static void Apply(bool hide)
        {
            if (hide == hidden)
                return;
            hidden = hide;

            try
            {
                if (hide)
                {
                    Application.onBeforeRender += BeforeRender;
                    HideOtherMods();
                }
                else
                {
                    Application.onBeforeRender -= BeforeRender;
                    ShowOtherMods();
                    RestoreSpellHands();
                    RestoreWeapon();
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Over The Shoulder] Hands: " + e.Message);
            }
        }

        // After every Update and LateUpdate, before anything is drawn
        static void BeforeRender()
        {
            if (!hidden || !GameManager.HasInstance)
                return;

            try
            {
                WeaponManager weapons = GameManager.Instance.WeaponManager;
                if (weapons != null && weapons.ScreenWeapon != null)
                    weapons.ScreenWeapon.Scale = Vector2.zero;

                ClearSpellHands();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Over The Shoulder] Hands: " + e.Message);
                Application.onBeforeRender -= BeforeRender;
            }
        }

        static void RestoreWeapon()
        {
            if (!GameManager.HasInstance)
                return;
            WeaponManager weapons = GameManager.Instance.WeaponManager;
            if (weapons != null && weapons.ScreenWeapon != null)
                weapons.ScreenWeapon.Scale = Vector2.one;
        }

        // ---- spell hands ----

        // Every casting picture the game has loaded so far (more come with each element first cast)
        static void ClearSpellHands()
        {
            if (!castAnimsSearched)
            {
                castAnimsSearched = true;
                castAnims = typeof(FPSSpellCasting).GetField("castAnims", any);
                if (castAnims == null)
                    Debug.LogWarning("[Over The Shoulder] Spell hands could not be found: they will show while casting.");
            }

            FPSSpellCasting casting = GameManager.Instance.PlayerSpellCasting;
            if (castAnims == null || casting == null)
                return;

            IDictionary all = castAnims.GetValue(casting) as IDictionary;
            if (all == null)
                return;

            if (clear == null)
            {
                clear = new Texture2D(1, 1, TextureFormat.ARGB32, false);
                clear.SetPixel(0, 0, new Color(0f, 0f, 0f, 0f));
                clear.Apply(false, true);
            }

            foreach (DictionaryEntry entry in all)
            {
                Array records = entry.Value as Array;
                if (records == null)
                    continue;

                for (int i = 0; i < records.Length; i++)
                {
                    object record = records.GetValue(i);
                    if (pictureField == null)
                        pictureField = record.GetType().GetField("Texture");
                    if (pictureField == null)
                        return;

                    Texture2D current = pictureField.GetValue(record) as Texture2D;
                    if (current == null || current == clear)
                        continue;

                    Swapped done = new Swapped();
                    done.Records = records;
                    done.Index = i;
                    done.Original = current;
                    swapped.Add(done);

                    pictureField.SetValue(record, clear);
                    records.SetValue(record, i);
                }
            }
        }

        static void RestoreSpellHands()
        {
            foreach (Swapped done in swapped)
            {
                object record = done.Records.GetValue(done.Index);
                if (pictureField != null)
                {
                    pictureField.SetValue(record, done.Original);
                    done.Records.SetValue(record, done.Index);
                }
            }
            swapped.Clear();
        }

        // ---- other mods ----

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

        static void HideOtherMods()
        {
            switched.Clear();
            turnedOff.Clear();

            foreach (Target target in targets)
            {
                Type type = FindType(target.TypeName);
                if (type == null || !typeof(UnityEngine.Object).IsAssignableFrom(type))
                    continue;

                FieldInfo field = type.GetField(target.Field, any);
                if (field == null || field.FieldType != typeof(bool))
                    continue;

                foreach (UnityEngine.Object owner in UnityEngine.Object.FindObjectsOfType(type))
                {
                    Switched entry = new Switched();
                    entry.Owner = owner;
                    entry.Field = field;
                    entry.Was = (bool)field.GetValue(owner);
                    switched.Add(entry);
                    field.SetValue(owner, target.HiddenValue);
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

            Debug.Log("[Over The Shoulder] Put away " + switched.Count + " first-person drawer(s) from other mods, turned off " + turnedOff.Count);
        }

        static void ShowOtherMods()
        {
            foreach (Switched entry in switched)
            {
                if (entry.Owner != null)
                    entry.Field.SetValue(entry.Owner, entry.Was);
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
