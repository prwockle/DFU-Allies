using UnityEngine;
using DaggerfallWorkshop.Game;

namespace CoopMod
{
    // Skin tinting. Four colour fields - reds, blues, greens, greys/blacks - each recolourable. In-world
    // sprites use the CoopMod/SkinBillboard shader; the menu preview uses the same maths here. Keep the
    // two in sync.
    //
    // Tint = Color32: RGB is the colour; alpha 0 = no tint, else 1 + brightness (0-100).
    public static class CoopSkinTint
    {
        public const int FieldCount = 4;
        public const int FieldReds = 0;
        public const int FieldBlues = 1;
        public const int FieldGreens = 2;
        public const int FieldBlacks = 3;
        public static readonly string[] FieldNames = { "REDS", "BLUES", "GREENS", "BLACKS" };

        // Brightness slider range. Midpoint keeps the sprite's own shading.
        public const int BrightnessMax = 100;
        public const int BrightnessDefault = 50;

        // "No tint" for a field
        public static readonly Color32 None = new Color32(0, 0, 0, 0);

        // Skin menu colours. First entry clears the tint.
        public static readonly Color32[] Swatches =
        {
            None,
            new Color32(255, 40, 40, 255),   // red
            new Color32(255, 135, 30, 255),  // orange
            new Color32(255, 230, 45, 255),  // yellow
            new Color32(90, 255, 75, 255),   // green
            new Color32(45, 255, 235, 255),  // teal
            new Color32(70, 200, 255, 255),  // light blue
            new Color32(55, 95, 255, 255),   // blue
            new Color32(150, 75, 255, 255),  // purple
            new Color32(255, 85, 200, 255),  // pink
            new Color32(255, 165, 90, 255),  // tan
            new Color32(255, 255, 255, 255), // white (desaturates)
        };

        static readonly int[] TintIds =
        {
            Shader.PropertyToID("_Tint1"), Shader.PropertyToID("_Tint2"),
            Shader.PropertyToID("_Tint3"), Shader.PropertyToID("_Tint4"),
        };
        static readonly int DesaturateId = Shader.PropertyToID("_Desaturate");
        static readonly int FadeId = Shader.PropertyToID("_Fade");

        static Shader skinShader;
        static bool shaderSearched;

        // Null if the shader is missing or failed to compile: skins go untinted
        public static Shader SkinShader
        {
            get
            {
                if (!shaderSearched)
                {
                    shaderSearched = true;
                    skinShader = Resources.Load<Shader>("CoopSkinBillboard");
                    if (skinShader == null || !skinShader.isSupported)
                    {
                        Debug.LogWarning("[CoopSkinTint] CoopSkinBillboard shader not available - skin tints and the downed greyscale are off.");
                        skinShader = null;
                    }
                }
                return skinShader;
            }
        }

        public static Color32[] NoTints()
        {
            return new[] { None, None, None, None };
        }

        public static bool Any(Color32[] tints)
        {
            for (int i = 0; i < tints.Length; i++)
            {
                if (tints[i].a != 0)
                    return true;
            }
            return false;
        }

        public static Color32 WithBrightness(Color32 colour, int brightness)
        {
            colour.a = (byte)(1 + Mathf.Clamp(brightness, 0, BrightnessMax));
            return colour;
        }

        public static int GetBrightness(Color32 tint)
        {
            return tint.a == 0 ? BrightnessDefault : Mathf.Clamp(tint.a - 1, 0, BrightnessMax);
        }

        // Switch a skin's material to the tint shader (once) and set tints.
        // false if the shader isn't available.
        public static bool Apply(Material material, Color32[] tints)
        {
            if (material == null || SkinShader == null)
                return false;

            if (material.shader != SkinShader)
                material.shader = SkinShader;

            for (int i = 0; i < FieldCount; i++)
                material.SetVector(TintIds[i], ToShaderVector(tints[i]));
            return true;
        }

        public static void SetFade(Material material, float amount)
        {
            if (material != null && SkinShader != null && material.shader == SkinShader)
                material.SetFloat(FadeId, amount);
        }

        public static void SetDesaturate(Material material, float amount)
        {
            if (material != null && SkinShader != null && material.shader == SkinShader)
                material.SetFloat(DesaturateId, amount);
        }

        // (hue, saturation, value multiplier, strength)
        static Vector4 ToShaderVector(Color32 tint)
        {
            if (tint.a == 0)
                return Vector4.zero;

            float h, s, v;
            Color.RGBToHSV(new Color32(tint.r, tint.g, tint.b, 255), out h, out s, out v);

            // Brightness 0x to 2x, slider midpoint = 1x
            float brightness = GetBrightness(tint) / (float)BrightnessDefault;
            return new Vector4(h, s, v * brightness, 1f);
        }

        // ---- menu preview ----

