using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Utility;
using DaggerfallWorkshop.Utility.AssetInjection;

namespace CoopMod
{
    // Lights in motion: a thrown torch in the air (Handheld Torches), a tossed burning flare
    // (First-Person-Lighting). Thrower's game runs the real object and reports its position several times a
    // second; other games in the place show a stand-in - same sprite where available, light of same colour
    // and range.
    //
    // Host keeps nothing: flights last moments, and a landed torch is shared as a normal dropped torch
    // (see TickDrops).
    public static partial class CoopLights
    {
        const byte MsgFly = 9;          // both ways: flight id, sprite, light, position
        const byte MsgFlyEnd = 10;      // both ways: flight id

        const float FlightLookInterval = 0.08f;     // flights already known are reported this often
        const float FlightSearchInterval = 0.25f;   // looking for new ones: a search of the whole scene for each mod
        const float FlightHeartbeat = 0.5f;     // still lights are re-reported this often
        const float FlightSilence = 1.5f;       // silent this long = gone

        // Flying-light class names used by the mods
        static readonly string[] flightTypeNames = { "HandheldTorchesProjectile", "FirstPersonLighting.LitFlare" };
        static readonly List<Type> flightTypes = new List<Type>();
        static bool flightTypesSearched;

        class Outgoing
        {
            public uint Id;
            public bool Sent;
            public Vector3 SentPosition;
            public float SentAt;
            public Component Source;    // the mod's flying-light component; gone when it landed
        }

        class Incoming
        {
            public GameObject Visual;
            public Light Light;
            public Vector3 Target;
            public float HeardAt;
        }

        static readonly Dictionary<GameObject, Outgoing> outgoing = new Dictionary<GameObject, Outgoing>();
        static readonly Dictionary<ulong, Incoming> incoming = new Dictionary<ulong, Incoming>();
        static readonly List<GameObject> scratchObjects = new List<GameObject>();
        static readonly List<ulong> scratchKeys = new List<ulong>();
        static uint nextFlightId = 1;
        static float nextFlightLook;
        static float nextFlightSearch;

        static void ForgetFlights()
        {
            outgoing.Clear();
            foreach (Incoming flight in incoming.Values)
            {
                if (flight.Visual != null)
                    UnityEngine.Object.Destroy(flight.Visual);
            }
            incoming.Clear();
        }

        static void FindFlightTypes()
        {
            if (flightTypesSearched)
                return;
            flightTypesSearched = true;

            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                foreach (string name in flightTypeNames)
                {
                    Type type = assembly.GetType(name, false);
                    if (type != null && !flightTypes.Contains(type))
                        flightTypes.Add(type);
                }
            }
        }

