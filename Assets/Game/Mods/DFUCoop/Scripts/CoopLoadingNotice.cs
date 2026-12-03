using System;
using System.Collections;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;

namespace CoopMod
{
    // On-screen text line while the game builds the next place.
    //
    // DFU builds a place in one blocking step with nothing drawn until done: with heavy mods that's a still
    // frame for 10+ seconds, which looks like a crash. Whatever was on screen stays there, so: show the line,
    // let one frame draw with it, then start the work. Removed once the place is ready.
    //
    // Used for fast travel (leading or following), building exits, dungeon entry/exit, familiar jumps to
    // their companion, and leaving Purgatory.
    public class CoopLoadingNotice : MonoBehaviour
    {
        public const int ExitBuilding = 0;
        public const int EnterDungeon = 1;
        public const int ExitDungeon = 2;

        static CoopLoadingNotice instance;

        string text;
        bool showing;
        float shownAt;
        int shownFrame;
        bool running;       // work deferred by a frame, not run yet

        public static void EnsureExists()
        {
            if (instance != null)
                return;

            GameObject go = new GameObject("CoopLoadingNotice");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<CoopLoadingNotice>();

            // Doors: the game asks before using one (see PlayerActivate)
            PlayerEnterExit.CoopDeferTransition = DeferDoor;
        }

        // Show the line. Stays until the place finishes loading.
        public static void Show(string line)
        {
            EnsureExists();
            instance.text = line;
            instance.showing = true;
            instance.shownAt = Time.unscaledTime;
            instance.shownFrame = Time.frameCount;
        }

        // Show the line, let it draw, then do the slow thing
        public static void Run(string line, Action then)
        {
            EnsureExists();
            if (instance.running)
                return;     // one trip at a time: drop a second click in the same moment
            instance.StartCoroutine(instance.ShowThen(line, then));
        }

        IEnumerator ShowThen(string line, Action then)
        {
            running = true;
            Show(line);
            yield return new WaitForEndOfFrame();
            yield return null;
            running = false;

            if (then != null)
                then();
        }

        static bool DeferDoor(int kind, Action transition)
        {
            // Not while a window is open (e.g. the wagon question at a dungeon exit): wait for it to close
            string line;
            switch (kind)
            {
                case ExitBuilding: line = "You step out into the open air..."; break;
                case EnterDungeon: line = "You go down into the dark..."; break;
                case ExitDungeon: line = "You climb back towards the light..."; break;
                default: return false;
            }

            Run(line, transition);
            return true;
        }

        void Update()
        {
            if (!showing)
                return;

            float up = Time.unscaledTime - shownAt;
            if (up > 240f)
            {
                showing = false;
                return;
            }

            // Remove once frames are drawing and the world has finished arriving
            if (running || Time.frameCount - shownFrame < 4 || up < 0.75f || !GameManager.HasInstance)
                return;

            GameManager game = GameManager.Instance;
            // (Starting straight into a dungeon leaves the outside world off and "starting up" permanently)
            bool busy = (game.StreamingWorld != null && game.StreamingWorld.IsInit && !game.StreamingWorld.suppressWorld)
                || (game.PlayerEnterExit != null && game.PlayerEnterExit.IsRespawning)
                || (DaggerfallWorkshop.Game.Serialization.SaveLoadManager.HasInstance && DaggerfallWorkshop.Game.Serialization.SaveLoadManager.Instance.LoadInProgress);
            if (!busy)
                showing = false;
        }

        void OnGUI()
        {
            if (!showing || string.IsNullOrEmpty(text) || Event.current.type != EventType.Repaint)
                return;

            DaggerfallFont font = DaggerfallUI.DefaultFont;
            if (font == null)
                return;

            GUI.depth = -2000;

            float height = Screen.height * 0.045f;
            Vector2 scale = Vector2.one * (height / font.GlyphHeight);
            float width = font.CalculateTextWidth(text, scale) * scale.x;
            float room = Screen.width * 0.9f;
            if (width > room)
            {
                scale *= room / width;
                width = font.CalculateTextWidth(text, scale) * scale.x;
                height = font.GlyphHeight * scale.y;
            }

            float y = Screen.height * 0.72f;
            Color old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.55f);
            GUI.DrawTexture(new Rect(0, y - height * 0.6f, Screen.width, height * 2.2f), Texture2D.whiteTexture);
            GUI.color = old;

            float shadow = Mathf.Max(1f, scale.y * 0.5f);
            font.DrawText(text, new Vector2((Screen.width - width) * 0.5f, y), scale, new Color(1f, 0.92f, 0.6f, 1f), Color.black, new Vector2(shadow, shadow));
        }
    }
}
