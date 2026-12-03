// Window Opacity
// Makes the Character and Inventory screens see-through, so the world and the HUD show behind them. (The Map
// screen can be too, from the settings; it is hard to read that way, so it starts off.)
//
// DFU draws a window's frame and background as one picture and has no opacity setting for it. This mod keeps
// a copy of each such picture with its alpha lowered and puts that copy in the window while the window is
// open. Only the backgrounds and frames are touched: the paperdoll, texts, items and map markers are other
// components, drawn on top at full strength. Nothing is saved or written to the game's files, and the
// original pictures are put back if a window is switched off in the mod settings.
//
// Windows by other mods that build on the stock ones (an inventory that derives from DFU's) are covered too.

using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;
using DaggerfallWorkshop.Game.Utility.ModSupport;
using DaggerfallWorkshop.Game.Utility.ModSupport.ModSettings;

namespace WindowOpacity
{
    public class WindowOpacityMod : MonoBehaviour
    {
        enum Kind { None, Character, Inventory, Map }

        // A picture this mod made: what it was made from, and at what opacity
        class Copy
        {
            public Texture2D Original;
            public int Percent;
        }

        static Mod mod;

        static bool characterOn = true, inventoryOn = true, mapOn = false;
        static int percent = 50;

        // Pictures made by this mod, by the copy itself
        static readonly Dictionary<Texture2D, Copy> copies = new Dictionary<Texture2D, Copy>();

        // The copy to use for a picture, at the current opacity (so a window reopened gets the same one)
        static readonly Dictionary<Texture2D, Texture2D> byOriginal = new Dictionary<Texture2D, Texture2D>();

        // Pictures that could not be faded (tried once, not every frame)
        static readonly HashSet<Texture2D> failed = new HashSet<Texture2D>();

        // What a window's backdrop was before this mod cleared it
        static readonly Dictionary<DaggerfallBaseWindow, Color> backdrops = new Dictionary<DaggerfallBaseWindow, Color>();

        // The map window's other picture panels (private fields), found by name
        static FieldInfo[] mapPanels;
        static bool mapPanelsSearched;

        [Invoke(StateManager.StateTypes.Start, 0)]
        public static void Init(InitParams initParams)
        {
            mod = initParams.Mod;

            GameObject go = new GameObject(mod.Title);
            go.AddComponent<WindowOpacityMod>();

            mod.LoadSettingsCallback = LoadSettings;
            mod.LoadSettings();
            mod.IsReady = true;
        }

        static void LoadSettings(ModSettings settings, ModSettingsChange change)
        {
            characterOn = settings.GetValue<bool>("Windows", "Character");
            inventoryOn = settings.GetValue<bool>("Windows", "Inventory");
            mapOn = settings.GetValue<bool>("Windows", "Map");

            int wanted = Mathf.Clamp(settings.GetValue<int>("Look", "Opacity"), 10, 100);
            if (wanted != percent)
            {
                percent = wanted;
                byOriginal.Clear();     // copies in open windows are swapped for new ones as they are seen
            }

            Debug.Log("[Window Opacity] " + percent + "% - character " + characterOn + ", inventory " + inventoryOn + ", map " + mapOn);
        }

        // After everything has updated, before the screen is drawn: the window changes are on its first frame
        void LateUpdate()
        {
            if (!DaggerfallUI.HasInstance)
                return;

            DaggerfallBaseWindow window = DaggerfallUI.UIManager.TopWindow as DaggerfallBaseWindow;
            if (window == null || !window.IsSetup)
                return;

            Kind kind = KindOf(window);
            if (kind == Kind.None)
                return;

            bool on = percent < 100 && (kind == Kind.Character ? characterOn : kind == Kind.Inventory ? inventoryOn : mapOn);

            Apply(window.NativePanel, on);

            if (kind == Kind.Map)
            {
                foreach (FieldInfo field in MapPanels())
                    Apply(field.GetValue(window) as Panel, on);
                Backdrop(window, on);
            }
        }

        static Kind KindOf(DaggerfallBaseWindow window)
        {
            if (window is DaggerfallCharacterSheetWindow)
                return Kind.Character;
            if (window is DaggerfallInventoryWindow)
                return Kind.Inventory;
            if (window is DaggerfallTravelMapWindow)
                return Kind.Map;
            return Kind.None;
        }

