using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;

namespace CoopMod
{
    // Wandering NPCs travellers, shared like townspeople.
    //
    // The mod puts travellers on the roads in each game. They're built like townspeople (race, sex, one of
    // four outfits, face, name), so they ride along in the town crowd reports; other players show them as
    // stand-ins walking where the owner's game says. Grouped players each bring fewer, as with townspeople.
    //
    // Only the sight is shared. Trading and whatever the traveller turns out to be belong to the game that
    // made it; to others it's a passer-by who can be talked to like any townsperson. Camp fires, horses and
    // barrels aren't shared.
    public static partial class CoopTownSync
    {
        static bool wanderersSearched;
        static Type wandererActivatorType;
        static FieldInfo wandererOwnerField, wandererMaxField;
        static int wandererMaxOriginal = -1;

        // Townspeople sprite sets, four outfits each (as in MobilePersonBillboard)
        static readonly int[][] outfitArchives =
        {
            new[] { 381, 382, 383, 384 },   // Redguard men
            new[] { 395, 396, 397, 398 },   // Redguard women
            new[] { 387, 388, 389, 390 },   // Nord men
            new[] { 392, 393, 451, 452 },   // Nord women
            new[] { 385, 386, 391, 394 },   // Breton men
            new[] { 453, 454, 455, 456 },   // Breton women
        };

        static readonly Regex archiveInName = new Regex(@"TEXTURE\.(\d+)", RegexOptions.Compiled);

        static void FindWanderers()
        {
            if (wanderersSearched)
                return;
            wanderersSearched = true;

            try
            {
                const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    wandererActivatorType = assembly.GetType("TravellingNPCActivator", false);
                    if (wandererActivatorType == null)
                        continue;

                    wandererOwnerField = wandererActivatorType.GetField("Owner", any);
                    Type modType = assembly.GetType("TravellingNPCs", false);
                    wandererMaxField = modType != null ? modType.GetField("maxWanderers", any) : null;
                    break;
                }

                if (wandererActivatorType != null)
                    Debug.Log("[CoopTownSync] Wandering NPCs found: its travellers are shown to the other players.");
            }
            catch (Exception e)
            {
                wandererActivatorType = null;
                Debug.LogWarning("[CoopTownSync] Wandering NPCs: " + e.Message);
            }
        }

        // Add this game's travellers to the crowd report being written
        static void AddWanderers(bool repeatIdentities, BinaryWriter identityWriter, ref int identityCount, BinaryWriter stateWriter, ref int stateCount, int sharing)
        {
            FindWanderers();
            if (wandererActivatorType == null)
                return;

            UnityEngine.Object mod = null;
            foreach (UnityEngine.Object found in UnityEngine.Object.FindObjectsOfType(wandererActivatorType))
            {
                Component activator = found as Component;
                if (activator == null)
                    continue;

                GameObject root = activator.gameObject;
                MobilePersonNPC npc = root.GetComponentInChildren<MobilePersonNPC>();
                MobilePersonAsset asset = root.GetComponentInChildren<MobilePersonAsset>();
                if (npc == null || asset == null || !root.activeInHierarchy)
                    continue;

                if (mod == null && wandererOwnerField != null)
                    mod = wandererOwnerField.GetValue(activator) as UnityEngine.Object;

                uint id;
                bool isNew = !activeLast.Contains(npc) || !myIds.TryGetValue(npc, out id);
                if (isNew)
                {
                    id = nextId++;
                    myIds[npc] = id;
                }
                else
                {
                    id = myIds[npc];
                }
                activeNow.Add(npc);

                if (isNew || repeatIdentities)
                {
                    identityWriter.Write(id);
                    identityWriter.Write((byte)npc.Race);
                    identityWriter.Write((byte)npc.Gender);
                    identityWriter.Write((byte)OutfitOf(asset));
                    identityWriter.Write(false);
                    identityWriter.Write(npc.PersonFaceRecordId);
                    identityWriter.Write(npc.NameNPC ?? "");
                    identityCount++;
                }

                // Traveller position is at its feet; townsperson position is 1 m up, at the middle
                Transform transform = root.transform;
                stateWriter.Write(id);
                CoopEnemyNet.Write(stateWriter, transform.position + Vector3.up);
                stateWriter.Write(transform.eulerAngles.y);
                stateWriter.Write(asset.IsIdle);
                stateCount++;
            }

            // Players travelling together each bring fewer travellers
            if (mod != null && wandererMaxField != null)
            {
                try
                {
                    if (wandererMaxOriginal < 0)
                        wandererMaxOriginal = (int)wandererMaxField.GetValue(mod);
                    int wanted = Mathf.Max(1, Mathf.RoundToInt(wandererMaxOriginal / (float)Mathf.Max(1, sharing)));
                    if ((int)wandererMaxField.GetValue(mod) != wanted)
                        wandererMaxField.SetValue(mod, wanted);
                }
                catch (Exception)
                {
                    wandererMaxField = null;
                }
            }
        }

        // Outfit index read back from a person billboard's sprite set
        static int OutfitOf(MobilePersonAsset asset)
        {
            MeshRenderer renderer = asset.GetComponent<MeshRenderer>();
            Material material = renderer != null ? renderer.sharedMaterial : null;
            if (material == null)
                return 0;

            Match match = archiveInName.Match(material.name ?? "");
            if (!match.Success && material.mainTexture != null)
                match = archiveInName.Match(material.mainTexture.name ?? "");
            int archive;
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out archive))
                return 0;

            foreach (int[] outfits in outfitArchives)
            {
                int index = Array.IndexOf(outfits, archive);
                if (index >= 0)
                    return index;
            }
            return 0;
        }
    }
}
