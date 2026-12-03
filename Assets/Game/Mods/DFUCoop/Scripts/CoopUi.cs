using System.Collections.Generic;
using UnityEngine;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;

namespace CoopMod
{
    // Mod UI art (Resources/CoopUI, PNGs stored as .png.bytes so Unity leaves them untouched) and widgets
    // built from it: the stone button all co-op windows use, and the title screen candle flicker.
    public static class CoopUi
    {
        static readonly Dictionary<string, Texture2D> art = new Dictionary<string, Texture2D>();
        static readonly Dictionary<Color32, Texture2D> stones = new Dictionary<Color32, Texture2D>();

        // Picture from Resources/CoopUI, or null if missing
        public static Texture2D Art(string name)
        {
            Texture2D texture;
            if (art.TryGetValue(name, out texture) && texture != null)
                return texture;

            TextAsset file = Resources.Load<TextAsset>("CoopUI/" + name + ".png");
            texture = null;
            if (file != null)
            {
                texture = new Texture2D(2, 2, TextureFormat.ARGB32, false);
                if (texture.LoadImage(file.bytes))
                {
                    texture.filterMode = FilterMode.Point;
                    texture.wrapMode = TextureWrapMode.Clamp;
                }
                else
                {
                    Object.Destroy(texture);
                    texture = null;
                }
            }
            if (texture == null)
                Debug.LogWarning("[CoopUi] Missing interface art: CoopUI/" + name);
            art[name] = texture;
            return texture;
        }

        // ---- the stone button ----

        // How much the button colour tints the stone (0 = plain stone)
        const float tintStrength = 0.6f;

