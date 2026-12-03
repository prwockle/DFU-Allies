using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Serialization;

namespace CoopMod
{
    // Shared lights from two other mods. Neither mod is touched: watch what each does here, tell the
    // others, and replay the others' actions here through the mod's own routines.
    //
    //  - Handheld Torches: dropped/thrown torches and candles. Everyone in the place sees them where they
    //    land; gone for everyone when picked up. (In flight: CoopLights.Flights.)
    //  - Darker Dungeons: the dungeon's own torches, candles, lamps. First player in decides which are lit,
    //    out or taken; every douse, light and take after that is passed on.
    //
    // Hand-carried light isn't here: that's the proxy's torch light (PlayerProxySync).
    //
    // Host keeps the record per place for late arrivals.
    public static partial class CoopLights
    {
        public const byte Lit = 0;
        public const byte Doused = 1;
        public const byte Taken = 2;

        // Message kinds (CoopWorldState.CmdLightMsg / RpcLightMsg)
        const byte MsgDropsEnter = 1;       // client -> host: what's on the ground here?
        const byte MsgDropsState = 2;       // host -> one client: this
        const byte MsgDropAdd = 3;          // both ways
        const byte MsgDropRemove = 4;       // both ways
        const byte MsgLightsEnter = 5;      // client -> host: this dungeon's light states?
        const byte MsgLightsSeed = 6;       // host -> one client: nobody's been here, report; and the answer
        const byte MsgLightsState = 7;      // host -> one client: these
        const byte MsgLightSet = 8;         // both ways

        // ------------------------------------------------------------------
        // Host: the record
        // ------------------------------------------------------------------

        class Drop
        {
            public int template;
            public Vector3 position;
            public float time;      // burn time left when dropped
            public float stamp;     // drop time
        }

        static readonly Dictionary<string, Dictionary<uint, Drop>> serverDrops = new Dictionary<string, Dictionary<uint, Drop>>();
        static readonly Dictionary<string, Dictionary<Vector3Int, KeyValuePair<Vector3, byte>>> serverLights = new Dictionary<string, Dictionary<Vector3Int, KeyValuePair<Vector3, byte>>>();
        static uint nextDropId = 1;

        public static void ServerReset()
        {
            serverDrops.Clear();
            serverLights.Clear();
            serverStolen.Clear();
            nextDropId = 1;
        }

