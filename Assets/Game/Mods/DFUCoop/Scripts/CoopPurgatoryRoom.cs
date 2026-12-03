using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Utility;

namespace CoopMod
{
    // Purgatory's room, built at runtime from the player's own ARENA2: Resources/CoopPurgatoryRoom.txt holds
    // only model IDs, texture IDs, transforms, colliders and lights (a trimmed Castle Wayrest), so no game
    // meshes or pictures ship with the mod. Texture replacement mods apply here like anywhere else.
    //
    // Layout lines: kind, parent index (-1 = scene root), local position, rotation, scale, then by kind -
    //   G group; M model ID, collider (0 none / 1 mesh / B centre size), textures archive:record per submesh;
    //   F flat archive record; L light type r g b intensity range shadows.
    public class CoopPurgatoryRoom : MonoBehaviour
    {
        const string LayoutResource = "CoopPurgatoryRoom";

        // Ambient light in the room (see PlayerAmbientLight), the same for everyone: a faint fill, the torches and
        // bonfire do the rest. (0.4 was far too bright, 0 pitch black)
        public static readonly Color Ambient = new Color(0.07f, 0.065f, 0.08f);

        static CoopPurgatoryRoom instance;
        static GameObject room;

        public static bool Built => room != null;

        // From CoopSpawnRedirect.Awake: builds as soon as the game files are readable
        public static void EnsureExists()
        {
            if (instance != null)
                return;
            instance = new GameObject("CoopPurgatoryRoomBuilder").AddComponent<CoopPurgatoryRoom>();
        }

        // Build now if possible (before placing a player in Purgatory). false if the game files aren't ready.
        public static bool EnsureBuilt()
        {
            if (room != null)
                return true;
            if (DaggerfallUnity.Instance == null || !DaggerfallUnity.Instance.IsReady)
                return false;
            Build();
            return room != null;
        }

        void Update()
        {
            if (EnsureBuilt())
                enabled = false;
        }

        static void Build()
        {
            TextAsset layout = Resources.Load<TextAsset>(LayoutResource);
            if (layout == null)
            {
                Debug.LogError("[CoopPurgatoryRoom] Layout resource missing; Purgatory has no room.");
                room = new GameObject("CoopPurgatoryRoom (missing)");
                return;
            }

            DaggerfallUnity dfUnity = DaggerfallUnity.Instance;
            List<Transform> nodes = new List<Transform>();
            int failed = 0;

            foreach (string raw in layout.text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#')
                    continue;

                int bar = line.IndexOf(" | ");
                string name = bar >= 0 ? line.Substring(bar + 3) : "";
                string[] f = (bar >= 0 ? line.Substring(0, bar) : line).Split(' ');

                GameObject go = null;
                try
                {
                    switch (f[0])
                    {
                        case "G":
                            go = new GameObject();
                            break;
                        case "M":
                            go = MakeModel(dfUnity, f);
                            break;
                        case "F":
                            go = GameObjectHelper.CreateDaggerfallBillboardGameObject(Int(f[12]), Int(f[13]), null);
                            break;
                        case "L":
                            go = MakeLight(f);
                            break;
                    }
                }
                catch (System.Exception e)
                {
                    Debug.LogWarning($"[CoopPurgatoryRoom] Could not build '{name}': {e.Message}");
                    failed++;
                }

                // A failed piece still holds its place, so later lines' parent indices stay right
                if (go == null)
                    go = new GameObject();
                go.name = name;

                int parent = Int(f[1]);
                go.transform.SetParent(parent >= 0 ? nodes[parent] : null, false);
                go.transform.localPosition = new Vector3(Num(f[2]), Num(f[3]), Num(f[4]));
                go.transform.localRotation = new Quaternion(Num(f[5]), Num(f[6]), Num(f[7]), Num(f[8]));
                go.transform.localScale = new Vector3(Num(f[9]), Num(f[10]), Num(f[11]));
                nodes.Add(go.transform);
            }

            room = nodes.Count > 0 ? nodes[0].gameObject : new GameObject("CoopPurgatoryRoom (empty)");
            Debug.Log($"[CoopPurgatoryRoom] Built {nodes.Count} pieces" + (failed > 0 ? $", {failed} failed." : "."));
        }

        // M parent pos rot scale id collider... textures
        static GameObject MakeModel(DaggerfallUnity dfUnity, string[] f)
        {
            uint id = uint.Parse(f[12], CultureInfo.InvariantCulture);
            CachedMaterial[] cached;
            int[] textureKeys;
            bool animated;
            Mesh mesh = dfUnity.MeshReader.GetMesh(dfUnity, id, out cached, out textureKeys, out animated,
                dfUnity.MeshReader.AddMeshTangents, dfUnity.MeshReader.AddMeshLightmapUVs);
            if (mesh == null)
                throw new System.Exception("model " + id + " not found");

            GameObject go = new GameObject();
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer renderer = go.AddComponent<MeshRenderer>();

            // Textures as baked (dungeon texture swaps included); the model's own if the counts disagree
            string[] textures = f[f.Length - 1].Split(',');
            Material[] materials = new Material[textures.Length];
            for (int i = 0; i < textures.Length; i++)
            {
                string[] ar = textures[i].Split(':');
                materials[i] = dfUnity.MaterialReader.GetMaterial(Int(ar[0]), Int(ar[1]));
            }
            if (materials.Length == mesh.subMeshCount)
            {
                renderer.sharedMaterials = materials;
            }
            else
            {
                Debug.LogWarning($"[CoopPurgatoryRoom] Model {id}: {mesh.subMeshCount} submeshes, layout lists {materials.Length} textures; using its own.");
                Material[] own = new Material[cached.Length];
                for (int i = 0; i < cached.Length; i++)
                    own[i] = cached[i].material;
                renderer.sharedMaterials = own;
            }

            if (f[13] == "1")
            {
                go.AddComponent<MeshCollider>().sharedMesh = mesh;
            }
            else if (f[13] == "B")
            {
                BoxCollider box = go.AddComponent<BoxCollider>();
                box.center = new Vector3(Num(f[14]), Num(f[15]), Num(f[16]));
                box.size = new Vector3(Num(f[17]), Num(f[18]), Num(f[19]));
            }
            return go;
        }

        // L parent pos rot scale type r g b intensity range shadows
        static GameObject MakeLight(string[] f)
        {
            GameObject go = new GameObject();
            Light light = go.AddComponent<Light>();
            light.type = (LightType)Int(f[12]);
            light.color = new Color(Num(f[13]), Num(f[14]), Num(f[15]));
            light.intensity = Num(f[16]);
            light.range = Num(f[17]);
            light.shadows = (LightShadows)Int(f[18]);
            return go;
        }

        static float Num(string s) { return float.Parse(s, CultureInfo.InvariantCulture); }
        static int Int(string s) { return int.Parse(s, CultureInfo.InvariantCulture); }
    }
}
