// Bottom Messages
// Message boxes sit at the bottom of the screen instead of the middle, so the world stays in view while
// they are read.
//
// DFU puts every message box (DaggerfallMessageBox) in the middle of the screen. This mod watches for one
// becoming the top window and docks it to the bottom edge, just before it is first drawn. Everything that
// shows a stock message box is covered - the game's own messages, quest messages, and other mods' popups,
// Language Skills Overhaul's among them. Boxes that ask for a spot of their own (a fixed height) and text
// entry boxes are left where they are.

using UnityEngine;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;
using DaggerfallWorkshop.Game.Utility.ModSupport;

namespace BottomMessages
{
    public class BottomMessagesMod : MonoBehaviour
    {
        // Gap under the box, in the game's 320 x 200 screen units
        const int gap = 4;

        static Mod mod;

        DaggerfallMessageBox lastDocked;

        [Invoke(StateManager.StateTypes.Start, 0)]
        public static void Init(InitParams initParams)
        {
            mod = initParams.Mod;

            GameObject go = new GameObject(mod.Title);
            go.AddComponent<BottomMessagesMod>();

            mod.IsReady = true;
        }

        // After everything has updated, before the screen is drawn: the box is never seen in the middle
        void LateUpdate()
        {
            if (!DaggerfallUI.HasInstance)
                return;

            DaggerfallMessageBox box = DaggerfallUI.UIManager.TopWindow as DaggerfallMessageBox;
            if (box == null || box == lastDocked || !box.IsSetup)
                return;

            lastDocked = box;
            Dock(box);
        }

        // The box is one parchment panel on the window's native panel, centred by default
        static void Dock(DaggerfallMessageBox box)
        {
            foreach (BaseScreenComponent part in box.NativePanel.Components)
            {
                Panel parchment = part as Panel;
                if (parchment == null || parchment.VerticalAlignment != VerticalAlignment.Middle)
                    continue;

                parchment.VerticalAlignment = VerticalAlignment.Bottom;
                box.NativePanel.BottomMargin = gap;
                return;
            }
        }
    }
}
