// Over The Shoulder View
// A third-person camera behind the player's shoulder, in the style of Resident Evil 4.
//
// One key, two gestures:
//  - Tap it: the camera swings behind and beside the head, looking where the player looks (tap again to put
//    it away). The player's own body is drawn from behind, walking, swinging and casting as the player does.
//    The first-person hands and weapon are put away; the weapon in use floats in the bottom right corner of
//    the screen as an icon instead, and a ring shows where strikes and shots will land.
//  - Hold it: the camera flips round to look at the player's front and the mouse orbits it round them, free
//    of where they face. The player's own turning is paused for as long as the key is held (walking is not),
//    and picks up again, facing the way they did, once the camera is home. Letting go returns to whatever
//    was showing before: the shoulder or the eyes.
//
// In the shoulder pose the game itself never knows: it keeps running with the camera at the player's eyes
// (every swing, spell, activation and enemy check is aimed from there) and only the picture is taken from
// the shoulder. That has two consequences worth knowing: attacks start at the eyes, so at point-blank range
// they can land a little off the ring; and clicking on things in the world with the mouse cursor picks from
// the eyes too. In the look-around the camera really does turn (every sprite in the world faces it), so a
// swing or an activation made while it is held goes where the camera looks, not where the player does.
//
// Daggerfall: Iliac Bay Allies, the co-op build, has this view built in. This mod notices it and stays out of
// its way.

using System;
using System.Reflection;
using UnityEngine;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;
using DaggerfallWorkshop.Game.Utility.ModSupport;
using DaggerfallWorkshop.Game.Utility.ModSupport.ModSettings;

namespace OverTheShoulder
{
    public class OverTheShoulderMod : MonoBehaviour
    {
        static Mod mod;
        static OverTheShoulderMod instance;

        static KeyCode toggleKey = KeyCode.RightBracket;
        static int lookSetting;

        // Look around: on by default; the key held this long (seconds) is a hold, not a tap
        static bool lookAroundEnabled = true;
        static float holdSeconds = 0.3f;
        static float lookAroundDistance = 3f;

        bool on;
        bool crosshairWas;
        bool crosshairTaken;
        Transform lastPlayer;

        bool pressing;              // the key is down and not yet known to be a tap or a hold
        bool holding;
        float pressedAt;
        PlayerMouseLook pausedLook; // the player's turning, while it is paused
        readonly ShoulderBody body = new ShoulderBody();

        [Invoke(StateManager.StateTypes.Game, 0)]
        public static void Init(InitParams initParams)
        {
            mod = initParams.Mod;

            mod.LoadSettingsCallback = LoadSettings;
            mod.LoadSettings();

            if (CoopBuildPresent())
            {
                Debug.Log("[Over The Shoulder] This game has its own over-the-shoulder view (Daggerfall: Iliac Bay Allies). Staying out of its way.");
            }
            else
            {
                GameObject go = new GameObject(mod.Title);
                DontDestroyOnLoad(go);
                instance = go.AddComponent<OverTheShoulderMod>();
                ShoulderCamera.EnsureExists();
            }

            mod.IsReady = true;
        }

