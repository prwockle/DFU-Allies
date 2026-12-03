using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;
using DaggerfallWorkshop;

namespace CoopMod
{
    // Kleptomania thefts: an item one player lifts from a shop is gone from that shop in every game, and for
    // later arrivals. (The loot is the thief's.)
    //
    // The mod leaves a marker object where each stolen thing stood and hides the thing; on save load it
    // restores markers and hides the things again. Here, new local markers are reported, and others' markers
    // go through that same load routine. Host keeps the list per place. Rides on the light messages.
    public static partial class CoopLights
    {
        const byte MsgStolenEnter = 11;     // client -> host: what's been taken here?
        const byte MsgStolenState = 12;     // host -> one client: these
        const byte MsgStolenAdd = 13;       // both ways: one more

        class Stolen
        {
            public ulong Id;
            public Vector3 Position;
            public int Archive, Record;

            public void Write(BinaryWriter w)
            {
                w.Write(Id);
                WriteVector(w, Position);
                w.Write(Archive);
                w.Write(Record);
            }

            public static Stolen Read(BinaryReader r)
            {
                Stolen stolen = new Stolen();
                stolen.Id = r.ReadUInt64();
                stolen.Position = ReadVector(r);
                stolen.Archive = r.ReadInt32();
                stolen.Record = r.ReadInt32();
                return stolen;
            }
        }

        // ---- host ----

        static readonly Dictionary<string, Dictionary<ulong, Stolen>> serverStolen = new Dictionary<string, Dictionary<ulong, Stolen>>();

        static void ServerStolen(CoopWorldState world, uint sender, byte kind, string area, BinaryReader reader, byte[] data)
        {
            Dictionary<ulong, Stolen> here;
            if (!serverStolen.TryGetValue(area, out here))
                serverStolen[area] = here = new Dictionary<ulong, Stolen>();

            if (kind == MsgStolenEnter)
            {
                using (MemoryStream stream = new MemoryStream())
                using (BinaryWriter writer = new BinaryWriter(stream))
                {
                    writer.Write(here.Count);
                    foreach (Stolen stolen in here.Values)
                        stolen.Write(writer);
                    writer.Flush();
                    world.RpcLightMsg(sender, 0, MsgStolenState, area, stream.ToArray());
                }
            }
            else if (kind == MsgStolenAdd)
            {
                Stolen stolen = Stolen.Read(reader);
                here[stolen.Id] = stolen;
                world.RpcLightMsg(0, sender, MsgStolenAdd, area, data);
            }
        }

        // ---- every player ----

        static bool theftSearched;
        static Type theftMarkerType, theftSaveType, theftDataType;
        static PropertyInfo theftId, theftArchive, theftRecord;
        static bool stolenAsked;
        static float nextStolenLook;
        static readonly HashSet<ulong> stolenKnown = new HashSet<ulong>();

        static void ForgetStolen()
        {
            stolenAsked = false;
            stolenKnown.Clear();
        }

        static void FindTheftMod()
        {
            if (theftSearched)
                return;
            theftSearched = true;

            try
            {
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    theftMarkerType = assembly.GetType("Kleptomania.KleptomaniaStolenMarker", false);
                    if (theftMarkerType == null)
                        continue;
                    theftSaveType = assembly.GetType("Kleptomania.KleptomaniaSaveData", false);
                    theftDataType = assembly.GetType("Kleptomania.StolenMarkerData", false);
                    break;
                }
                if (theftMarkerType == null)
                    return;

                const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                theftId = theftMarkerType.GetProperty("LoadID", any);
                theftArchive = theftMarkerType.GetProperty("TextureArchive", any);
                theftRecord = theftMarkerType.GetProperty("TextureRecord", any);

                bool complete = theftSaveType != null && theftDataType != null && theftId != null && theftArchive != null && theftRecord != null
                    && theftSaveType.GetMethod("RestoreSaveData", any) != null && theftSaveType.GetField("StolenMarkers", any) != null
                    && theftDataType.GetField("loadID", any) != null && theftDataType.GetField("curPos", any) != null
                    && theftDataType.GetField("texArc", any) != null && theftDataType.GetField("texRec", any) != null;
                if (!complete)
                    theftMarkerType = null;
                Debug.Log("[CoopLights] Kleptomania " + (complete ? "found: what is stolen is gone for everyone." : "found, but not in a form this build knows."));
            }
            catch (Exception e)
            {
                theftMarkerType = null;
                Debug.LogWarning("[CoopLights] Kleptomania: " + e.Message);
            }
        }

        // Every frame, inside a dungeon or building
        static void TickStolen(CoopWorldState world, string area, bool settled)
        {
            FindTheftMod();
            if (theftMarkerType == null || !settled)
                return;

            float now = Time.unscaledTime;
            if (now < nextStolenLook)
                return;
            nextStolenLook = now + 0.5f;

            bool first = !stolenAsked;
            foreach (UnityEngine.Object found in UnityEngine.Object.FindObjectsOfType(theftMarkerType))
            {
                Component marker = found as Component;
                if (marker == null)
                    continue;

                ulong id = (ulong)theftId.GetValue(marker, null);
                int archive = (int)theftArchive.GetValue(marker, null);
                int record = (int)theftRecord.GetValue(marker, null);
                if (id == 0 || archive < 0 || record < 0 || !stolenKnown.Add(id))
                    continue;

                // Markers present on arrival came from a save; report them anyway so the host knows (it ignores dupes)
                Stolen stolen = new Stolen { Id = id, Position = marker.transform.position, Archive = archive, Record = record };
                Send(world, MsgStolenAdd, area, w => stolen.Write(w));
            }

            if (first)
            {
                stolenAsked = true;
                Send(world, MsgStolenEnter, area, null);
            }
        }

        static void ClientStolen(byte kind, uint sender, bool mine, BinaryReader reader)
        {
            if (theftMarkerType == null)
                return;

            if (kind == MsgStolenAdd)
            {
                if (!mine)
                    HideStolen(Stolen.Read(reader));
                return;
            }

            int count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
                HideStolen(Stolen.Read(reader));
        }

        // The mod's own save-load routine: restore the marker and hide the thing
        static void HideStolen(Stolen stolen)
        {
            if (!stolenKnown.Add(stolen.Id))
                return;

            const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            object record = Activator.CreateInstance(theftDataType);
            theftDataType.GetField("loadID", any).SetValue(record, stolen.Id);
            theftDataType.GetField("curPos", any).SetValue(record, stolen.Position);
            theftDataType.GetField("texArc", any).SetValue(record, stolen.Archive);
            theftDataType.GetField("texRec", any).SetValue(record, stolen.Record);

            object save = Activator.CreateInstance(theftSaveType);
            FieldInfo markersField = theftSaveType.GetField("StolenMarkers", any);
            IDictionary markers = Activator.CreateInstance(markersField.FieldType) as IDictionary;
            markers.Add(stolen.Id, record);
            markersField.SetValue(save, markers);

            theftSaveType.GetMethod("RestoreSaveData", any).Invoke(save, new[] { save });
        }
    }
}
