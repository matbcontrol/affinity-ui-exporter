// Composites the gamma UI buffer of AffinityGammaUIFeature over the camera colour.
// _BlitTexture: camera colour (linear). _AffinityGammaUITex: UI, premultiplied, sRGB-encoded values in a UNorm texture.
// The "over" operation happens in sRGB space, like Affinity: out = ui + scene * (1 - ui.a).
// Written without SRP includes so the package compiles in projects without URP; Blitter draws a
// procedural full-screen triangle and sets _BlitTexture / _BlitScaleBias.
Shader "Hidden/Affinity UI Exporter/Gamma Composite"
{
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Cull Off ZWrite Off ZTest Always Blend Off

        Pass
        {
            Name "GammaComposite"
        CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #include "UnityCG.cginc"

            UNITY_DECLARE_TEX2D(_BlitTexture);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_AffinityGammaUITex);
            float4 _BlitScaleBias;

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv  : TEXCOORD0;
            };

            v2f vert(uint id : SV_VertexID)
            {
                v2f o;
                float2 p = float2((id << 1) & 2, id & 2);
                o.pos = float4(p * 2.0 - 1.0, UNITY_NEAR_CLIP_VALUE, 1.0);
                #if UNITY_UV_STARTS_AT_TOP
                float2 uv = float2(p.x, 1.0 - p.y);
                #else
                float2 uv = p;
                #endif
                o.uv = uv * _BlitScaleBias.xy + _BlitScaleBias.zw;
                return o;
            }

            float3 SrgbToLinear(float3 c)
            {
                return c <= 0.04045 ? c / 12.92 : pow((c + 0.055) / 1.055, 2.4);
            }

            float3 LinearToSrgb(float3 c)
            {
                return c <= 0.0031308 ? c * 12.92 : 1.055 * pow(c, 1.0 / 2.4) - 0.055;
            }

            float4 frag(v2f i) : SV_Target
            {
                float4 scene = UNITY_SAMPLE_TEX2D(_BlitTexture, i.uv);
                float4 ui = UNITY_SAMPLE_TEX2D_SAMPLER(_AffinityGammaUITex, _BlitTexture, i.uv);
                if (ui.a <= 0.0 && max(ui.r, max(ui.g, ui.b)) <= 0.0)
                    return scene; // no UI here: keep the scene untouched (HDR values included)
                float3 g = ui.rgb + LinearToSrgb(saturate(scene.rgb)) * (1.0 - ui.a);
                return float4(SrgbToLinear(saturate(g)), ui.a + scene.a * (1.0 - ui.a));
            }
        ENDCG
        }
    }
}