        public static Color32[] TintPixels(Color32[] source, Color32[] tints)
        {
            Vector4 reds = ToShaderVector(tints[FieldReds]);
            Vector4 blues = ToShaderVector(tints[FieldBlues]);
            Vector4 greens = ToShaderVector(tints[FieldGreens]);
            Vector4 blacks = ToShaderVector(tints[FieldBlacks]);

            Color32[] result = new Color32[source.Length];
            for (int i = 0; i < source.Length; i++)
            {
                Color32 pixel = source[i];
                if (pixel.a == 0)
                {
                    result[i] = pixel;
                    continue;
                }

                float h, s, v;
                Color.RGBToHSV(pixel, out h, out s, out v);

                float coloured = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.10f, 0.20f, s));
                Color colour = pixel;
                colour = Retint(colour, s, v, reds, HueWeight(h, 0.97f, 0.13f, 0.17f) * coloured, false);
                colour = Retint(colour, s, v, blues, HueWeight(h, 0.63f, 0.13f, 0.17f) * coloured, false);
                colour = Retint(colour, s, v, greens, HueWeight(h, 0.33f, 0.13f, 0.17f) * coloured, false);
                colour = Retint(colour, s, v, blacks, 1f - coloured, true);
                colour.a = 1f;

                Color32 tinted = colour;
                tinted.a = pixel.a;
                result[i] = tinted;
            }
            return result;
        }

        static float HueWeight(float hue, float centre, float inner, float outer)
        {
            float d = Mathf.Abs(hue - centre);
            d = Mathf.Min(d, 1f - d);
            return 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(inner, outer, d));
        }

        // Greys have no colour to keep: take the tint's saturation outright
        static Color Retint(Color colour, float saturation, float value, Vector4 tint, float weight, bool grey)
        {
            if (tint.w <= 0f || weight <= 0f)
                return colour;

            float newSaturation = grey ? tint.y : Mathf.Clamp01(saturation * tint.y);
            Color tinted = Color.HSVToRGB(tint.x, newSaturation, Mathf.Clamp01(value * tint.z));
            return Color.Lerp(colour, tinted, Mathf.Clamp01(weight));
        }

        // ---- persistence: per character, alongside the skin itself ----

        static string PrefKey(int field)
        {
            var pe = GameManager.Instance.PlayerEntity;
            return pe != null ? "CoopSkin_" + pe.Name + "_Colour" + field : null;
        }

        public static Color32[] LoadSaved()
        {
            Color32[] tints = NoTints();
            for (int i = 0; i < FieldCount; i++)
            {
                string key = PrefKey(i);
                int packed = key != null ? PlayerPrefs.GetInt(key, 0) : 0;
                tints[i] = new Color32((byte)(packed >> 24), (byte)(packed >> 16), (byte)(packed >> 8), (byte)packed);
            }
            return tints;
        }

        // Save the choice for this character and send it to the session
        public static void ApplyLocal(Color32[] tints)
        {
            for (int i = 0; i < FieldCount; i++)
            {
                string key = PrefKey(i);
                if (key != null)
                    PlayerPrefs.SetInt(key, (tints[i].r << 24) | (tints[i].g << 16) | (tints[i].b << 8) | tints[i].a);
            }
            PlayerPrefs.Save();

            PlayerProxySync proxy = CoopSkins.LocalProxy();
            if (proxy != null)
                proxy.RequestSkinTints(tints);
        }

        public static Color32[] GetLocal()
        {
            PlayerProxySync proxy = CoopSkins.LocalProxy();
            return proxy != null ? proxy.SkinTints : NoTints();
        }

        // ---- a familiar's own colours: per character and kind; the kind's colours until some are chosen ----

        static string FamiliarKey(byte kind)
        {
            var pe = GameManager.HasInstance ? GameManager.Instance.PlayerEntity : null;
            return pe != null ? "CoopFamiliar_" + pe.Name + "_" + kind + "_Colour" : null;
        }

        public static Color32[] LoadFamiliar(byte kind, Color32[] usual)
        {
            string key = FamiliarKey(kind);
            if (key == null || PlayerPrefs.GetInt(key + "s", 0) == 0)
                return usual;

            Color32[] tints = NoTints();
            for (int i = 0; i < FieldCount; i++)
            {
                int packed = PlayerPrefs.GetInt(key + i, 0);
                tints[i] = new Color32((byte)(packed >> 24), (byte)(packed >> 16), (byte)(packed >> 8), (byte)packed);
            }
            return tints;
        }

        // null = back to the kind's own colours. (The familiar puts them on itself: CoopFamiliar.WearSkin.)
        public static void SaveFamiliar(byte kind, Color32[] tints)
        {
            string key = FamiliarKey(kind);
            if (key == null)
                return;

            if (tints == null)
            {
                PlayerPrefs.DeleteKey(key + "s");
            }
            else
            {
                PlayerPrefs.SetInt(key + "s", 1);
                for (int i = 0; i < FieldCount; i++)
                    PlayerPrefs.SetInt(key + i, (tints[i].r << 24) | (tints[i].g << 16) | (tints[i].b << 8) | tints[i].a);
            }
            PlayerPrefs.Save();
        }

        public static bool Same(Color32 a, Color32 b)
        {
            return a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;
        }
    }
}
