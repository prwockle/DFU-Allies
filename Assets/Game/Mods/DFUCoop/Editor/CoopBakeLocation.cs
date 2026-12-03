using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using System.Reflection;
using DaggerfallConnect;
using DaggerfallConnect.Arena2;
using DaggerfallConnect.Utility;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Utility;
using DaggerfallWorkshop.Game;

namespace CoopMod
{
    // Bakes a runtime-built place into a normal editable prefab.
    //
    // DFU builds places from the original game files on demand: meshes, materials and textures exist only in
    // memory and scripts assemble the place. Importing one into a scene (DaggerfallUnity "Import" buttons)
    // shows it, but meshes/textures are gone on the next scene open and scripts rebuild at runtime. This saves
    // every mesh, material and texture as project assets, strips DFU scripts (lights, colliders and other Unity
    // components stay), and saves a prefab. Walls, floors, furniture are then editable.
    //
    // Lost: anything scripts did at runtime. Flats (torches, banners, people) no longer billboard or animate;
    // doors don't open.
    //
    // Output: Assets/Game/Mods/DFUCoop/Baked/<name>/ (prefab plus mesh, material and texture folders).
    //
    // Run during Play: a castle's NPCs and quest places need a running game (player factions, quest machine)
    // to build at all. The NPCs themselves are excluded from the result.
    static class CoopBakeLocation
    {
        const string bakedFolder = "Assets/Game/Mods/DFUCoop/Baked";

        // Texture archive of Editor-only markers (start points etc.)
        const int editorMarkerArchive = 199;

        [MenuItem("Daggerfall Tools/Co-op/Bake Castle Wayrest Into Prefab")]
        static void BakeCastleWayrest()
        {
            ImportAndBake("Wayrest/Wayrest", "CastleWayrest");
        }

        [MenuItem("Daggerfall Tools/Co-op/Bake Selected Into Prefab")]
        static void BakeSelected()
        {
            GameObject selected = Selection.activeGameObject;
            if (selected == null || EditorUtility.IsPersistent(selected))
            {
                EditorUtility.DisplayDialog("Bake Into Prefab", "Select a place in the scene first (one imported with the Daggerfall Unity object's Import buttons).", "OK");
                return;
            }
            Bake(selected, Sanitise(selected.name));
        }

        // Build a dungeon (or castle - stored as its city's dungeon) in the running game, then bake it.
        // Each model as its own object so each can be picked.
        static void ImportAndBake(string multiName, string name)
        {
            if (!EditorApplication.isPlaying || !GameManager.HasInstance || GameManager.Instance.PlayerEntity == null
                || GameManager.Instance.PlayerEntity.FactionData == null)
            {
                EditorUtility.DisplayDialog("Bake Into Prefab",
                    "Start Play and go into the game with a character (the Purgatory will do), then run this again.\n\n"
                    + "A castle's people and quest places can only be built in a running game.", "OK");
                return;
            }

            DaggerfallUnity dfUnity = DaggerfallUnity.Instance;
            if (dfUnity == null || !dfUnity.IsReady)
            {
                EditorUtility.DisplayDialog("Bake Into Prefab", "The game is not ready yet. Try again in a moment.", "OK");
                return;
            }

            DFLocation location;
            if (!GameObjectHelper.FindMultiNameLocation(multiName, out location) || !location.HasDungeon)
            {
                EditorUtility.DisplayDialog("Bake Into Prefab", "Could not find '" + multiName + "' (or it has no dungeon). See the Console.", "OK");
                return;
            }

            // Dungeon wall textures depend on the player's climate: pretend the player is at the place itself for
            // the build (Purgatory has no climate)
            PlayerGPS gps = GameManager.Instance.PlayerGPS;
            FieldInfo climateField = typeof(PlayerGPS).GetField("currentClimateIndex", BindingFlags.Instance | BindingFlags.NonPublic);
            if (gps == null || climateField == null)
            {
                EditorUtility.DisplayDialog("Bake Into Prefab", "Open the game scene (it has the player in it) and try again.", "OK");
                return;
            }
            DFPosition pixel = MapsFile.LongitudeLatitudeToMapPixel(location.MapTableData.Longitude, location.MapTableData.Latitude);
            int climate = dfUnity.ContentReader.MapFileReader.GetClimateIndex(pixel.X, pixel.Y);
            object oldClimate = climateField.GetValue(gps);

            bool combine = dfUnity.Option_CombineRDB;
            bool treasure = dfUnity.Option_ImportRandomTreasure;
            bool enemies = dfUnity.Option_ImportEnemyPrefabs;
            GameObject built = null;
            try
            {
                dfUnity.Option_CombineRDB = false;
                dfUnity.Option_ImportRandomTreasure = false;
                dfUnity.Option_ImportEnemyPrefabs = false;
                climateField.SetValue(gps, climate);
                EditorUtility.DisplayProgressBar("Bake Into Prefab", "Building " + multiName + "...", 0f);

                DaggerfallDungeon dungeon = GameObjectHelper.CreateDaggerfallDungeonGameObject(location, null, out built);
                dungeon.SetDungeon(location, false);

                // Castle NPCs: one-way flats tied to the game's quests, not wanted in a mod room
                foreach (StaticNPC npc in built.GetComponentsInChildren<StaticNPC>(true))
                {
                    if (npc != null)
                        Object.DestroyImmediate(npc.gameObject);
                }
            }
            catch (System.Exception e)
            {
                Debug.LogException(e);
                if (built != null)
                    Object.DestroyImmediate(built);     // don't leave it half-built in the scene
                built = null;
            }
            finally
            {
                climateField.SetValue(gps, oldClimate);
                dfUnity.Option_CombineRDB = combine;
                dfUnity.Option_ImportRandomTreasure = treasure;
                dfUnity.Option_ImportEnemyPrefabs = enemies;
                EditorUtility.ClearProgressBar();
            }

            if (built == null)
            {
                EditorUtility.DisplayDialog("Bake Into Prefab", "Could not build '" + multiName + "'. See the Console.", "OK");
                return;
            }
            built.name = name;
            Bake(built, name);
        }

