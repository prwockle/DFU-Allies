// Daggerfall/Billboard with two additions for player skins:
//  - tinting: the red, blue, green and grey/black parts of the sprite can each be recoloured
//  - desaturation, used while a player is downed
// Property names and keywords match Daggerfall/Billboard so a material can simply have its shader swapped.
// Lives in a Resources folder so it is included in builds and can be found by name.
Shader "CoopMod/SkinBillboard" {
    Properties {
        _Color("Color", Color) = (1,1,1,1)
        _Cutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
        _MainTex("Albedo Map", 2D) = "white" {}
        _BumpMap("Normal Map", 2D) = "bump" {}
        _EmissionMap("Emission Map", 2D) = "white" {}
        _EmissionColor("Emission Color", Color) = (0,0,0)
        _Desaturate("Desaturate", Range(0.0, 1.0)) = 0
        // Share of the sprite's pixels dropped in a fine screen-space pattern (see-through while invisible)
        _Fade("Fade", Range(0.0, 1.0)) = 0
        // Each tint is (hue, saturation, value, strength); strength 0 leaves that colour field alone
        _Tint1("Tint for reds (HSV, strength)", Vector) = (0,0,0,0)
        _Tint2("Tint for blues (HSV, strength)", Vector) = (0,0,0,0)
        _Tint3("Tint for greens (HSV, strength)", Vector) = (0,0,0,0)
        _Tint4("Tint for greys and blacks (HSV, strength)", Vector) = (0,0,0,0)
    }
    SubShader {
        Tags { "IgnoreProjector" = "True" "RenderType" = "Transparent" "PreviewType" = "Plane" "CanUseSpriteAtlas" = "True" }
        LOD 200

        CGPROGRAM
        #pragma target 3.0
        #pragma surface surf Lambert alphatest:_Cutoff addshadow
        #pragma multi_compile_local __ _NORMALMAP
        #pragma multi_compile_local __ _EMISSION

        half4 _Color;
        sampler2D _MainTex;
        #ifdef _NORMALMAP
            sampler2D _BumpMap;
        #endif
        #ifdef _EMISSION
            sampler2D _EmissionMap;
            half4 _EmissionColor;
        #endif
        float _Desaturate;
        float _Fade;
        float4 _Tint1;
        float4 _Tint2;
        float4 _Tint3;
        float4 _Tint4;

        struct Input {
            float2 uv_MainTex;
            float4 screenPos;
            #ifdef _NORMALMAP
                float2 uv_BumpMap;
            #endif
            #ifdef _EMISSION
                float2 uv_EmissionMap;
            #endif
        };

        float3 RgbToHsv(float3 c)
        {
            float4 K = float4(0.0, -1.0 / 3.0, 2.0 / 3.0, -1.0);
            float4 p = lerp(float4(c.bg, K.wz), float4(c.gb, K.xy), step(c.b, c.g));
            float4 q = lerp(float4(p.xyw, c.r), float4(c.r, p.yzx), step(p.x, c.r));
            float d = q.x - min(q.w, q.y);
            float e = 1.0e-5;
            return float3(abs(q.z + (q.w - q.y) / (6.0 * d + e)), d / (q.x + e), q.x);
        }

        float3 HsvToRgb(float3 c)
        {
            float4 K = float4(1.0, 2.0 / 3.0, 1.0 / 3.0, 3.0);
            float3 p = abs(frac(c.xxx + K.xyz) * 6.0 - K.www);
            return c.z * lerp(K.xxx, saturate(p - K.xxx), c.y);
        }

        // 1 when hue is within 'inner' of centre, fading to 0 at 'outer'. Hue wraps around at 1.
        float HueWeight(float hue, float centre, float inner, float outer)
        {
            float d = abs(hue - centre);
            d = min(d, 1.0 - d);
            return 1.0 - smoothstep(inner, outer, d);
        }

        // Gives a pixel the tint's hue, keeping its own shading
        float3 Retint(float3 rgb, float3 hsv, float4 tint, float weight)
        {
            float3 tinted = HsvToRgb(float3(tint.x, saturate(hsv.y * tint.y), saturate(hsv.z * tint.z)));
            return lerp(rgb, tinted, saturate(weight * tint.w));
        }

        // Greys have no colour of their own to keep, so they take the tint's saturation outright
        float3 RetintGrey(float3 rgb, float3 hsv, float4 tint, float weight)
        {
            float3 tinted = HsvToRgb(float3(tint.x, tint.y, saturate(hsv.z * tint.z)));
            return lerp(rgb, tinted, saturate(weight * tint.w));
        }

        // Keep these numbers in step with CoopSkinTint.cs, which does the same thing for the menu preview
        float3 TriTone(float3 rgb)
        {
            float3 hsv = RgbToHsv(rgb);

            // Below this the pixel counts as grey (metal, stone, shadows) and belongs to the "blacks" field
            float coloured = smoothstep(0.10, 0.20, hsv.y);

            // Wide windows that between them cover the whole colour wheel:
            // reds run from magenta round to orange (skin included), greens from yellow-green to teal,
            // blues from cyan to purple
            float reds = HueWeight(hsv.x, 0.97, 0.13, 0.17) * coloured;
            float blues = HueWeight(hsv.x, 0.63, 0.13, 0.17) * coloured;
            float greens = HueWeight(hsv.x, 0.33, 0.13, 0.17) * coloured;

            float3 result = rgb;
            result = Retint(result, hsv, _Tint1, reds);
            result = Retint(result, hsv, _Tint2, blues);
            result = Retint(result, hsv, _Tint3, greens);
            result = RetintGrey(result, hsv, _Tint4, 1.0 - coloured);
            return result;
        }

        void surf (Input IN, inout SurfaceOutput o)
        {
            half4 albedo = tex2D(_MainTex, IN.uv_MainTex);

            float3 rgb = TriTone(albedo.rgb);
            float grey = dot(rgb, float3(0.3, 0.59, 0.11));
            rgb = lerp(rgb, float3(grey, grey, grey), _Desaturate);
            albedo = half4(rgb, albedo.a) * _Color;

            #ifdef _NORMALMAP
                o.Normal = UnpackNormal(tex2D(_BumpMap, IN.uv_BumpMap));
            #endif
            #ifdef _EMISSION
                half3 emission = tex2D(_EmissionMap, IN.uv_EmissionMap).rgb * _EmissionColor;
                o.Albedo = albedo.rgb - emission; // Emission cancels out other lights
                o.Emission = emission;
            #else
                o.Albedo = albedo.rgb;
            #endif
            o.Alpha = albedo.a;

            // Fade: drop that share of pixels, in an even noise pattern
            if (_Fade > 0.0)
            {
                float2 pixel = floor(IN.screenPos.xy / IN.screenPos.w * _ScreenParams.xy);
                float noise = frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
                if (noise < _Fade)
                    o.Alpha = 0.0;
            }
        }
        ENDCG
    }
    FallBack "Daggerfall/Billboard"
}
