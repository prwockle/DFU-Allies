using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using DaggerfallWorkshop.Game.Utility.ModSupport;

namespace CoopMod
{
    // One-step .dfmod build for a mod kept in this project: same package as DFU's Mod Builder window
    // (Daggerfall Tools > Mod Builder), without the clicking.
    //
    // Output: <project>/ModBuilds/<mod>/<platform>/. The Windows build is also copied into
    // StreamingAssets/Mods so this project's own builds include it.
    static class CoopModBuilder
    {
        [MenuItem("Daggerfall Tools/Co-op/Build DEX Enemy Toggler Mod")]
        static void BuildDexEnemyToggle()
        {
            Build("Assets/Game/Mods/DEXEnemyToggle/DEXEnemyToggle.dfmod.json");
        }

        [MenuItem("Daggerfall Tools/Co-op/Build Race Map Picker Mod")]
        static void BuildRaceMapPicker()
        {
            Build("Assets/Game/Mods/RaceMapPicker/RaceMapPicker.dfmod.json");
        }

        [MenuItem("Daggerfall Tools/Co-op/Build Window Opacity Mod")]
        static void BuildWindowOpacity()
        {
            Build("Assets/Game/Mods/WindowOpacity/WindowOpacity.dfmod.json");
        }

        [MenuItem("Daggerfall Tools/Co-op/Build Bottom Messages Mod")]
        static void BuildBottomMessages()
        {
            Build("Assets/Game/Mods/BottomMessages/BottomMessages.dfmod.json");
        }

        // The next six are stand-alone versions of things the co-op mod has built in. They step aside when they
        // find the co-op mod, so bundling them with it is harmless; on their own they work in any game.
        [MenuItem("Daggerfall Tools/Co-op/Build Over The Shoulder View Mod")]
        static void BuildOverTheShoulder()
        {
            Build("Assets/Game/Mods/OverTheShoulder/OverTheShoulder.dfmod.json");
        }

        [MenuItem("Daggerfall Tools/Co-op/Build Lit Rain and Snow Mod")]
        static void BuildLitRainAndSnow()
        {
            Build("Assets/Game/Mods/LitRainAndSnow/LitRainAndSnow.dfmod.json");
        }

        [MenuItem("Daggerfall Tools/Co-op/Build Solid Ground Mod")]
        static void BuildSolidGround()
        {
            Build("Assets/Game/Mods/SolidGround/SolidGround.dfmod.json");
        }

        [MenuItem("Daggerfall Tools/Co-op/Build Helpful Guards Mod")]
        static void BuildHelpfulGuards()
        {
            Build("Assets/Game/Mods/HelpfulGuards/HelpfulGuards.dfmod.json");
        }

        [MenuItem("Daggerfall Tools/Co-op/Build Dungeon Humans Mod")]
        static void BuildDungeonHumans()
        {
            Build("Assets/Game/Mods/DungeonHumans/DungeonHumans.dfmod.json");
        }

        [MenuItem("Daggerfall Tools/Co-op/Build Recoverable Arrows Mod")]
        static void BuildRecoverableArrows()
        {
            Build("Assets/Game/Mods/RecoverableArrows/RecoverableArrows.dfmod.json");
        }

        // Every mod above in one go, for a release
        [MenuItem("Daggerfall Tools/Co-op/Build All Companion Mods")]
        static void BuildAll()
        {
            batch = true;
            builtMods = 0;
            try
            {
                BuildDexEnemyToggle();
                BuildRaceMapPicker();
                BuildWindowOpacity();
                BuildBottomMessages();
                BuildOverTheShoulder();
                BuildLitRainAndSnow();
                BuildSolidGround();
                BuildHelpfulGuards();
                BuildDungeonHumans();
                BuildRecoverableArrows();
            }
            finally
            {
                batch = false;
            }
            EditorUtility.DisplayDialog("Build all companion mods", "Built " + builtMods + " of 10.\n\nIn: ModBuilds/", "OK");
        }

