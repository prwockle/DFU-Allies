using System.Collections.Generic;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    // On-screen glows showing friends through walls:
    //   - Detect Ally (spell, see CoopSpells): faint glow over every other player in the same place - on them
    //     if in view, else at the screen edge in their direction
    //   - Wall tap (see PlayerProxySync.Allies): knock on a dungeon wall; anyone within ~45 m hears it at that
    //     spot and sees a warm glow there for a few seconds
    public class CoopAllyGlow : MonoBehaviour
    {
        // Knock range: 45 m
        public const float TapRange = 45f;
        const float TapSeconds = 3.5f;

        static CoopAllyGlow instance;
        static Texture2D glow;
        static Texture2D flare;

        struct Ally
        {
            public Vector3 Position;
            public string Name;
        }

        struct Tap
        {
            public Vector3 Position;
            public float Until;
        }

        readonly List<Tap> taps = new List<Tap>();
        readonly List<Ally> allies = new List<Ally>();
        bool detecting;
        float nextDetectCheck;

        static void EnsureExists()
        {
            if (instance != null)
                return;
            GameObject go = new GameObject("CoopAllyGlow");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<CoopAllyGlow>();
        }

        // Someone knocked: heard and shown here only if close enough
        public static void HearTap(Vector3 position, string area)
        {
            if (!GameManager.HasInstance || GameManager.Instance.PlayerObject == null)
                return;
            if (!CoopEnemySync.SameArea(area, CoopEnemySync.ComputeAreaKey()))
                return;
            if (Vector3.Distance(GameManager.Instance.PlayerObject.transform.position, position) > TapRange)
                return;

            PlayKnock(position, 1f);
            EnsureExists();
            instance.taps.Add(new Tap { Position = position, Until = Time.unscaledTime + TapSeconds });
        }

        // Knock sound at the wall: the interface click, echoing as voices do (by where the listener is)
        public static void PlayKnock(Vector3 position, float volume)
        {
            GameObject sound = new GameObject("CoopKnock");
            sound.transform.position = position;
            DaggerfallAudioSource source = sound.AddComponent<DaggerfallAudioSource>();
            source.AudioSource.spatialBlend = 1f;
            source.AudioSource.minDistance = 2f;
            source.AudioSource.maxDistance = TapRange * 2f;

            AudioReverbFilter reverb = sound.AddComponent<AudioReverbFilter>();
            reverb.reverbPreset = AudioReverbPreset.Off;
            if (GameManager.HasInstance)
            {
                if (GameManager.Instance.IsPlayerInsideDungeon)
                    reverb.reverbPreset = AudioReverbPreset.StoneCorridor;
                else if (GameManager.Instance.IsPlayerInsideBuilding)
                    reverb.reverbPreset = AudioReverbPreset.Room;
            }

            source.PlayOneShot(SoundClips.ButtonClick, 1f, volume);
            Destroy(sound, 3f);
        }

        // Runs whenever a session does: Detect Ally can be active any time
        public static void Tick()
        {
            EnsureExists();
        }

        void Update()
        {
            taps.RemoveAll(t => Time.unscaledTime > t.Until);

            if (Time.unscaledTime >= nextDetectCheck)
            {
                nextDetectCheck = Time.unscaledTime + 0.25f;
                detecting = GameManager.HasInstance && GameManager.Instance.PlayerEffectManager != null
                    && GameManager.Instance.PlayerEffectManager.FindIncumbentEffect<CoopDetectAlly>() != null;
            }

            allies.Clear();
            if (!detecting)
                return;
            string here = CoopEnemySync.ComputeAreaKey();
            foreach (PlayerProxySync player in PlayerProxySync.AllPlayers)
            {
                if (player == null || player.isLocalPlayer || player.IsAwaitingRespawn)
                    continue;
                if (!CoopEnemySync.SameArea(player.WhereKey, here))
                    continue;
                allies.Add(new Ally { Position = player.transform.position, Name = player.StatusName });
            }
        }

        void OnGUI()
        {
            if (Event.current.type != EventType.Repaint || (taps.Count == 0 && allies.Count == 0))
                return;
            if (!GameManager.HasInstance || GameManager.Instance.MainCamera == null)
                return;
            var top = DaggerfallUI.UIManager.TopWindow;
            if (top != null && !(top is DaggerfallHUD))
                return;

            GUI.depth = -950;
            MakeGlow();
            Camera cam = GameManager.Instance.MainCamera;
            float pulse = 0.75f + 0.25f * Mathf.Sin(Time.unscaledTime * 3f);

            // A bright flare on every ally, drawn over everything, with name and distance
            foreach (Ally ally in allies)
            {
                Vector2 at = Draw(cam, ally.Position, flare, new Color(0.7f, 0.88f, 1f, 0.9f * pulse), 1.6f);
                Label(ally.Name + "  " + Mathf.RoundToInt(Vector3.Distance(cam.transform.position, ally.Position)) + " M", at, pulse);
            }
            foreach (Tap tap in taps)
            {
                float left = Mathf.Clamp01((tap.Until - Time.unscaledTime) / TapSeconds);
                Draw(cam, tap.Position, glow, new Color(1f, 0.7f, 0.3f, 0.55f * left), 0.8f);
            }
        }

        // The part of the screen the game picture covers. Retro mode renders to a small texture drawn inside a
        // screen rectangle (maybe a frame's opening), so world points are placed by viewport fractions of it.
        internal static Rect GameView(Camera cam)
        {
            Rect view = new Rect(cam.rect.x * Screen.width, (1f - cam.rect.yMax) * Screen.height, cam.rect.width * Screen.width, cam.rect.height * Screen.height);
            if (DaggerfallUI.Instance.CustomScreenRect != null)
                view = DaggerfallUI.Instance.CustomScreenRect.Value;
            return view;
        }

        // On the spot if on screen (through walls), else at the edge of the picture on its side. Returns the centre.
        static Vector2 Draw(Camera cam, Vector3 world, Texture2D picture, Color colour, float size)
        {
            Rect view = GameView(cam);
            Vector3 point = CoopShoulderView.Viewport(cam, world);
            float radius = Screen.height * 0.07f * size;
            Vector2 at;

            bool inView = point.z > 0f && point.x >= 0f && point.x <= 1f && point.y >= 0f && point.y <= 1f;
            if (inView)
            {
                at = new Vector2(view.x + point.x * view.width, view.y + (1f - point.y) * view.height);
                // Bigger when nearer; never vanishes
                float distance = Vector3.Distance(cam.transform.position, world);
                radius *= Mathf.Clamp(6f / Mathf.Max(1f, distance), 0.45f, 1.4f);
            }
            else
            {
                Vector2 centre = view.center;
                Vector2 way = new Vector2(point.x - 0.5f, point.y - 0.5f);
                if (point.z < 0f)
                    way = -way;
                if (way.sqrMagnitude < 0.0001f)
                    way = Vector2.down;
                way.y = -way.y;     // viewport y counts up, GUI y counts down
                float reach = Mathf.Min((view.width * 0.5f - radius * 0.6f) / Mathf.Max(0.0001f, Mathf.Abs(way.x)),
                                        (view.height * 0.5f - radius * 0.6f) / Mathf.Max(0.0001f, Mathf.Abs(way.y)));
                at = centre + way * reach;
            }

            Color old = GUI.color;
            GUI.color = colour;
            GUI.DrawTexture(new Rect(at.x - radius, at.y - radius, radius * 2f, radius * 2f), picture != null ? picture : glow);
            GUI.color = old;
            return at;
        }

        // Name and distance under a flare, in the game's lettering
        static void Label(string text, Vector2 at, float pulse)
        {
            DaggerfallFont font = DaggerfallUI.DefaultFont;
            if (font == null || string.IsNullOrEmpty(text))
                return;

            float height = Mathf.Max(10f, Screen.height * 0.022f);
            Vector2 scale = Vector2.one * (height / font.GlyphHeight);
            float width = font.CalculateTextWidth(text, scale) * scale.x;
            float x = Mathf.Clamp(at.x - width * 0.5f, 2f, Screen.width - width - 2f);
            float y = Mathf.Clamp(at.y + Screen.height * 0.05f, 2f, Screen.height - height - 2f);
            font.DrawText(text, new Vector2(x, y), scale, new Color(0.8f, 0.92f, 1f, 0.6f + 0.4f * pulse), Color.black, new Vector2(1f, 1f));
        }

        // Soft round spot, bright centre, fading to the rim
        static void MakeGlow()
        {
            if (glow != null)
                return;
            const int size = 64;
            glow = new Texture2D(size, size, TextureFormat.ARGB32, false);
            glow.wrapMode = TextureWrapMode.Clamp;
            Color32[] pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f) / size * 2f - 1f;
                    float dy = (y + 0.5f) / size * 2f - 1f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(1f - d);
                    a = a * a;
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }
            glow.SetPixels32(pixels);
            glow.Apply(false, true);

            // Flare: hot core and halo with a cross of streaks
            const int big = 128;
            flare = new Texture2D(big, big, TextureFormat.ARGB32, false);
            flare.wrapMode = TextureWrapMode.Clamp;
            Color32[] spikes = new Color32[big * big];
            for (int y = 0; y < big; y++)
            {
                for (int x = 0; x < big; x++)
                {
                    float dx = (x + 0.5f) / big * 2f - 1f;
                    float dy = (y + 0.5f) / big * 2f - 1f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float halo = Mathf.Clamp01(1f - d);
                    halo *= halo;
                    float core = Mathf.Clamp01(1f - d * 5f);
                    float streakH = Mathf.Clamp01(1f - Mathf.Abs(dx)) * Mathf.Clamp01(1f - Mathf.Abs(dy) * 14f);
                    float streakV = Mathf.Clamp01(1f - Mathf.Abs(dy)) * Mathf.Clamp01(1f - Mathf.Abs(dx) * 14f);
                    float a = Mathf.Clamp01(halo * 0.55f + core + (streakH + streakV) * 0.8f);
                    spikes[y * big + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }
            flare.SetPixels32(spikes);
            flare.Apply(false, true);
        }
    }
}
