Shader "Hidden/FFOne/PlayerSilhouette"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        float4 MaskVertex(float3 positionOS : POSITION) : SV_POSITION
        {
            float3 positionVS = TransformWorldToView(TransformObjectToWorld(positionOS));
            // One centimetre of tolerance for the avatar's own depth. In an
            // orthographic view this leaves the on-screen footprint unchanged.
            positionVS.z += .01;
            return TransformWViewToHClip(positionVS);
        }

        half4 MaskFragment() : SV_Target { return 1; }
        ENDHLSL

        // R covers the whole avatar. G is the union of visible fragments,
        // so the far arm cannot paint a silhouette over the visible torso.
        Pass
        {
            ColorMask R
            HLSLPROGRAM
            #pragma vertex MaskVertex
            #pragma fragment MaskFragment
            ENDHLSL
        }
        Pass
        {
            ZTest LEqual
            ColorMask G
            HLSLPROGRAM
            #pragma vertex MaskVertex
            #pragma fragment MaskFragment
            ENDHLSL
        }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Composite
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            half2 MaskAt(float2 uv)
            {
                return SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_PointClamp, uv).rg;
            }

            half4 Composite(Varyings input) : SV_Target
            {
                float2 uv = input.texcoord;
                half2 mask = MaskAt(uv);
                clip(mask.r - mask.g - .5);
                float2 d = _BlitTexture_TexelSize.xy * 1.5;
                half inside = min(min(MaskAt(uv + float2(d.x, 0)).r, MaskAt(uv - float2(d.x, 0)).r),
                                  min(MaskAt(uv + float2(0, d.y)).r, MaskAt(uv - float2(0, d.y)).r));
                return lerp(half4(1, 1, 1, .95), half4(.035, .6, 1, .52), inside);
            }
            ENDHLSL
        }
    }
}
