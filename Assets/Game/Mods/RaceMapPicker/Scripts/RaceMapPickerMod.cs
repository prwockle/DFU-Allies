// Race Map Picker
// Patch for Races Framework Redone (written for v1.1), Orc Race Redone and Imperial Race.
//
// Races Framework Redone offers extra races through a "More" button on the home province screen, which
// opens a list. With this mod both races are picked on the map like any other:
//   - Imperial: click the Imperial Province in the middle of the map
//   - Orc: click "Orsinium", a label this mod draws where Orsinium lies
// The "More" button is hidden unless the framework has other races placed on neither spot.
//
// None of those mods is modified. The framework registers the races and can ask "make this character an
// Orc?"; this mod only intercepts map clicks, and when one lands on its two spots asks the framework to
// show that race. Other clicks pass through. Without the framework or a race, that spot does nothing.

using System;
using System.Collections;
using System.Reflection;
using UnityEngine;
using DaggerfallConnect;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;
using DaggerfallWorkshop.Game.Utility.ModSupport;

namespace RaceMapPicker
{
    public class RaceMapPickerMod : MonoBehaviour
    {
        const string OrcName = "Orc";
        const string ImperialName = "Imperial";

        // "Orsinium" label position (map is 320 x 200): between High Rock, Hammerfell and Skyrim
        static readonly Vector2 orsiniumAt = new Vector2(90, 67);

        // Imperial Province: the part of this box no other province claims
        static readonly Rect imperialBox = new Rect(132, 79, 82, 40);

        // Game's province lookup image for the map (0 = none)
        const string pickerImage = "TAMRIEL2.IMG";

        static Mod mod;

        // The framework, found by name
        Type framework;
        FieldInfo listField, buttonField, windowField;
        MethodInfo showRace;
        float nextSearch;
        bool warned;

        // Province screen this mod intercepts
        CreateCharRaceSelect hooked;
        BaseScreenComponent.OnMouseClickHandler earlier;    // previous map click listener
        DFBitmap picker;
        Rect orsiniumBox;
        RaceTemplate orc, imperial;

        [Invoke(StateManager.StateTypes.Start, 0)]
        public static void Init(InitParams initParams)
        {
            mod = initParams.Mod;

            GameObject go = new GameObject(mod.Title);
            go.AddComponent<RaceMapPickerMod>();

            mod.IsReady = true;
        }

        void Update()
        {
            if (!DaggerfallUI.HasInstance)
                return;

            // Framework only works on the stock province screen; so does this
            IUserInterfaceWindow top = DaggerfallUI.UIManager.TopWindow;
            if (top == null || top.GetType() != typeof(CreateCharRaceSelect))
                return;
            CreateCharRaceSelect window = (CreateCharRaceSelect)top;

            if (!FindFramework())
                return;

            if (window != hooked && window.IsSetup)
                Hook(window);
            if (window != hooked)
                return;

            // Framework re-enables its button whenever this screen comes to the front
            Button more = buttonField.GetValue(null) as Button;
            if (more != null && more.Enabled && !OthersListed())
                more.Enabled = false;
        }

        bool FindFramework()
        {
            if (framework != null)
                return true;
            if (Time.unscaledTime < nextSearch)
                return false;
            nextSearch = Time.unscaledTime + 2f;

            Type found = null;
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                found = assembly.GetType("RacesMod.Races", false);
                if (found != null)
                    break;
            }
            if (found == null)
                return false;

            const BindingFlags hidden = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
            listField = found.GetField("list", hidden);
            buttonField = found.GetField("listButton", hidden);
            windowField = found.GetField("raceWindow", hidden);
            showRace = found.GetMethod("ShowRace", hidden);
            if (listField == null || buttonField == null || windowField == null || showRace == null)
            {
                // Unrecognised framework layout: leave everything alone
                if (!warned)
                    Debug.LogWarning("[Race Map Picker] This is not the Races Framework Redone it was written for (v1.1). Nothing changed.");
                warned = true;
                nextSearch = float.MaxValue;
                return false;
            }

            framework = found;
            return true;
        }

        RaceTemplate Find(string name)
        {
            IEnumerable races = listField.GetValue(null) as IEnumerable;
            if (races == null)
                return null;
            foreach (object race in races)
            {
                RaceTemplate template = race as RaceTemplate;
                if (template != null && string.Equals(template.Name, name, StringComparison.OrdinalIgnoreCase))
                    return template;
            }
            return null;
        }

        // Framework has a race with no map spot? Then its list is still needed.
        bool OthersListed()
        {
            IEnumerable races = listField.GetValue(null) as IEnumerable;
            if (races == null)
                return false;
            foreach (object race in races)
            {
                RaceTemplate template = race as RaceTemplate;
                if (template == null)
                    continue;
                if (!string.Equals(template.Name, OrcName, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(template.Name, ImperialName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        void Hook(CreateCharRaceSelect window)
        {
            orc = Find(OrcName);
            imperial = Find(ImperialName);
            hooked = window;
            earlier = null;
            if (orc == null && imperial == null)
                return;

            picker = DaggerfallUI.GetImgBitmap(pickerImage);

            // Intercept the map's click listener (the game's, initially)
            Panel map = window.NativePanel;
            FieldInfo listeners = typeof(BaseScreenComponent).GetField("OnMouseClick", BindingFlags.Instance | BindingFlags.NonPublic);
            if (listeners != null)
            {
                earlier = listeners.GetValue(map) as BaseScreenComponent.OnMouseClickHandler;
                listeners.SetValue(map, new BaseScreenComponent.OnMouseClickHandler(OnMapClick));
            }
            else
            {
                // Can't intercept: listen alongside the game and only handle spots it ignores
                map.OnMouseClick += OnMapClick;
            }

            if (orc != null)
            {
                TextLabel label = DaggerfallUI.AddTextLabel(DaggerfallUI.DefaultFont, orsiniumAt, "ORSINIUM", map);
                label.TextColor = new Color32(222, 214, 0, 255);
                label.ShadowColor = Color.black;
                label.ShadowPosition = Vector2.one;
                orsiniumBox = new Rect(orsiniumAt.x - 2, orsiniumAt.y - 2, label.TextWidth + 4, label.TextHeight + 4);
            }
        }

        // Province the game assigns to this map point
        int ProvinceAt(Vector2 position)
        {
            if (picker == null || picker.Data == null)
                return -1;
            int offset = (int)position.y * picker.Width + (int)position.x;
            return offset >= 0 && offset < picker.Data.Length ? picker.Data[offset] : -1;
        }

        void OnMapClick(BaseScreenComponent sender, Vector2 position)
        {
            // Listening alongside, not intercepting: act only where the game does nothing
            bool free = earlier != null || ProvinceAt(position) == 0;

            if (orc != null && free && orsiniumBox.Contains(position))
            {
                Show(orc);
                return;
            }
            if (imperial != null && imperialBox.Contains(position) && ProvinceAt(position) == 0)
            {
                Show(imperial);
                return;
            }

            if (earlier != null)
                earlier(sender, position);
        }

        void Show(RaceTemplate race)
        {
            try
            {
                // Framework asks its question of the screen it last saw
                windowField.SetValue(null, hooked);
                showRace.Invoke(null, new object[] { race });
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Race Map Picker] Could not show " + race.Name + ": " + e.Message);
            }
        }
    }
}