        // Every frame
        static void TickFlights(CoopWorldState world, string area)
        {
            float now = Time.unscaledTime;

            // Others' lights: glide to their last reported position; drop silent ones
            if (incoming.Count > 0)
            {
                scratchKeys.Clear();
                foreach (KeyValuePair<ulong, Incoming> flight in incoming)
                {
                    Incoming one = flight.Value;
                    if (one.Visual == null || now - one.HeardAt > FlightSilence)
                    {
                        scratchKeys.Add(flight.Key);
                        continue;
                    }
                    Transform t = one.Visual.transform;
                    t.position = Vector3.Lerp(t.position, one.Target, 1f - Mathf.Exp(-18f * Time.unscaledDeltaTime));
                }
                foreach (ulong key in scratchKeys)
                {
                    if (incoming[key].Visual != null)
                        UnityEngine.Object.Destroy(incoming[key].Visual);
                    incoming.Remove(key);
                }
            }

            // This player's own
            FindFlightTypes();
            if (flightTypes.Count == 0 || now < nextFlightLook)
                return;
            nextFlightLook = now + FlightLookInterval;

            // New flights: finding them goes through every object in the scene, so not every time (a thrown light
            // is noticed within a quarter second)
            if (now >= nextFlightSearch)
            {
                nextFlightSearch = now + FlightSearchInterval;
                foreach (Type type in flightTypes)
                {
                    foreach (UnityEngine.Object found in UnityEngine.Object.FindObjectsOfType(type))
                    {
                        Component component = found as Component;
                        if (component == null)
                            continue;

                        GameObject thing = component.gameObject;
                        Outgoing known;
                        if (!outgoing.TryGetValue(thing, out known))
                            outgoing[thing] = known = new Outgoing { Id = nextFlightId++ };
                        known.Source = component;
                    }
                }
            }

            // Every flight this game is running, reported as often as before
            foreach (KeyValuePair<GameObject, Outgoing> entry in outgoing)
            {
                GameObject thing = entry.Key;
                Outgoing flight = entry.Value;
                if (thing == null || flight.Source == null || !thing.activeInHierarchy)
                    continue;

                Vector3 position = thing.transform.position;
                if (flight.Sent && (position - flight.SentPosition).sqrMagnitude < 0.0009f && now - flight.SentAt < FlightHeartbeat)
                    continue;

                flight.Sent = true;
                flight.SentPosition = position;
                flight.SentAt = now;

                // Appearance sent every time, so late arrivals see it too
                int archive = 0, record = 0;
                DaggerfallBillboard billboard = thing.GetComponent<DaggerfallBillboard>();
                if (billboard != null)
                {
                    archive = billboard.Summary.Archive;
                    record = billboard.Summary.Record;
                }

                Light light = thing.GetComponentInChildren<Light>();
                bool lit = light != null && light.enabled && light.gameObject.activeInHierarchy;
                Color32 colour = lit ? (Color32)light.color : new Color32(0, 0, 0, 255);
                float range = lit ? light.range : 0f;
                float intensity = lit ? light.intensity : 0f;

                uint id = flight.Id;
                Send(world, MsgFly, area, w =>
                {
                    w.Write(id);
                    w.Write(archive);
                    w.Write(record);
                    w.Write(colour.r);
                    w.Write(colour.g);
                    w.Write(colour.b);
                    w.Write(range);
                    w.Write(intensity);
                    WriteVector(w, position);
                });
            }

            // Landed, burnt out, or set something alight
            if (outgoing.Count == 0)
                return;
            scratchObjects.Clear();
            foreach (KeyValuePair<GameObject, Outgoing> flight in outgoing)
            {
                if (flight.Key == null)
                    scratchObjects.Add(flight.Key);
            }
            foreach (GameObject gone in scratchObjects)
            {
                uint id = outgoing[gone].Id;
                outgoing.Remove(gone);
                Send(world, MsgFlyEnd, area, w => w.Write(id));
            }
        }

        static void ClientFlight(byte kind, uint sender, BinaryReader reader)
        {
            uint id = reader.ReadUInt32();
            ulong key = ((ulong)sender << 32) | id;

            Incoming flight;
            incoming.TryGetValue(key, out flight);

            if (kind == MsgFlyEnd)
            {
                if (flight != null && flight.Visual != null)
                    UnityEngine.Object.Destroy(flight.Visual);
                incoming.Remove(key);
                return;
            }

            int archive = reader.ReadInt32();
            int record = reader.ReadInt32();
            Color32 colour = new Color32(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), 255);
            float range = reader.ReadSingle();
            float intensity = reader.ReadSingle();
            Vector3 position = ReadVector(reader);

            if (flight == null || flight.Visual == null)
            {
                flight = new Incoming();
                flight.Visual = MakeFlightVisual(archive, record);
                flight.Visual.transform.position = position;
                incoming[key] = flight;
            }

            flight.Target = position;
            flight.HeardAt = Time.unscaledTime;

            if (range > 0f)
            {
                if (flight.Light == null)
                {
                    GameObject glow = new GameObject("Light");
                    glow.transform.SetParent(flight.Visual.transform, false);
                    glow.transform.localPosition = new Vector3(0f, 0.3f, 0f);
                    flight.Light = glow.AddComponent<Light>();
                    flight.Light.type = LightType.Point;
                    flight.Light.shadows = LightShadows.None;
                }
                flight.Light.enabled = true;
                flight.Light.color = colour;
                flight.Light.range = range;
                flight.Light.intensity = intensity;
            }
            else if (flight.Light != null)
            {
                flight.Light.enabled = false;
            }
        }

        static GameObject MakeFlightVisual(int archive, int record)
        {
            GameObject visual = null;

            // Own sprite where this game has it (mod sprites need the mod)
            if (archive > 0)
            {
                try
                {
                    Texture2D sprite;
                    bool stock = archive < 512;
                    if (stock || TextureReplacement.TryImportTexture(archive, record, 0, out sprite))
                        visual = GameObjectHelper.CreateDaggerfallBillboardGameObject(archive, record, null);
                }
                catch (Exception)
                {
                    visual = null;
                }
            }

            if (visual == null)
                visual = new GameObject();
            visual.name = "Co-op flying light";

            // Visual only: must not block arrows, spells or clicks
            foreach (Collider collider in visual.GetComponentsInChildren<Collider>())
                collider.enabled = false;
            int layer = LayerMask.NameToLayer("Ignore Raycast");
            if (layer >= 0)
                visual.layer = layer;

            return visual;
        }
    }
}
