using System.IO;
using UnityEditor;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;

namespace CoopMod
{
    // DFU's localized text (class, enemy, month names, most UI strings) ships as Addressables content. A player
    // build from the Build Settings window lacks it unless content was built first ("text not found" everywhere).
    // This builds content automatically on Build / Build And Run.
    static class CoopBuildAddressables
    {
        [InitializeOnLoadMethod]
        static void Register()
        {
            BuildPlayerWindow.RegisterBuildPlayerHandler(BuildContentThenPlayer);
        }

        static void BuildContentThenPlayer(BuildPlayerOptions options)
        {
            AddressablesPlayerBuildResult result;
            AddressableAssetSettings.BuildPlayerContent(out result);

            if (result != null && !string.IsNullOrEmpty(result.Error))
            {
                Debug.LogError("[CoopBuildAddressables] Addressables content build failed: " + result.Error);

                bool buildAnyway = EditorUtility.DisplayDialog(
                    "Addressables build failed",
                    "The localized text could not be built, so this build would show \"text not found\" in many places.\n\n" + result.Error,
                    "Build anyway",
                    "Cancel");
                if (!buildAnyway)
                    return;
            }

            BuildPlayerWindow.DefaultBuildMethods.BuildPlayer(options);
            WriteDistributionSuffix(options);
        }

        // DFU's separate-settings switch: a dist.suf file in the build's data folder makes it use
        // settings-<suffix>.ini and KeyBinds-<suffix>.txt instead of those shared by every DFU copy on the machine.
        // First run of the co-op build then starts from this project's Resources/defaults.ini (co-op default
        // look) and leaves the player's normal DFU settings alone.
        // File must contain only the suffix - DFU doesn't strip a trailing newline.
        const string DistributionSuffix = "coop";

        static void WriteDistributionSuffix(BuildPlayerOptions options)
        {
            try
            {
                string location = options.locationPathName;
                if (string.IsNullOrEmpty(location))
                    return;

                // Where Application.dataPath points in the finished build
                string dataFolder;
                if (options.target == BuildTarget.StandaloneOSX)
                    dataFolder = Path.Combine(location, "Contents");
                else
                    dataFolder = Path.Combine(Path.GetDirectoryName(location), Path.GetFileNameWithoutExtension(location) + "_Data");

                if (!Directory.Exists(dataFolder))
                {
                    Debug.LogWarning("[CoopBuildAddressables] Could not find the build's data folder at " + dataFolder + " - the build will share settings.ini with other copies of Daggerfall Unity.");
                    return;
                }

                File.WriteAllText(Path.Combine(dataFolder, "dist.suf"), DistributionSuffix);
                Debug.Log("[CoopBuildAddressables] This build keeps its own settings (settings-" + DistributionSuffix + ".ini).");
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[CoopBuildAddressables] Could not write dist.suf: " + e.Message);
            }
        }
    }
}
