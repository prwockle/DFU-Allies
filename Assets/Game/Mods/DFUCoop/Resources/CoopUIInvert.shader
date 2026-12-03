// Inverts whatever is already drawn under a rect (pressed look for co-op buttons, see CoopUi.DrawInverted).
// Lives in Resources so it is included in builds and can be found by name.
Shader "CoopMod/UIInvert" {
    SubShader {
        Tags { "Queue" = "Overlay" "IgnoreProjector" = "True" "RenderType" = "Transparent" }
        Cull Off
        ZWrite Off
        ZTest Always
        Lighting Off
        // colour = 1 - destination; destination alpha untouched
        Blend OneMinusDstColor Zero, Zero One

        Pass {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float4 vert(float4 vertex : POSITION) : SV_POSITION {
                return UnityObjectToClipPos(vertex);
            }

            fixed4 frag() : SV_Target {
                return fixed4(1, 1, 1, 1);
            }
            ENDCG
        }
    }
}
