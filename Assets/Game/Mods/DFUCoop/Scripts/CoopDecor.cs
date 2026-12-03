using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Mirror;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Serialization;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    // Decorator furniture, shared: what one player places in a house is there for everyone who enters,
    // and anyone in the party can rearrange it.
    //
    // Alone, the mod only decorates a house/ship its own player owns, known only to that game. Here the host
    // keeps each building's placed-object list. Owner's game reports it (read back from the mod's single
    // parent object); every other game in the building rebuilds it with the mod's own routine. Any change
    // (place, move, remove, take from a placed chest) resends the whole list; last writer wins.
    //
    // Visitors get the mod's decorating window on its usual key in any decorated building or party member's
    // home. No protection against rearranging someone else's house.
    public static class CoopDecor
    {
        const byte SubEnter = 1;    // client -> host: what's placed in this building?
        const byte SubState = 2;    // host -> one client: known or not, and the list
        const byte SubSet = 3;      // both ways: current list

        // ---- host ----

        static readonly Dictionary<string, byte[]> serverPlaces = new Dictionary<string, byte[]>();

        public static void ServerClear()
        {
            serverPlaces.Clear();
        }

        public static void ServerMessage(uint sender, BinaryReader r)
        {
            byte sub = r.ReadByte();
            string place = r.ReadString();
            if (string.IsNullOrEmpty(place))
                return;

            if (sub == SubEnter)
            {
                byte[] known;
                bool any = serverPlaces.TryGetValue(place, out known);
                ServerSend(sender, SubState, place, 0, w =>
                {
                    w.Write(any);
                    CoopEnemyNet.WriteBytes(w, any ? known : new byte[0]);
                });
            }
            else if (sub == SubSet)
            {
                byte[] list = CoopEnemyNet.ReadBytes(r);
                serverPlaces[place] = list;
                ServerSend(0, SubSet, place, sender, w => CoopEnemyNet.WriteBytes(w, list));
            }
        }

        static void ServerSend(uint target, byte sub, string place, uint sender, Action<BinaryWriter> write)
        {
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(sub);
            w.Write(place);
            w.Write(sender);
            write(w);
            w.Flush();
            CoopEnemyNet.ServerSend(target, EnemyMsg.DecorHost, ms);
        }

        // ---- the mod, reached from outside ----

        static bool searched;
        static bool found;
        static Type managerType, placedType, dataType, dataArrayType, windowType;
        static PropertyInfo managerInstance, inHome, inShip;
        static FieldInfo managerData, hotKey, dataActive, dataParent;
        static MethodInfo getActive, getData, createPlaced;

        static void FindMod()
        {
            if (searched)
                return;
            searched = true;

            try
            {
                const BindingFlags any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                Type helperType = null, placeDataType = null;
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    managerType = assembly.GetType("Decorator.DecoratorManager", false);
                    if (managerType == null)
                        continue;
                    helperType = assembly.GetType("Decorator.DecoratorHelper", false);
                    placedType = assembly.GetType("Decorator.PlacedObject", false);
                    dataType = assembly.GetType("Decorator.PlacedObjectData_v2", false);
                    windowType = assembly.GetType("Decorator.DecoratorWindow", false);
                    placeDataType = managerType.GetNestedType("DecoratorData", any);
                    break;
                }
                if (managerType == null)
                    return;

                if (helperType != null && placedType != null && dataType != null && windowType != null && placeDataType != null)
                {
                    dataArrayType = dataType.MakeArrayType();
                    managerInstance = managerType.GetProperty("Instance", any);
                    inHome = managerType.GetProperty("IsInHome", any);
                    inShip = managerType.GetProperty("IsInShip", any);
                    managerData = managerType.GetField("decoratorData", any);
                    hotKey = managerType.GetField("HotKeyKeyCode", any);
                    getActive = managerType.GetMethod("GetActive", any);
                    dataActive = placeDataType.GetField("IsActive", any);
                    dataParent = placeDataType.GetField("Parent", any);
                    getData = placedType.GetMethod("GetData", any);
                    createPlaced = helperType.GetMethod("CreatePlacedObject", any);
                    found = managerInstance != null && inHome != null && inShip != null && managerData != null && hotKey != null
                        && getActive != null && dataActive != null && dataParent != null && getData != null && createPlaced != null;
                }

                Debug.Log("[CoopDecor] Decorator " + (found ? "found: what is placed is shared." : "found, but not in a form this build knows."));
            }
            catch (Exception e)
            {
                found = false;
                Debug.LogWarning("[CoopDecor] Decorator: " + e.Message);
            }
        }

        // ---- every player ----

        static string place = "";
        static float placeSince;
        static bool asked;
        static bool answered;
        static bool placeKnown;         // host has a list for this building (someone's to decorate)
        static string lastSynced = "";  // last sent/received list, as text
        static byte[] waiting;          // list from another player, held while this player's window is open
        static float nextLook;
        static Transform visitorParent; // parent for a visitor's copies

        public static void ClientReset()
        {
            Leave();
            place = "";
        }

        static void Leave()
        {
            asked = false;
            answered = false;
            placeKnown = false;
            lastSynced = "";
            waiting = null;
            if (visitorParent != null)
                UnityEngine.Object.Destroy(visitorParent.gameObject);
            visitorParent = null;
        }

        static bool Connected
        {
            get { return CoopWorldState.Instance != null && NetworkClient.isConnected && NetworkClient.localPlayer != null; }
        }

        // Every frame (from CoopEnemySync)
        public static void ClientTick()
        {
            if (!Connected || !GameManager.HasInstance)
            {
                if (place.Length > 0)
                    ClientReset();
                return;
            }

            string now = CoopEnemySync.ComputeAreaKey();
            if (!CoopEnemySync.IsBuildingKey(now))
                now = "";
            if (now != place)
            {
                Leave();
                place = now;
                placeSince = Time.unscaledTime;
            }
            if (place.Length == 0)
                return;

            FindMod();
            if (!found)
                return;

            try
            {
                Tick();
            }
            catch (Exception e)
            {
                // Unrecognised mod layout: stop touching it
                Debug.LogWarning("[CoopDecor] Sharing decorations stopped: " + e);
                found = false;
            }
        }

        static void Tick()
        {
            GameManager game = GameManager.Instance;
            if (Time.unscaledTime - placeSince < 1.5f || SaveLoadManager.Instance.LoadInProgress
                || game.PlayerEnterExit.IsRespawning || game.PlayerEnterExit.Interior == null)
                return;

            object manager = managerInstance.GetValue(null, null);
            if (manager == null)
                return;
            bool owner = (bool)inHome.GetValue(manager, null) || (bool)inShip.GetValue(manager, null);

            if (!asked)
            {
                asked = true;
                Send(SubEnter, null);
                return;
            }
            if (!answered)
                return;

            bool windowOpen = windowType.IsInstanceOfType(DaggerfallUI.UIManager.TopWindow);

            // Visitor access: the mod's key, in a party-owned building
            if (!owner && placeKnown && !windowOpen && game.IsPlayerOnHUD && !GameManager.IsGamePaused
                && Input.GetKeyUp((KeyCode)hotKey.GetValue(manager)))
            {
                Transform parent = ParentFor(manager, false, true);
                DaggerfallUI.UIManager.PushWindow((DaggerfallWorkshop.Game.UserInterface.IUserInterfaceWindow)
                    Activator.CreateInstance(windowType, DaggerfallUI.UIManager, parent));
                return;
            }

            // Apply other players' changes once this player isn't mid-edit
            if (waiting != null && !windowOpen)
            {
                byte[] list = waiting;
                waiting = null;
                Apply(manager, owner, list);
            }

            if (Time.unscaledTime < nextLook)
                return;
            nextLook = Time.unscaledTime + 0.5f;

            // This player's changes. (Owner reports even an empty house: tells the host it's someone's home
            // and lets others decorate.)
            Transform mine = ParentFor(manager, owner, false);
            if (mine == null && !owner)
                return;

            string text = mine != null ? Describe(mine) : "[]";
            if (text == lastSynced)
                return;
            lastSynced = text;
            placeKnown = true;
            byte[] packed = CoopQuestSync.Compress(text);
            Send(SubSet, w => CoopEnemyNet.WriteBytes(w, packed));
        }

        public static void ClientMessage(BinaryReader r)
        {
            byte sub = r.ReadByte();
            string where = r.ReadString();
            uint sender = r.ReadUInt32();
            if (!found || where != place || place.Length == 0)
                return;

            try
            {
                if (sub == SubState)
                {
                    answered = true;
                    placeKnown = r.ReadBoolean();
                    byte[] list = CoopEnemyNet.ReadBytes(r);
                    if (placeKnown && list.Length > 0)
                        waiting = list;
                }
                else if (sub == SubSet && sender != CoopEnemyNet.LocalNetId)
                {
                    placeKnown = true;
                    waiting = CoopEnemyNet.ReadBytes(r);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[CoopDecor] Could not handle message " + sub + ": " + e.Message);
            }
        }

        // Parent of placed objects in this game. Owner: the mod's own (created like its key would if needed);
        // visitor: ours.
        static Transform ParentFor(object manager, bool owner, bool create)
        {
            if (owner)
            {
                IList places = managerData.GetValue(manager) as IList;
                if (places != null)
                {
                    foreach (object data in places)
                    {
                        if ((bool)dataActive.GetValue(data))
                            return dataParent.GetValue(data) as Transform;
                    }
                }
                return create ? getActive.Invoke(manager, null) as Transform : null;
            }

            if (visitorParent == null && create)
            {
                Component component = manager as Component;

                // Align with the house floor, as the mod does for the owner
                Transform interior = GameManager.Instance.PlayerEnterExit.Interior.transform;
                Vector3 position = component.transform.position;
                component.transform.position = new Vector3(position.x, interior.position.y, position.z);

                GameObject go = new GameObject("Co-op decorations");
                go.transform.SetParent(component.transform, false);
                visitorParent = go.transform;
            }
            return visitorParent;
        }

        // Everything under a parent, in the mod's save format, as text
        static string Describe(Transform parent)
        {
            List<object> list = new List<object>();
            foreach (Transform child in parent)
            {
                Component placed = child.GetComponent(placedType);
                if (placed != null)
                    list.Add(getData.Invoke(placed, null));
            }

            Array array = Array.CreateInstance(dataType, list.Count);
            for (int i = 0; i < list.Count; i++)
                array.SetValue(list[i], i);
            return SaveLoadManager.Serialize(dataArrayType, array, false);
        }

        // Make this game's copy of the building match another player's list
        static void Apply(object manager, bool owner, byte[] packed)
        {
            string text = CoopQuestSync.Decompress(packed);
            Transform parent = ParentFor(manager, owner, true);
            if (parent == null)
                return;
            if (Describe(parent) == text)
            {
                lastSynced = text;
                return;
            }

            // Clear what's there (unparent now: Destroy only happens at frame end)
            List<Transform> old = new List<Transform>();
            foreach (Transform child in parent)
                old.Add(child);
            foreach (Transform child in old)
            {
                child.SetParent(null, true);
                UnityEngine.Object.Destroy(child.gameObject);
            }

            Array array = SaveLoadManager.Deserialize(dataArrayType, text) as Array;
            if (array != null)
            {
                foreach (object data in array)
                    createPlaced.Invoke(null, new object[] { data, parent, false });
            }

            // Record what's actually there, so only real changes by this player are sent
            lastSynced = Describe(parent);
        }

        static void Send(byte sub, Action<BinaryWriter> write)
        {
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(sub);
            w.Write(place);
            if (write != null)
                write(w);
            w.Flush();
            CoopEnemyNet.SendToServer(EnemyMsg.DecorClient, ms);
        }
    }
}
