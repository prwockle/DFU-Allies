using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Mirror;
using UnityEngine;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;
using DaggerfallWorkshop.Game.Utility.ModSupport;
using DaggerfallWorkshop.Game.Utility.ModSupport.ModSettings;

namespace CoopMod
{
    // Host's settings for shared mods, given to each joiner.
    //
    // Disabled enemies, terrain shape, lock/loot rolls: where a mod changes the shared world, settings must
    // match. On join, the client asks the host for settings of every non-personal mod (see CoopMods) and
    // compares.
    //
    //  - Mods that accept live changes (registered for change notifications) get the host's values
    //    immediately, for this session only. The player's saved settings are untouched.
    //  - Mods that read settings only at startup can't change that way: offer to overwrite the player's
    //    settings for those mods with the host's, and restart.
    public static class CoopModSettings
    {
        class Difference
        {
            public Mod Mod;
            public ModSettingsData Data;        // this game's settings with the host's values substituted
            public bool Live;
        }

        static bool asked;

        public static void ClientReset()
        {
            asked = false;
        }

        // Every frame (from CoopEnemySync). Host has nobody to ask.
        public static void ClientTick()
        {
            if (asked || NetworkServer.active || !NetworkClient.isConnected || CoopEnemyNet.LocalNetId == 0
                || ModManager.Instance == null)
                return;

            asked = true;
            CoopEnemyNet.SendToServer(EnemyMsg.ModSettingsAsk, new MemoryStream());
        }

        // ---- host ----

        public static void ServerOnAsk(uint sender)
        {
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            CoopEnemyNet.WriteBytes(w, CoopQuestSync.Compress(Describe()));
            CoopEnemyNet.ServerSend(sender, EnemyMsg.ModSettingsTell, ms);
        }