        static void Bake(GameObject root, string name)
        {
            string folder = bakedFolder + "/" + name;
            string prefabPath = folder + "/" + name + ".prefab";
            if (File.Exists(prefabPath) && !EditorUtility.DisplayDialog("Bake Into Prefab",
                    prefabPath + " already exists. Bake again and replace it? (Changes made to the old prefab are lost.)", "Replace", "Cancel"))
                return;

            try
            {
                MakeFolder(bakedFolder);
                if (AssetDatabase.IsValidFolder(folder))
                    AssetDatabase.DeleteAsset(folder);
                MakeFolder(folder);
                MakeFolder(folder + "/Textures");

                // Doors and lights are prefab instances: unpack to plain objects so scripts can be stripped and the
                // result stands alone
                foreach (Transform part in root.GetComponentsInChildren<Transform>(true))
                {
                    if (part != null && PrefabUtility.IsOutermostPrefabInstanceRoot(part.gameObject))
                        PrefabUtility.UnpackPrefabInstance(part.gameObject, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                }

                // Editor markers are useless in a finished room
                foreach (DaggerfallBillboard billboard in root.GetComponentsInChildren<DaggerfallBillboard>(true))
                {
                    if (billboard != null && billboard.Summary.Archive == editorMarkerArchive)
                        Object.DestroyImmediate(billboard.gameObject);
                }

                Dictionary<Texture, Texture> textures = new Dictionary<Texture, Texture>();
                Dictionary<Material, Material> materials = new Dictionary<Material, Material>();
                Dictionary<Mesh, Mesh> meshes = new Dictionary<Mesh, Mesh>();

                // Textures first: written as images for the Editor to import
                Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
                List<KeyValuePair<Texture2D, string>> written = new List<KeyValuePair<Texture2D, string>>();
                Dictionary<Texture, bool> normalMaps = new Dictionary<Texture, bool>();
                for (int i = 0; i < renderers.Length; i++)
                {
                    EditorUtility.DisplayProgressBar("Bake Into Prefab", "Saving textures...", 0.1f + 0.3f * i / Mathf.Max(1, renderers.Length));
                    foreach (Material material in renderers[i].sharedMaterials)
                    {
                        if (material == null || EditorUtility.IsPersistent(material))
                            continue;
                        foreach (string property in material.GetTexturePropertyNames())
                        {
                            Texture2D texture = material.GetTexture(property) as Texture2D;
                            if (texture == null || EditorUtility.IsPersistent(texture) || textures.ContainsKey(texture))
                                continue;
                            bool normal = property.Contains("Bump") || property.Contains("Normal");
                            string path = string.Format("{0}/Textures/{1}_{2}.png", folder, Sanitise(texture.name), textures.Count);
                            File.WriteAllBytes(path, ReadablePng(texture, normal));
                            textures[texture] = null;
                            normalMaps[texture] = normal;
                            written.Add(new KeyValuePair<Texture2D, string>(texture, path));
                        }
                    }
                }

                // (One file at a time, not a full refresh: in Play a refresh could recompile scripts)
                foreach (KeyValuePair<Texture2D, string> pair in written)
                {
                    AssetDatabase.ImportAsset(pair.Value, ImportAssetOptions.ForceSynchronousImport);
                    TextureImporter importer = AssetImporter.GetAtPath(pair.Value) as TextureImporter;
                    if (importer != null)
                    {
                        importer.textureType = normalMaps[pair.Key] ? TextureImporterType.NormalMap : TextureImporterType.Default;
                        importer.filterMode = pair.Key.filterMode;
                        importer.wrapMode = pair.Key.wrapMode;
                        importer.mipmapEnabled = true;
                        importer.alphaIsTransparency = !normalMaps[pair.Key];
                        importer.textureCompression = TextureImporterCompression.Uncompressed;   // keep pixel art crisp
                        importer.SaveAndReimport();
                    }
                    textures[pair.Key] = AssetDatabase.LoadAssetAtPath<Texture2D>(pair.Value);
                }

                // Materials and meshes, each kind in one file
                string materialFile = folder + "/" + name + " Materials.asset";
                string meshFile = folder + "/" + name + " Meshes.asset";
                bool materialFileMade = false, meshFileMade = false;

                for (int i = 0; i < renderers.Length; i++)
                {
                    EditorUtility.DisplayProgressBar("Bake Into Prefab", "Saving materials...", 0.4f + 0.2f * i / Mathf.Max(1, renderers.Length));
                    Material[] shared = renderers[i].sharedMaterials;
                    for (int m = 0; m < shared.Length; m++)
                    {
                        Material original = shared[m];
                        if (original == null || EditorUtility.IsPersistent(original))
                            continue;
                        Material saved;
                        if (!materials.TryGetValue(original, out saved))
                        {
                            saved = new Material(original);
                            saved.name = original.name;
                            foreach (string property in saved.GetTexturePropertyNames())
                            {
                                Texture texture = saved.GetTexture(property);
                                Texture asset;
                                if (texture != null && textures.TryGetValue(texture, out asset) && asset != null)
                                    saved.SetTexture(property, asset);
                            }
                            SaveInto(saved, materialFile, ref materialFileMade);
                            materials[original] = saved;
                        }
                        shared[m] = saved;
                    }
                    renderers[i].sharedMaterials = shared;
                }

                MeshFilter[] filters = root.GetComponentsInChildren<MeshFilter>(true);
                for (int i = 0; i < filters.Length; i++)
                {
                    EditorUtility.DisplayProgressBar("Bake Into Prefab", "Saving meshes...", 0.6f + 0.2f * i / Mathf.Max(1, filters.Length));
                    filters[i].sharedMesh = SavedMesh(filters[i].sharedMesh, meshes, meshFile, ref meshFileMade);
                }
                foreach (MeshCollider collider in root.GetComponentsInChildren<MeshCollider>(true))
                    collider.sharedMesh = SavedMesh(collider.sharedMesh, meshes, meshFile, ref meshFileMade);

                // Strip DFU scripts. Some depend on others, so take several passes.
                EditorUtility.DisplayProgressBar("Bake Into Prefab", "Taking off the game's scripts...", 0.85f);
                for (int pass = 0; pass < 6; pass++)
                {
                    bool removedAny = false;
                    foreach (MonoBehaviour script in root.GetComponentsInChildren<MonoBehaviour>(true))
                    {
                        if (script == null || IsNeeded(script))
                            continue;       // another script depends on this one: remove on a later pass
                        Object.DestroyImmediate(script);
                        removedAny = true;
                    }
                    if (!removedAny)
                        break;
                }

                EditorUtility.DisplayProgressBar("Bake Into Prefab", "Saving the prefab...", 0.95f);
                AssetDatabase.SaveAssets();
                bool playing = EditorApplication.isPlaying;
                if (playing)
                {
                    // Only files survive Play: place the prefab afterwards
                    PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
                    Object.Destroy(root);
                }
                else
                {
                    PrefabUtility.SaveAsPrefabAssetAndConnect(root, prefabPath, InteractionMode.UserAction);
                    Selection.activeGameObject = root;
                }
                AssetDatabase.SaveAssets();

                Debug.Log(string.Format("[CoopBakeLocation] Baked '{0}': {1} meshes, {2} materials, {3} textures -> {4}",
                    name, meshes.Count, materials.Count, written.Count, prefabPath));
                EditorUtility.DisplayDialog("Bake Into Prefab", "Saved " + prefabPath + "\n\n" + (playing
                    ? "Stop Play, then drag the prefab from that folder into the scene and move it where it should be."
                    : "It is in the open scene now, as an ordinary prefab: move it where it should be and save the scene."), "OK");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        // Another script on the same object requires this one?
        static bool IsNeeded(MonoBehaviour script)
        {
            System.Type type = script.GetType();
            foreach (MonoBehaviour other in script.GetComponents<MonoBehaviour>())
            {
                if (other == null || other == script)
                    continue;
                foreach (object found in other.GetType().GetCustomAttributes(typeof(RequireComponent), true))
                {
                    RequireComponent need = (RequireComponent)found;
                    foreach (System.Type needed in new[] { need.m_Type0, need.m_Type1, need.m_Type2 })
                    {
                        if (needed != null && needed.IsAssignableFrom(type))
                            return true;
                    }
                }
            }
            return false;
        }

        static Mesh SavedMesh(Mesh original, Dictionary<Mesh, Mesh> meshes, string file, ref bool fileMade)
        {
            if (original == null || EditorUtility.IsPersistent(original))
                return original;
            Mesh saved;
            if (!meshes.TryGetValue(original, out saved))
            {
                saved = Object.Instantiate(original);
                saved.name = original.name;
                SaveInto(saved, file, ref fileMade);
                meshes[original] = saved;
            }
            return saved;
        }

        // First asset creates the file; the rest go inside it
        static void SaveInto(Object asset, string file, ref bool fileMade)
        {
            asset.hideFlags = HideFlags.None;
            if (!fileMade)
            {
                AssetDatabase.CreateAsset(asset, file);
                fileMade = true;
            }
            else
            {
                AssetDatabase.AddObjectToAsset(asset, file);
            }
        }

        // Game textures usually aren't readable after creation: blit onto a readable one
        static byte[] ReadablePng(Texture2D texture, bool normalMap)
        {
            if (texture.isReadable)
            {
                try
                {
                    Texture2D copy = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false, normalMap);
                    copy.SetPixels32(texture.GetPixels32());
                    copy.Apply();
                    byte[] png = copy.EncodeToPNG();
                    Object.DestroyImmediate(copy);
                    return png;
                }
                catch (System.Exception)
                {
                    // Compressed: blit instead, below
                }
            }

            RenderTexture target = RenderTexture.GetTemporary(texture.width, texture.height, 0, RenderTextureFormat.ARGB32,
                normalMap ? RenderTextureReadWrite.Linear : RenderTextureReadWrite.sRGB);
            RenderTexture was = RenderTexture.active;
            Graphics.Blit(texture, target);
            RenderTexture.active = target;
            Texture2D read = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false, normalMap);
            read.ReadPixels(new Rect(0, 0, texture.width, texture.height), 0, 0);
            read.Apply();
            RenderTexture.active = was;
            RenderTexture.ReleaseTemporary(target);
            byte[] result = read.EncodeToPNG();
            Object.DestroyImmediate(read);
            return result;
        }

        static void MakeFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path))
                return;
            string parent = Path.GetDirectoryName(path).Replace('\\', '/');
            MakeFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }

        static string Sanitise(string text)
        {
            if (string.IsNullOrEmpty(text))
                return "Unnamed";
            foreach (char c in Path.GetInvalidFileNameChars())
                text = text.Replace(c, '_');
            return text.Replace(' ', '_').Replace('[', '_').Replace(']', '_');
        }
    }
}