        // The co-op build has its own version of this view (a class in the game's own code)
        static bool CoopBuildPresent()
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.GetType("PlayerProxySync", false) != null)
                    return true;
            }
            return false;
        }

        static void LoadSettings(ModSettings settings, ModSettingsChange change)
        {
            string keyName = settings.GetValue<string>("Keys", "Toggle");
            KeyCode parsed;
            if (!string.IsNullOrEmpty(keyName) && TryParseKey(keyName.Trim(), out parsed))
            {
                toggleKey = parsed;
            }
            else
            {
                toggleKey = KeyCode.RightBracket;
                Debug.LogWarning("[Over The Shoulder] '" + keyName + "' is not a key name Unity knows (try RightBracket, Backslash, F5, Home...). Using RightBracket.");
            }

            ShoulderCamera.Side = settings.GetValue<float>("Camera", "Side") * (settings.GetValue<int>("Camera", "Shoulder") == 1 ? -1f : 1f);
            ShoulderCamera.Up = settings.GetValue<float>("Camera", "Height");
            ShoulderCamera.Back = settings.GetValue<float>("Camera", "Distance");

            lookSetting = settings.GetValue<int>("Body", "Look");

            lookAroundEnabled = settings.GetValue<bool>("LookAround", "Enabled");
            holdSeconds = Mathf.Clamp(settings.GetValue<float>("LookAround", "HoldSeconds"), 0.1f, 1f);
            lookAroundDistance = Mathf.Clamp(settings.GetValue<float>("LookAround", "Distance"), 1f, 8f);

            ShoulderHud.ShowAimPoint = settings.GetValue<bool>("Screen", "AimPoint");
            ShoulderHud.ShowWeaponIcon = settings.GetValue<bool>("Screen", "WeaponIcon");

        }

        static bool TryParseKey(string name, out KeyCode key)
        {
            try
            {
                key = (KeyCode)Enum.Parse(typeof(KeyCode), name, true);
                return Enum.IsDefined(typeof(KeyCode), key) && key != KeyCode.None;
            }
            catch (ArgumentException)
            {
                key = KeyCode.None;
                return false;
            }
        }

        void OnDestroy()
        {
            if (on)
                TurnOff();
            EndLookAround();
            ResumeLook();
            body.Destroy();
            if (instance == this)
                instance = null;
        }

        void Update()
        {
            GameManager game = GameManager.HasInstance ? GameManager.Instance : null;
            if (game == null || game.PlayerObject == null)
                return;

            // A new game or a loaded save starts from the eyes
            if (lastPlayer != game.PlayerObject.transform)
            {
                lastPlayer = game.PlayerObject.transform;
                if (on)
                    TurnOff();
                pressing = holding = false;
                EndLookAround();
                ResumeLook();
            }

            if (game.PlayerEntity != null && game.PlayerEntity.CurrentHealth <= 0)
            {
                if (on)
                    TurnOff();
                pressing = holding = false;
                EndLookAround();
            }

            bool playing = AtHud() && !GameManager.IsGamePaused;

            if (!lookAroundEnabled)
            {
                // The key is a plain switch
                if (Input.GetKeyDown(toggleKey) && playing)
                    Toggle();
            }
            else
            {
                if (Input.GetKeyDown(toggleKey) && playing)
                {
                    pressing = true;
                    holding = false;
                    pressedAt = Time.unscaledTime;
                }

                if (pressing)
                {
                    if (!Input.GetKey(toggleKey))
                    {
                        // Let go: a quick tap is the switch, a hold just ends
                        if (!holding && playing)
                            Toggle();
                        EndLookAround();
                        pressing = holding = false;
                    }
                    else if (!playing)
                    {
                        // A window opened or the game paused while the key was down
                        EndLookAround();
                        pressing = holding = false;
                    }
                    else if (!holding && Time.unscaledTime - pressedAt >= holdSeconds)
                    {
                        holding = true;
                        BeginLookAround();
                    }
                }

                if (holding)
                    Orbit();
            }

            // The player's turning comes back once the camera is home
            if (pausedLook != null && !ShoulderCamera.LookAround && ShoulderCamera.LookBlend <= 0f)
                ResumeLook();
        }

        // After everything has updated, before the screen is drawn
        void LateUpdate()
        {
            if (!GameManager.HasInstance || GameManager.Instance.PlayerObject == null)
                return;

            // Shown from the first frame of the swing out until the camera is back at the eyes
            bool seen = ShoulderCamera.Showing;

            ShoulderHands.Apply(seen);
            body.Tick(seen, lookSetting);
            TakeCrosshair(seen);
        }

        void OnGUI()
        {
            if (Event.current.type != EventType.Repaint || !ShoulderCamera.Drawn)
                return;
            if (!AtHud())
                return;

            ShoulderHud.Draw(ShoulderCamera.LookBlend <= 0.01f);
        }

        void Toggle()
        {
            if (on)
                TurnOff();
            else
                TurnOn();
        }

        void TurnOn()
        {
            on = true;
            ShoulderCamera.Wanted = true;
            DaggerfallUI.AddHUDText(lookAroundEnabled ? "Over the shoulder. Tap the same key to put it away, hold it to look at yourself." : "Over the shoulder. The same key puts it away.");
        }

        void TurnOff()
        {
            on = false;
            ShoulderCamera.Wanted = false;
        }

        // ---- look around ----

        // The camera goes to the front; the player's own turning is paused so the mouse can move the camera
        void BeginLookAround()
        {
            ShoulderCamera.OrbitYaw = 0f;
            ShoulderCamera.OrbitPitch = 10f;
            ShoulderCamera.OrbitDistance = lookAroundDistance;
            ShoulderCamera.LookAround = true;

            PlayerMouseLook look = GameManager.Instance.PlayerMouseLook;
            if (look != null && look.enabled)
            {
                look.enabled = false;
                pausedLook = look;
            }
        }

        // (The player's turning is given back by Update once the camera has come home, so it never fights it)
        void EndLookAround()
        {
            ShoulderCamera.LookAround = false;
        }

        void ResumeLook()
        {
            if (pausedLook != null)
                pausedLook.enabled = true;
            pausedLook = null;
        }

        // The mouse (or stick) moves the camera round the player, at the speed it would turn them
        void Orbit()
        {
            PlayerMouseLook look = GameManager.Instance.PlayerMouseLook;
            if (look == null || InputManager.Instance == null)
                return;

            float speedX, speedY;
            if (InputManager.Instance.UsingController)
            {
                float step = look.joystickSensitivityScale * 60f * Time.unscaledDeltaTime;
                speedX = look.sensitivity.x * step;
                speedY = look.sensitivity.y * step;
            }
            else
            {
                speedX = look.sensitivity.x * look.sensitivityScale;
                speedY = look.sensitivity.y * look.sensitivityScale;
            }

            float x = InputManager.Instance.LookX;
            float y = InputManager.Instance.LookY * (look.invertMouseY ? -1f : 1f);

            // Looking right swings the camera round clockwise; looking up lowers it
            ShoulderCamera.OrbitYaw = Mathf.Repeat(ShoulderCamera.OrbitYaw + x * speedX, 360f);
            ShoulderCamera.OrbitPitch = Mathf.Clamp(ShoulderCamera.OrbitPitch - y * speedY, -15f, 75f);
        }

        // The game's crosshair marks the middle of the screen, which is not where strikes land
        void TakeCrosshair(bool take)
        {
            if (!DaggerfallUI.HasInstance || DaggerfallUI.Instance.DaggerfallHUD == null)
                return;

            DaggerfallHUD hud = DaggerfallUI.Instance.DaggerfallHUD;
            if (take && !crosshairTaken)
            {
                crosshairTaken = true;
                crosshairWas = hud.ShowCrosshair;
            }

            if (take)
                hud.ShowCrosshair = false;
            else if (crosshairTaken)
            {
                crosshairTaken = false;
                hud.ShowCrosshair = crosshairWas;
            }
        }

        static bool AtHud()
        {
            if (!DaggerfallUI.HasInstance)
                return false;
            IUserInterfaceWindow top = DaggerfallUI.Instance.UserInterfaceManager.TopWindow;
            return top == null || top is DaggerfallHUD;
        }
    }
}