        // One line per mod and setting, tab-separated. (Values never contain tabs or line breaks: the game
        // stores them ini-style.)
        static string Describe()
        {
            StringBuilder sb = new StringBuilder();
            if (ModManager.Instance == null)
                return "";

            foreach (Mod mod in ModManager.Instance.Mods)
            {
                if (mod == null || !mod.Enabled || !mod.HasSettings || CoopMods.FitOf(mod) == CoopMods.Fit.Personal)
                    continue;

                try
                {
                    ModSettingsData data = ModSettingsData.Make(mod);
                    data.LoadLocalValues();
                    SettingsValues values = new SettingsValues();
                    data.FillPreset(values, true);

                    sb.Append("M\t").Append(mod.FileName).Append('\t').Append(values.SettingsVersion ?? "").Append('\n');
                    foreach (KeyValuePair<string, Dictionary<string, string>> section in values.Values)
                    {
                        foreach (KeyValuePair<string, string> key in section.Value)
                            sb.Append("K\t").Append(section.Key).Append('\t').Append(key.Key).Append('\t').Append(Clean(key.Value)).Append('\n');
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[CoopModSettings] Could not read the settings of " + mod.Title + ": " + e.Message);
                }
            }
            return sb.ToString();
        }

        static string Clean(string value)
        {
            return (value ?? "").Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
        }

        // ---- joining player ----

        public static void ClientOnTell(BinaryReader r)
        {
            if (NetworkServer.active || ModManager.Instance == null)
                return;

            string described = CoopQuestSync.Decompress(CoopEnemyNet.ReadBytes(r));

            // Host's values, by mod file name
            Dictionary<string, SettingsValues> host = new Dictionary<string, SettingsValues>(StringComparer.OrdinalIgnoreCase);
            SettingsValues current = null;
            foreach (string line in described.Split('\n'))
            {
                string[] parts = line.Split('\t');
                if (parts.Length >= 3 && parts[0] == "M")
                {
                    current = new SettingsValues();
                    current.SettingsVersion = parts[2];
                    current.Values = new Dictionary<string, Dictionary<string, string>>();
                    host[parts[1]] = current;
                }
                else if (parts.Length >= 4 && parts[0] == "K" && current != null)
                {
                    Dictionary<string, string> section;
                    if (!current.Values.TryGetValue(parts[1], out section))
                        current.Values[parts[1]] = section = new Dictionary<string, string>();
                    section[parts[2]] = parts[3];
                }
            }

            List<Difference> differences = new List<Difference>();
            foreach (Mod mod in ModManager.Instance.Mods)
            {
                SettingsValues theirs;
                if (mod == null || !mod.Enabled || !mod.HasSettings || !host.TryGetValue(mod.FileName, out theirs))
                    continue;

                try
                {
                    ModSettingsData data = ModSettingsData.Make(mod);
                    data.LoadLocalValues();

                    // Entirely different settings layout = different mod version, already reported by the mod list comparison
                    if (!data.IsCompatible(theirs))
                        continue;

                    SettingsValues mine = new SettingsValues();
                    data.FillPreset(mine, true);
                    if (Same(mine, theirs))
                        continue;

                    data.ApplyPreset(theirs);
                    differences.Add(new Difference { Mod = mod, Data = data, Live = mod.LoadSettingsCallback != null });
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[CoopModSettings] Could not compare the settings of " + mod.Title + ": " + e.Message);
                }
            }

            if (differences.Count == 0)
            {
                Debug.Log("[CoopModSettings] This game's settings for the shared mods match the host's.");
                return;
            }

            // Live-change mods get the host's settings now
            List<string> live = new List<string>();
            List<string> needRestart = new List<string>();
            foreach (Difference difference in differences)
            {
                if (!difference.Live)
                {
                    needRestart.Add(difference.Mod.Title);
                    continue;
                }

                try
                {
                    difference.Mod.LoadSettingsCallback(new ModSettings(difference.Mod, difference.Data), new ModSettingsChange());
                    live.Add(difference.Mod.Title);
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[CoopModSettings] " + difference.Mod.Title + " would not take the host's settings: " + e.Message);
                    needRestart.Add(difference.Mod.Title);
                }
            }

            Debug.Log("[CoopModSettings] Settings differ from the host's. Switched for this session: "
                + (live.Count > 0 ? string.Join(", ", live.ToArray()) : "none")
                + ". Need a restart: " + (needRestart.Count > 0 ? string.Join(", ", needRestart.ToArray()) : "none") + ".");

            List<string> lines = new List<string>();
            lines.Add("YOUR MOD SETTINGS DIFFER FROM THE HOST'S.");
            lines.Add("");
            AddLines(lines, "Using the host's for this session:", live);
            AddLines(lines, "Only change with a restart:", needRestart);

            IUserInterfaceManager uiManager = DaggerfallUI.UIManager;
            DaggerfallMessageBox box = new DaggerfallMessageBox(uiManager, uiManager.TopWindow);
            if (needRestart.Count > 0)
            {
                lines.Add("");
                lines.Add("Save the host's settings over yours for all of these, and restart?");
                box.SetText(lines.ToArray());
                box.AddButton(DaggerfallMessageBox.MessageBoxButtons.Yes);
                box.AddButton(DaggerfallMessageBox.MessageBoxButtons.No);
                box.OnButtonClick += (sender, button) =>
                {
                    sender.CloseWindow();
                    if (button != DaggerfallMessageBox.MessageBoxButtons.Yes)
                        return;

                    foreach (Difference difference in differences)
                    {
                        try
                        {
                            difference.Data.Save();
                        }
                        catch (Exception e)
                        {
                            Debug.LogWarning("[CoopModSettings] Could not save settings for " + difference.Mod.Title + ": " + e.Message);
                        }
                    }
                    CoopMods.Restart();
                };
            }
            else
            {
                box.SetText(lines.ToArray());
                box.ClickAnywhereToClose = true;
            }
            box.Show();
        }

        // Set every host-sent setting that this game also has
        static bool Same(SettingsValues mine, SettingsValues theirs)
        {
            foreach (KeyValuePair<string, Dictionary<string, string>> section in theirs.Values)
            {
                Dictionary<string, string> mySection;
                if (!mine.Values.TryGetValue(section.Key, out mySection))
                    continue;

                foreach (KeyValuePair<string, string> key in section.Value)
                {
                    string myValue;
                    if (mySection.TryGetValue(key.Key, out myValue) && Clean(myValue) != key.Value)
                        return false;
                }
            }
            return true;
        }

        static void AddLines(List<string> lines, string heading, List<string> names)
        {
            if (names.Count == 0)
                return;

            lines.Add(heading);
            const int shown = 6;
            for (int i = 0; i < names.Count && i < shown; i++)
                lines.Add("  " + names[i]);
            if (names.Count > shown)
                lines.Add("  ... and " + (names.Count - shown) + " more");
        }
    }
}