        public static void ServerMessage(CoopWorldState world, uint sender, byte kind, string area, byte[] data)
        {
            if (string.IsNullOrEmpty(area))
                return;

            try
            {
                using (BinaryReader reader = new BinaryReader(new MemoryStream(data ?? new byte[0])))
                {
                    switch (kind)
                    {
                        case MsgDropsEnter:
                            world.RpcLightMsg(sender, 0, MsgDropsState, area, PackDrops(area));
                            break;

                        case MsgDropAdd:
                        {
                            uint tag = reader.ReadUInt32();
                            Drop drop = new Drop { template = reader.ReadInt32(), position = ReadVector(reader), time = reader.ReadSingle(), stamp = Time.unscaledTime };
                            uint id = nextDropId++;

                            Dictionary<uint, Drop> drops;
                            if (!serverDrops.TryGetValue(area, out drops))
                                serverDrops[area] = drops = new Dictionary<uint, Drop>();
                            drops[id] = drop;

                            using (MemoryStream stream = new MemoryStream())
                            using (BinaryWriter writer = new BinaryWriter(stream))
                            {
                                writer.Write(id);
                                writer.Write(tag);
                                writer.Write(drop.template);
                                WriteVector(writer, drop.position);
                                writer.Write(drop.time);
                                writer.Flush();
                                world.RpcLightMsg(0, sender, MsgDropAdd, area, stream.ToArray());
                            }
                            break;
                        }

                        case MsgDropRemove:
                        {
                            uint id = reader.ReadUInt32();
                            foreach (Dictionary<uint, Drop> drops in serverDrops.Values)
                                drops.Remove(id);
                            world.RpcLightMsg(0, sender, MsgDropRemove, area, data);
                            break;
                        }

                        case MsgLightsEnter:
                            if (serverLights.ContainsKey(area))
                                world.RpcLightMsg(sender, 0, MsgLightsState, area, PackLights(area));
                            else
                                world.RpcLightMsg(sender, 0, MsgLightsSeed, area, new byte[0]);
                            break;

                        case MsgLightsSeed:
                        {
                            // Two players can arrive together; first answer wins, the other gets it
                            if (serverLights.ContainsKey(area))
                            {
                                world.RpcLightMsg(sender, 0, MsgLightsState, area, PackLights(area));
                                break;
                            }

                            Dictionary<Vector3Int, KeyValuePair<Vector3, byte>> lights = new Dictionary<Vector3Int, KeyValuePair<Vector3, byte>>();
                            int count = reader.ReadInt32();
                            for (int i = 0; i < count; i++)
                            {
                                Vector3 position = ReadVector(reader);
                                byte state = reader.ReadByte();
                                if (state != Lit)
                                    lights[KeyOf(position)] = new KeyValuePair<Vector3, byte>(position, state);
                            }
                            serverLights[area] = lights;
                            break;
                        }

                        // Kleptomania thefts (see CoopLights.Stolen.cs)
                        case MsgStolenEnter:
                        case MsgStolenAdd:
                            ServerStolen(world, sender, kind, area, reader, data);
                            break;

                        // Lights in flight: passed straight on (see CoopLights.Flights.cs)
                        case MsgFly:
                        case MsgFlyEnd:
                            world.RpcLightMsg(0, sender, kind, area, data);
                            break;

                        case MsgLightSet:
                        {
                            Dictionary<Vector3Int, KeyValuePair<Vector3, byte>> lights;
                            if (!serverLights.TryGetValue(area, out lights))
                                break;

                            Vector3 position = ReadVector(reader);
                            byte state = reader.ReadByte();
                            if (state == Lit)
                                lights.Remove(KeyOf(position));
                            else
                                lights[KeyOf(position)] = new KeyValuePair<Vector3, byte>(position, state);
                            world.RpcLightMsg(0, sender, MsgLightSet, area, data);
                            break;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[CoopLights] Host could not handle message " + kind + ": " + e.Message);
            }
        }

        static byte[] PackDrops(string area)
        {
            using (MemoryStream stream = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(stream))
            {
                List<KeyValuePair<uint, Drop>> here = new List<KeyValuePair<uint, Drop>>();
                foreach (KeyValuePair<string, Dictionary<uint, Drop>> place in serverDrops)
                {
                    if (!CoopEnemySync.SameArea(place.Key, area))
                        continue;
                    foreach (KeyValuePair<uint, Drop> drop in place.Value)
                    {
                        // Burnt out since
                        if (drop.Value.time - (Time.unscaledTime - drop.Value.stamp) > 1f)
                            here.Add(drop);
                    }
                }

                writer.Write(here.Count);
                foreach (KeyValuePair<uint, Drop> drop in here)
                {
                    writer.Write(drop.Key);
                    writer.Write(drop.Value.template);
                    WriteVector(writer, drop.Value.position);
                    writer.Write(drop.Value.time - (Time.unscaledTime - drop.Value.stamp));
                }
                writer.Flush();
                return stream.ToArray();
            }
        }

        static byte[] PackLights(string area)
        {
            using (MemoryStream stream = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(stream))
            {
                Dictionary<Vector3Int, KeyValuePair<Vector3, byte>> lights = serverLights[area];
                writer.Write(lights.Count);
                foreach (KeyValuePair<Vector3, byte> light in lights.Values)
                {
                    WriteVector(writer, light.Key);
                    writer.Write(light.Value);
                }
                writer.Flush();
                return stream.ToArray();
            }
        }

        // ------------------------------------------------------------------
        // Every player: this game
        // ------------------------------------------------------------------

        static bool hooked;
        static bool modsSearched;
        static float lastTransition = -100f;
        static string place = "";           // dungeon or building key, or "X" for outdoors
        static float nextPoll;

        // Handheld Torches
        static object torchMod;
        static List<GameObject> torchObjects;
        static List<float> torchTimes;
        static List<int> torchTemplates;
        static MethodInfo torchSpawn;
        static bool dropsAsked;
        static uint nextTag = 1;
        static readonly Dictionary<GameObject, uint> dropIds = new Dictionary<GameObject, uint>();      // 0 = not shared (yet)
        static readonly Dictionary<uint, GameObject> dropObjects = new Dictionary<uint, GameObject>();
        static readonly Dictionary<uint, GameObject> dropsPending = new Dictionary<uint, GameObject>(); // by tag, waiting for the host's id

        // Darker Dungeons
        static Type darkType;
        static FieldInfo darkDoused, darkTaken, darkCheck, darkSavedCheck;
        static MethodInfo darkDouse, darkLight, darkTake;
        static bool lightsAsked;
        static bool lightsAgreed;
        static readonly Dictionary<Vector3Int, GameObject> lightObjects = new Dictionary<Vector3Int, GameObject>();
        static Dictionary<Vector3Int, byte> lightsKnown = new Dictionary<Vector3Int, byte>();

        const string lightNamePrefix = "DaggerfallBillboard [TEXTURE.210,";

        static void Hook()
        {
            if (hooked)
                return;
            hooked = true;

            PlayerEnterExit.OnTransitionInterior += OnTransition;
            PlayerEnterExit.OnTransitionExterior += OnTransition;
            PlayerEnterExit.OnTransitionDungeonInterior += OnTransition;
            PlayerEnterExit.OnTransitionDungeonExterior += OnTransition;
            SaveLoadManager.OnStartLoad += (saveData) => Forget();
            SaveLoadManager.OnLoad += (saveData) => Forget();
        }

        static void OnTransition(PlayerEnterExit.TransitionEventArgs args)
        {
            Forget();
        }

        // Mods reset on every place change and load; so does this
        static void Forget()
        {
            lastTransition = Time.unscaledTime;
            dropsAsked = false;
            dropIds.Clear();
            dropObjects.Clear();
            dropsPending.Clear();
            lightsAsked = false;
            lightsAgreed = false;
            lightObjects.Clear();
            lightsKnown.Clear();
            ForgetFlights();
            ForgetStolen();
        }

        public static void ClientReset()
        {
            Forget();
            place = "";
        }

        static void FindMods()
        {
            if (modsSearched)
                return;
            modsSearched = true;

            const BindingFlags any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type torchType = null;
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (torchType == null)
                    torchType = assembly.GetType("HandheldTorches", false);
                if (darkType == null)
                    darkType = assembly.GetType("DarkerDungeons.DarkerDungeons", false);
            }

            try
            {
                if (torchType != null)
                {
                    FieldInfo instance = torchType.GetField("Instance", any);
                    torchMod = instance != null ? instance.GetValue(null) : null;
                    if (torchMod != null)
                    {
                        torchObjects = torchType.GetField("billboardsObject", any).GetValue(torchMod) as List<GameObject>;
                        torchTimes = torchType.GetField("billboardsTime", any).GetValue(torchMod) as List<float>;
                        torchTemplates = torchType.GetField("billboardsItemTemplateIndex", any).GetValue(torchMod) as List<int>;
                        torchSpawn = torchType.GetMethod("SpawnLightSource", any, null, new[] { typeof(int), typeof(Vector3), typeof(float) }, null);
                    }
                    if (torchObjects == null || torchTimes == null || torchTemplates == null || torchSpawn == null)
                        torchMod = null;
                    Debug.Log("[CoopLights] Handheld Torches " + (torchMod != null ? "found: dropped lights are shared." : "found, but not in a form this build knows."));
                }
            }
            catch (Exception e)
            {
                torchMod = null;
                Debug.LogWarning("[CoopLights] Handheld Torches: " + e.Message);
            }

            try
            {
                if (darkType != null)
                {
                    darkDoused = darkType.GetField("dousedLightsPos", any);
                    darkTaken = darkType.GetField("deactivatedLightsPos", any);
                    darkCheck = darkType.GetField("lightCheck", any);
                    darkSavedCheck = darkType.GetField("savedLightCheck", any);
                    darkDouse = darkType.GetMethod("DouseLight", any, null, new[] { typeof(GameObject) }, null);
                    darkLight = darkType.GetMethod("LightLight", any, null, new[] { typeof(GameObject) }, null);
                    darkTake = darkType.GetMethod("DeactivateLight", any, null, new[] { typeof(GameObject) }, null);
                    if (darkDoused == null || darkTaken == null || darkCheck == null || darkSavedCheck == null
                        || darkDouse == null || darkLight == null || darkTake == null)
                        darkType = null;
                    Debug.Log("[CoopLights] Darker Dungeons " + (darkType != null ? "found: dungeon lights are shared." : "found, but not in a form this build knows."));
                }
            }
            catch (Exception e)
            {
                darkType = null;
                Debug.LogWarning("[CoopLights] Darker Dungeons: " + e.Message);
            }
        }

        // Every frame, every game
        public static void Tick(CoopWorldState world)
        {
            if (world == null || !GameManager.HasInstance)
                return;

            Hook();

            string area = CoopEnemySync.ComputeAreaKey();
            string now = CoopEnemySync.IsExteriorKey(area) ? "X" : area;
            if (now != place)
            {
                place = now;
                Forget();
            }
            if (place.Length == 0)
                return;

            // All mods are running once anyone is in the world
            FindMods();

            try
            {
                TickFlights(world, area);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[CoopLights] Sharing lights in flight stopped: " + e);
                flightTypes.Clear();
                ForgetFlights();
            }

            if (CoopEnemySync.IsDungeonKey(place) || CoopEnemySync.IsBuildingKey(place))
            {
                try
                {
                    TickStolen(world, area, Time.unscaledTime - lastTransition > 1.5f && !SaveLoadManager.Instance.LoadInProgress
                        && !GameManager.Instance.PlayerEnterExit.IsRespawning);
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[CoopLights] Sharing stolen things stopped: " + e);
                    theftMarkerType = null;
                }
            }

            if (torchMod == null && darkType == null)
                return;

            // Let the place change finish and the mods do their arrival work
            bool settled = Time.unscaledTime - lastTransition > 1.5f
                && !SaveLoadManager.Instance.LoadInProgress
                && !GameManager.Instance.PlayerEnterExit.IsRespawning
                && !(GameManager.Instance.StreamingWorld != null && GameManager.Instance.StreamingWorld.IsInit && !GameManager.Instance.StreamingWorld.suppressWorld);

            try
            {
                if (torchMod != null)
                    TickDrops(world, area, settled);
                if (darkType != null && CoopEnemySync.IsDungeonKey(place))
                    TickLights(world, area, settled);
            }
            catch (Exception e)
            {
                // Unrecognised mod layout: stop touching it
                Debug.LogWarning("[CoopLights] Sharing lights stopped: " + e);
                torchMod = null;
                darkType = null;
            }
        }

        public static void ClientMessage(CoopWorldState world, uint target, uint sender, byte kind, string area, byte[] data)
        {
            uint me = Mirror.NetworkClient.localPlayer != null ? Mirror.NetworkClient.localPlayer.netId : 0;
            if (target != 0 && target != me)
                return;
            if (!CoopEnemySync.SameArea(area, CoopEnemySync.ComputeAreaKey()))
                return;

            try
            {
                using (BinaryReader reader = new BinaryReader(new MemoryStream(data ?? new byte[0])))
                {
                    switch (kind)
                    {
                        case MsgDropsState:
                        {
                            int count = reader.ReadInt32();
                            for (int i = 0; i < count; i++)
                            {
                                uint id = reader.ReadUInt32();
                                int template = reader.ReadInt32();
                                Vector3 position = ReadVector(reader);
                                float time = reader.ReadSingle();
                                SpawnDrop(id, template, position, time);
                            }
                            break;
                        }

                        case MsgDropAdd:
                        {
                            uint id = reader.ReadUInt32();
                            uint tag = reader.ReadUInt32();
                            int template = reader.ReadInt32();
                            Vector3 position = ReadVector(reader);
                            float time = reader.ReadSingle();

                            if (sender != me)
                            {
                                SpawnDrop(id, template, position, time);
                                break;
                            }

                            // Host's id for the one this player put down
                            GameObject mine;
                            if (dropsPending.TryGetValue(tag, out mine))
                            {
                                dropsPending.Remove(tag);
                                if (mine != null)
                                {
                                    dropIds[mine] = id;
                                    dropObjects[id] = mine;
                                }
                                else
                                    Send(world, MsgDropRemove, area, w => w.Write(id));     // already picked up again
                            }
                            break;
                        }

                        case MsgDropRemove:
                        {
                            uint id = reader.ReadUInt32();
                            GameObject drop;
                            if (sender == me || !dropObjects.TryGetValue(id, out drop))
                                break;

                            dropObjects.Remove(id);
                            if (drop == null)
                                break;
                            dropIds.Remove(drop);

                            // Remove it the way the mod does on pickup
                            int index = torchObjects != null ? torchObjects.IndexOf(drop) : -1;
                            if (index >= 0 && index < torchTemplates.Count && index < torchTimes.Count)
                            {
                                torchTemplates[index] = 0;
                                torchTimes[index] = -1f;
                            }
                            UnityEngine.Object.Destroy(drop);
                            break;
                        }

                        case MsgLightsSeed:
                        {
                            if (darkType == null || !LightsReady())
                            {
                                lightsAsked = false;    // not ready: ask again shortly
                                break;
                            }

                            // First here: this game's lights define the dungeon
                            lightsKnown = LocalLights();
                            lightsAgreed = true;
                            Send(world, MsgLightsSeed, area, w =>
                            {
                                w.Write(lightsKnown.Count);
                                foreach (KeyValuePair<Vector3Int, byte> light in lightsKnown)
                                {
                                    GameObject lightObject;
                                    WriteVector(w, lightObjects.TryGetValue(light.Key, out lightObject) && lightObject != null
                                        ? lightObject.transform.position : new Vector3(light.Key.x, light.Key.y, light.Key.z) / KeyScale);
                                    w.Write(light.Value);
                                }
                            });
                            break;
                        }

                        case MsgLightsState:
                        {
                            if (darkType == null || !LightsReady())
                            {
                                lightsAsked = false;
                                break;
                            }

                            Dictionary<Vector3Int, byte> wanted = new Dictionary<Vector3Int, byte>();
                            int count = reader.ReadInt32();
                            for (int i = 0; i < count; i++)
                            {
                                Vector3 position = ReadVector(reader);
                                wanted[KeyOf(position)] = reader.ReadByte();
                            }

                            Dictionary<Vector3Int, byte> have = LocalLights();
                            int changed = 0;
                            foreach (KeyValuePair<Vector3Int, GameObject> light in lightObjects)
                            {
                                byte to, from;
                                if (!wanted.TryGetValue(light.Key, out to))
                                    to = Lit;
                                if (!have.TryGetValue(light.Key, out from))
                                    from = Lit;
                                if (SetLight(light.Value, from, to))
                                    changed++;
                            }

                            // Record what this game actually shows (some lights refuse to change), so only later player
                            // actions get passed on
                            lightsKnown = LocalLights();
                            lightsAgreed = true;
                            Debug.Log("[CoopLights] Dungeon lights matched to the others': " + changed + " changed.");
                            break;
                        }

                        case MsgFly:
                        case MsgFlyEnd:
                            if (sender != me)
                                ClientFlight(kind, sender, reader);
                            break;

                        case MsgStolenState:
                        case MsgStolenAdd:
                            ClientStolen(kind, sender, sender == me, reader);
                            break;

                        case MsgLightSet:
                        {
                            if (sender == me || darkType == null || !lightsAgreed)
                                break;

                            Vector3 position = ReadVector(reader);
                            byte to = reader.ReadByte();
                            Vector3Int key = KeyOf(position);

                            GameObject lightObject;
                            if (!lightObjects.TryGetValue(key, out lightObject) || lightObject == null)
                                break;

                            Dictionary<Vector3Int, byte> have = LocalLights();
                            byte from;
                            if (!have.TryGetValue(key, out from))
                                from = Lit;
                            SetLight(lightObject, from, to);

                            have = LocalLights();
                            byte result;
                            if (have.TryGetValue(key, out result))
                                lightsKnown[key] = result;
                            else
                                lightsKnown.Remove(key);
                            break;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[CoopLights] Could not handle message " + kind + ": " + e.Message);
            }
        }

        // ------------------------------------------------------------------
        // Dropped and thrown torches (Handheld Torches)
        // ------------------------------------------------------------------

        static void TickDrops(CoopWorldState world, string area, bool settled)
        {
            if (!settled)
                return;

            if (!dropsAsked)
            {
                dropsAsked = true;

                // Already here = came with a load or predates the session: stays local
                for (int i = 0; i < torchObjects.Count; i++)
                {
                    if (torchObjects[i] != null && !dropIds.ContainsKey(torchObjects[i]))
                        dropIds[torchObjects[i]] = 0;
                }

                Send(world, MsgDropsEnter, area, null);
                return;
            }

            // Dropped or landed since last check
            for (int i = 0; i < torchObjects.Count; i++)
            {
                GameObject drop = torchObjects[i];
                if (drop == null || dropIds.ContainsKey(drop) || i >= torchTimes.Count || i >= torchTemplates.Count)
                    continue;

                uint tag = nextTag++;
                dropIds[drop] = 0;
                dropsPending[tag] = drop;

                int template = torchTemplates[i];
                Vector3 position = drop.transform.position;
                float time = torchTimes[i];
                Send(world, MsgDropAdd, area, w =>
                {
                    w.Write(tag);
                    w.Write(template);
                    WriteVector(w, position);
                    w.Write(time);
                });
            }

            // Picked up or burnt out
            List<uint> gone = null;
            foreach (KeyValuePair<uint, GameObject> drop in dropObjects)
            {
                if (drop.Value != null)
                    continue;
                if (gone == null)
                    gone = new List<uint>();
                gone.Add(drop.Key);
            }
            if (gone == null)
                return;

            foreach (uint id in gone)
            {
                uint removed = id;
                dropObjects.Remove(removed);
                Send(world, MsgDropRemove, area, w => w.Write(removed));
            }

            // Destroyed objects can't be keys: rebuild from what remains
            dropIds.Clear();
            foreach (KeyValuePair<uint, GameObject> drop in dropObjects)
                dropIds[drop.Value] = drop.Key;
            foreach (GameObject drop in torchObjects)
            {
                if (drop != null && !dropIds.ContainsKey(drop))
                    dropIds[drop] = 0;
            }
        }

        static void SpawnDrop(uint id, int template, Vector3 position, float time)
        {
            if (torchMod == null || dropObjects.ContainsKey(id) || time <= 0f)
                return;

            int before = torchObjects.Count;
            torchSpawn.Invoke(torchMod, new object[] { template, position, time });
            if (torchObjects.Count <= before)
                return;

            GameObject drop = torchObjects[torchObjects.Count - 1];
            if (drop == null)
                return;

            // Mod raises spawns by sprite height; sent position already includes it
            drop.transform.position = position;
            dropIds[drop] = id;
            dropObjects[id] = drop;
        }

        // ------------------------------------------------------------------
        // The dungeon's own lights (Darker Dungeons)
        // ------------------------------------------------------------------

        // Mod finished dousing (or restoring) this dungeon's lights
        static bool LightsReady()
        {
            return darkDoused.GetValue(null) != null && darkTaken.GetValue(null) != null
                && !(bool)darkCheck.GetValue(null) && !(bool)darkSavedCheck.GetValue(null);
        }

        static void TickLights(CoopWorldState world, string area, bool settled)
        {
            if (!settled || !GameManager.Instance.IsPlayingGame() || !LightsReady())
                return;

            if (!lightsAsked)
            {
                lightsAsked = true;
                lightsAgreed = false;

                // Every dungeon light, taken (disabled) ones included
                lightObjects.Clear();
                GameObject dungeon = GameManager.Instance.DungeonParent;
                if (dungeon != null)
                {
                    foreach (Transform child in dungeon.GetComponentsInChildren<Transform>(true))
                    {
                        if (child.name.StartsWith(lightNamePrefix))
                            lightObjects[KeyOf(child.position)] = child.gameObject;
                    }
                }

                Send(world, MsgLightsEnter, area, null);
                nextPoll = Time.unscaledTime + 0.5f;
                return;
            }

            if (!lightsAgreed || Time.unscaledTime < nextPoll)
                return;
            nextPoll = Time.unscaledTime + 0.3f;

            // Lights this player doused, lit or took since last check
            Dictionary<Vector3Int, byte> now = LocalLights();
            foreach (KeyValuePair<Vector3Int, GameObject> light in lightObjects)
            {
                byte before, after;
                if (!lightsKnown.TryGetValue(light.Key, out before))
                    before = Lit;
                if (!now.TryGetValue(light.Key, out after))
                    after = Lit;
                if (before == after || light.Value == null)
                    continue;

                Vector3 position = light.Value.transform.position;
                Send(world, MsgLightSet, area, w =>
                {
                    WriteVector(w, position);
                    w.Write(after);
                });
            }
            lightsKnown = now;
        }

        // Mod's state for local lights: out or taken (unlisted = burning)
        static Dictionary<Vector3Int, byte> LocalLights()
        {
            Dictionary<Vector3Int, byte> lights = new Dictionary<Vector3Int, byte>();
            List<Vector3> doused = darkDoused.GetValue(null) as List<Vector3>;
            List<Vector3> taken = darkTaken.GetValue(null) as List<Vector3>;
            if (doused != null)
            {
                foreach (Vector3 position in doused)
                    lights[KeyOf(position)] = Doused;
            }
            if (taken != null)
            {
                foreach (Vector3 position in taken)
                    lights[KeyOf(position)] = Taken;
            }
            return lights;
        }

        // Change one light via the mod's own routines. true if anything changed.
        static bool SetLight(GameObject light, byte from, byte to)
        {
            if (light == null || from == to)
                return false;

            object[] arguments = { light };
            if (to == Taken)
            {
                darkTake.Invoke(null, arguments);
                return true;
            }

            Vector3Int key = KeyOf(light.transform.position);
            if (from == Taken)
            {
                // Back on the wall
                light.SetActive(true);
                List<Vector3> taken = darkTaken.GetValue(null) as List<Vector3>;
                if (taken != null)
                    taken.RemoveAll(position => KeyOf(position) == key);
            }

            List<Vector3> doused = darkDoused.GetValue(null) as List<Vector3>;
            bool isOut = doused != null && doused.Exists(position => KeyOf(position) == key);
            if (to == Doused && !isOut)
                darkDouse.Invoke(null, arguments);
            else if (to == Lit)
                darkLight.Invoke(null, arguments);
            return true;
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        const float KeyScale = 20f;     // lights distinguished to 5 cm

        static Vector3Int KeyOf(Vector3 position)
        {
            return new Vector3Int(Mathf.RoundToInt(position.x * KeyScale), Mathf.RoundToInt(position.y * KeyScale), Mathf.RoundToInt(position.z * KeyScale));
        }

        static void Send(CoopWorldState world, byte kind, string area, Action<BinaryWriter> write)
        {
            uint me = Mirror.NetworkClient.localPlayer != null ? Mirror.NetworkClient.localPlayer.netId : 0;
            if (me == 0)
                return;

            using (MemoryStream stream = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(stream))
            {
                if (write != null)
                    write(writer);
                writer.Flush();
                world.CmdLightMsg(me, kind, area, stream.ToArray());
            }
        }

        static void WriteVector(BinaryWriter writer, Vector3 value)
        {
            writer.Write(value.x);
            writer.Write(value.y);
            writer.Write(value.z);
        }

        static Vector3 ReadVector(BinaryReader reader)
        {
            float x = reader.ReadSingle();
            float y = reader.ReadSingle();
            float z = reader.ReadSingle();
            return new Vector3(x, y, z);
        }
    }
}