        // While BuildAll runs: no dialog per mod, just a count
        static bool batch;
        static int builtMods;

        static void Build(string manifestPath, bool installIntoGame = true)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorUtility.DisplayDialog("Build mod", "Stop Play mode first.", "OK");
                return;
            }

            TextAsset manifest = AssetDatabase.LoadAssetAtPath<TextAsset>(manifestPath);
            ModInfo info = manifest != null ? JsonUtility.FromJson<ModInfo>(manifest.text) : null;
            if (info == null || string.IsNullOrEmpty(info.ModTitle) || info.Files == null || info.Files.Count == 0)
            {
                EditorUtility.DisplayDialog("Build mod", "Could not read " + manifestPath, "OK");
                return;
            }

            string fileName = info.ModTitle.ToLowerInvariant() + ".dfmod";
            string tempFolder = "Assets/Untracked/ModBuilder/" + info.ModTitle;
            Directory.CreateDirectory(tempFolder);
            AssetDatabase.Refresh();

            // Scripts ship inside the package as text; the game compiles them on mod load
            List<string> assets = new List<string>();
            foreach (string file in info.Files)
            {
                if (!File.Exists(file))
                {
                    EditorUtility.DisplayDialog("Build mod", "Missing file: " + file, "OK");
                    return;
                }

                if (!file.EndsWith(".cs"))
                {
                    assets.Add(file);
                    continue;
                }

                string copy = tempFolder + "/" + Path.GetFileName(file) + ".txt";
                AssetDatabase.DeleteAsset(copy);
                if (!AssetDatabase.CopyAsset(file, copy))
                {
                    EditorUtility.DisplayDialog("Build mod", "Could not copy " + file, "OK");
                    return;
                }
                assets.Add(copy);
            }
            AssetDatabase.Refresh();

            AssetBundleBuild[] map = new AssetBundleBuild[1];
            map[0].assetBundleName = fileName;
            map[0].assetBundleVariant = "";
            map[0].assetNames = assets.ToArray();

            string projectFolder = Path.GetDirectoryName(Application.dataPath);
            BuildTarget[] targets = { BuildTarget.StandaloneWindows, BuildTarget.StandaloneOSX, BuildTarget.StandaloneLinux64 };
            List<string> built = new List<string>();
            List<string> skipped = new List<string>();

            foreach (BuildTarget target in targets)
            {
                if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, target))
                {
                    skipped.Add(target.ToString());
                    continue;
                }

                string outFolder = Path.Combine(Path.Combine(Path.Combine(projectFolder, "ModBuilds"), info.ModTitle), target.ToString());
                Directory.CreateDirectory(outFolder);
                BuildPipeline.BuildAssetBundles(outFolder, map, BuildAssetBundleOptions.ChunkBasedCompression, target);

                string result = Path.Combine(outFolder, fileName);
                if (!File.Exists(result))
                {
                    skipped.Add(target + " (failed - see the Console)");
                    continue;
                }
                built.Add(target.ToString());

                if (installIntoGame && target == BuildTarget.StandaloneWindows)
                {
                    string installed = Path.Combine(Path.Combine(Application.streamingAssetsPath, "Mods"), fileName);
                    File.Copy(result, installed, true);
                }
            }

            AssetDatabase.Refresh();

            string message = "Built for: " + (built.Count > 0 ? string.Join(", ", built.ToArray()) : "nothing")
                + "\n\nIn: ModBuilds/" + info.ModTitle + "/"
                + (installIntoGame && built.Contains(BuildTarget.StandaloneWindows.ToString()) ? "\nAlso copied to StreamingAssets/Mods/" + fileName : "")
                + (skipped.Count > 0 ? "\n\nNot built: " + string.Join(", ", skipped.ToArray()) : "");
            Debug.Log("[CoopModBuilder] " + info.ModTitle + ". " + message.Replace("\n\n", " ").Replace("\n", " "));
            if (built.Count > 0)
                builtMods++;
            if (!batch)
                EditorUtility.DisplayDialog("Build mod", message, "OK");
        }
    }
}