        // The panels holding the map's own pictures: the frame and the region map
        static FieldInfo[] MapPanels()
        {
            if (mapPanelsSearched)
                return mapPanels;

            mapPanelsSearched = true;
            List<FieldInfo> found = new List<FieldInfo>();
            string[] names = { "borderPanel", "regionTextureOverlayPanel" };
            foreach (string name in names)
            {
                FieldInfo field = typeof(DaggerfallTravelMapWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (field != null && typeof(Panel).IsAssignableFrom(field.FieldType))
                    found.Add(field);
                else
                    Debug.LogWarning("[Window Opacity] The map has no '" + name + "' panel in this version of the game; that part stays solid.");
            }
            mapPanels = found.ToArray();
            return mapPanels;
        }

        // The map is drawn on black; clear it so the world shows through the picture
        static void Backdrop(DaggerfallBaseWindow window, bool on)
        {
            Panel back = window.ParentPanel;
            if (back == null)
                return;

            Color before;
            if (on)
            {
                if (!backdrops.TryGetValue(window, out before))
                    backdrops[window] = back.BackgroundColor;
                if (back.BackgroundColor != Color.clear)
                    back.BackgroundColor = Color.clear;
            }
            else if (backdrops.TryGetValue(window, out before))
            {
                back.BackgroundColor = before;
                backdrops.Remove(window);
            }
        }

        // Put the faded picture (or, when off, the original) in this panel
        static void Apply(Panel panel, bool on)
        {
            if (panel == null)
                return;

            Texture2D current = panel.BackgroundTexture;
            if (current == null)
                return;

            Copy mine;
            if (copies.TryGetValue(current, out mine))
            {
                // Ours already: leave it, unless the settings moved on
                if (on && mine.Percent == percent)
                    return;

                // (the game may have thrown the original away; then there is nothing to make it from)
                Texture2D replacement = mine.Original == null ? null : on ? Fade(mine.Original) : mine.Original;
                if (replacement == null)
                {
                    mine.Percent = percent;
                    return;
                }
                // (the old copy is left for Unity to unload when nothing uses it: another panel may still show it)
                panel.BackgroundTexture = replacement;
                copies.Remove(current);
                return;
            }

            if (!on || failed.Contains(current))
                return;

            Texture2D faded = Fade(current);
            if (faded != null)
                panel.BackgroundTexture = faded;
            else
                failed.Add(current);
        }

        // A copy of the picture with its alpha lowered to the current opacity
        static Texture2D Fade(Texture2D original)
        {
            if (original == null)
                return null;

            Texture2D made;
            if (byOriginal.TryGetValue(original, out made) && made != null)
                return made;

            try
            {
                Color32[] pixels = ReadPixels(original);
                if (pixels == null)
                    return null;

                byte[] alphas = new byte[256];
                for (int i = 0; i < alphas.Length; i++)
                    alphas[i] = (byte)Mathf.RoundToInt(i * percent / 100f);
                for (int i = 0; i < pixels.Length; i++)
                    pixels[i].a = alphas[pixels[i].a];

                made = new Texture2D(original.width, original.height, TextureFormat.ARGB32, false);
                made.name = original.name + " (faded)";
                made.filterMode = original.filterMode;
                made.wrapMode = original.wrapMode;
                made.SetPixels32(pixels);
                made.Apply(false, false);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Window Opacity] Could not fade '" + original.name + "': " + e.Message);
                return null;
            }

            copies[made] = new Copy { Original = original, Percent = percent };
            byOriginal[original] = made;
            return made;
        }

        static Color32[] ReadPixels(Texture2D source)
        {
            try
            {
                return source.GetPixels32();
            }
            catch (Exception)
            {
                // Not readable: draw it into a render texture and read that
            }

            RenderTexture target = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            RenderTexture previous = RenderTexture.active;
            try
            {
                Graphics.Blit(source, target);
                RenderTexture.active = target;
                Texture2D readable = new Texture2D(source.width, source.height, TextureFormat.ARGB32, false);
                readable.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
                readable.Apply(false, false);
                Color32[] pixels = readable.GetPixels32();
                UnityEngine.Object.Destroy(readable);
                return pixels;
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
            }
        }
    }
}