        // Stone tinted by the button's hue, not darkness: dark red = red stone. Grey, black or no colour = plain.
        public static Texture2D Stone(Color tint)
        {
            Color32 key = tint;
            if (tint.a <= 0.01f)
                key = new Color32(0, 0, 0, 0);

            Texture2D texture;
            if (stones.TryGetValue(key, out texture) && texture != null)
                return texture;

            Texture2D plain = Art("button");
            if (plain == null)
                return null;

            float most = Mathf.Max(tint.r, Mathf.Max(tint.g, tint.b));
            float least = Mathf.Min(tint.r, Mathf.Min(tint.g, tint.b));
            bool grey = key.a == 0 || most < 0.01f || most - least < 0.02f;
            if (grey)
            {
                stones[key] = plain;
                return plain;
            }

            Color factor = new Color(
                Mathf.Lerp(1f, tint.r / most, tintStrength),
                Mathf.Lerp(1f, tint.g / most, tintStrength),
                Mathf.Lerp(1f, tint.b / most, tintStrength));
            Color32[] pixels = plain.GetPixels32();
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i].r = (byte)(pixels[i].r * factor.r);
                pixels[i].g = (byte)(pixels[i].g * factor.g);
                pixels[i].b = (byte)(pixels[i].b * factor.b);
            }
            texture = new Texture2D(plain.width, plain.height, TextureFormat.ARGB32, false);
            texture.filterMode = FilterMode.Point;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.SetPixels32(pixels);
            texture.Apply(false);
            stones[key] = texture;
            return texture;
        }

        // Carved stone button with gold text; replaces DaggerfallUI.AddButton for visible mod buttons.
        // BackgroundColor tints the stone (as it coloured the old flat buttons).
        public static Button AddButton(Rect rect, Panel panel = null)
        {
            CoopStoneButton button = new CoopStoneButton();
            button.Position = new Vector2(rect.x, rect.y);
            button.Size = new Vector2(rect.width, rect.height);
            button.Label.TextColor = DaggerfallUI.DaggerfallDefaultTextColor;
            button.Label.ShadowColor = DaggerfallUI.DaggerfallDefaultShadowColor;
            button.Label.ShadowPosition = DaggerfallUI.DaggerfallDefaultShadowPos;
            if (panel != null)
                panel.Components.Add(button);
            return button;
        }

        // Same stone on a non-button panel
        public static void MakeStone(Panel panel, Color tint)
        {
            panel.BackgroundTexture = Stone(tint);
            panel.BackgroundTextureLayout = BackgroundLayout.StretchToFill;
        }

        // Button with no look of its own (over art, list rows, swatches) but the same press feedback
        public static Button AddPlainButton(Rect rect, Panel panel = null)
        {
            CoopButton button = new CoopButton();
            button.Position = new Vector2(rect.x, rect.y);
            button.Size = new Vector2(rect.width, rect.height);
            if (panel != null)
                panel.Components.Add(button);
            return button;
        }

        // ---- press feedback ----

        static int lastClickSoundFrame = -1;
        static Material invertMaterial;
        static bool invertLoaded;

        [RuntimeInitializeOnLoadMethod]
        static void WatchClickSounds()
        {
            DaggerfallWorkshop.DaggerfallAudioSource.OnPlayOneShotRaised += (source, sound, volume) =>
            {
                if (sound == (int)DaggerfallWorkshop.SoundClips.ButtonClick)
                    lastClickSoundFrame = Time.frameCount;
            };
        }

        // Click sound, unless one already played this frame (most handlers play their own)
        public static void ClickSoundIfSilent()
        {
            if (lastClickSoundFrame == Time.frameCount || DaggerfallUI.Instance == null)
                return;
            lastClickSoundFrame = Time.frameCount;
            DaggerfallUI.Instance.PlayOneShot(DaggerfallWorkshop.SoundClips.ButtonClick);
        }

        // Inverts the colours of whatever is already drawn in a screen rect. Call while drawing (repaint).
        public static void DrawInverted(Rect rect)
        {
            if (Event.current == null || Event.current.type != EventType.Repaint)
                return;

            if (!invertLoaded)
            {
                invertLoaded = true;
                Shader shader = Resources.Load<Shader>("CoopUIInvert");
                if (shader != null && shader.isSupported)
                    invertMaterial = new Material(shader);
                else
                    Debug.LogWarning("[CoopUi] CoopUIInvert shader not available - pressed buttons darken instead.");
            }

            if (invertMaterial != null)
                Graphics.DrawTexture(rect, Texture2D.whiteTexture, invertMaterial);
            else
                DaggerfallUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, new Color(0f, 0f, 0f, 0.45f));
        }
    }

    // Base of every co-op button: shows pressed (colours inverted) while the mouse is held on it, acts on
    // release, and clicks. Hotkeys and TriggerMouseClick act at once.
    public class CoopButton : Button
    {
        bool clickPending;      // pressed, waiting for the release
        Vector2 clickPosition;
        float lastUpdate;

        public CoopButton()
        {
            OnMouseUp += (sender, position) => Released();
        }

        public override void Update()
        {
            // Not updated for a while (another window was on top): drop a half-made click
            float now = Time.realtimeSinceStartup;
            if (now - lastUpdate > 0.3f)
                clickPending = false;
            lastUpdate = now;
            base.Update();
        }

        public override void Draw()
        {
            base.Draw();
            if (clickPending && MouseOverComponent)
                CoopUi.DrawInverted(Rectangle);
        }

        protected override void MouseClick(Vector2 position)
        {
            // DFU clicks on mouse down. Hold it until mouse up so the pressed look is seen.
            if (MouseOverComponent && InputManager.Instance.GetMouseButton(0))
            {
                clickPending = true;
                clickPosition = position;
                return;
            }
            Fire(position);
        }

        void Released()
        {
            if (!clickPending)
                return;
            clickPending = false;

            // Released off the button = cancelled
            if (MouseOverComponent)
                Fire(clickPosition);
        }

        void Fire(Vector2 position)
        {
            base.MouseClick(position);
            CoopUi.ClickSoundIfSilent();
        }
    }

    // Stone button re-tinted whenever its colour changes (selected size, chosen tint)
    public class CoopStoneButton : CoopButton
    {
        Color shownTint = new Color(-1f, -1f, -1f, -1f);

        public override void Draw()
        {
            if (BackgroundColor != shownTint)
            {
                shownTint = BackgroundColor;
                BackgroundTexture = CoopUi.Stone(BackgroundColor);
                BackgroundTextureLayout = BackgroundLayout.StretchToFill;
            }
            base.Draw();
        }
    }

    // Candlelight overlay: warm glow strongest near the flame, faint elsewhere, breathing and guttering
    public class CoopFlickerPanel : Panel
    {
        readonly Vector2 flame;         // flame position on the 320 x 200 screen
        readonly float reach;           // glow radius, same units
        Texture2D glow;

        static readonly Color warm = new Color(1f, 0.72f, 0.38f, 1f);
        const float faintest = 0.05f, strongest = 0.17f;

        public CoopFlickerPanel(Vector2 flame, float reach)
        {
            this.flame = flame;
            this.reach = reach;
        }

        public override void Draw()
        {
            base.Draw();
            if (glow == null)
                glow = MakeGlow();

            // Slow breathing plus quicker gutters
            float t = Time.unscaledTime;
            float level = Mathf.PerlinNoise(t * 0.9f, 0.3f) * 0.6f + Mathf.PerlinNoise(t * 7f, 4.1f) * 0.4f;
            Color colour = warm;
            colour.a = Mathf.Lerp(faintest, strongest, level);

            Color before = GUI.color;
            GUI.color = colour;
            GUI.DrawTexture(Rectangle, glow, ScaleMode.StretchToFill);
            GUI.color = before;
        }

        // White with the glow shape in alpha; GUI.color sets colour and strength
        Texture2D MakeGlow()
        {
            const int w = 160, h = 100;
            Texture2D texture = new Texture2D(w, h, TextureFormat.ARGB32, false);
            texture.wrapMode = TextureWrapMode.Clamp;
            Color32[] pixels = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    // Texture rows run bottom up; screen rows top down
                    Vector2 at = new Vector2((x + 0.5f) * 320f / w, (h - 1 - y + 0.5f) * 200f / h);
                    float near = Mathf.Clamp01(1f - Vector2.Distance(at, flame) / reach);
                    float alpha = 0.25f + 0.75f * near * near;
                    pixels[y * w + x] = new Color32(255, 255, 255, (byte)(alpha * 255));
                }
            }
            texture.SetPixels32(pixels);
            texture.Apply(false);
            return texture;
        }
    }
}
