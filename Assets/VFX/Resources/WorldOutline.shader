Shader "Hidden/FFOne/WorldOutline"
{
    Properties
    {
        _OutlineMask("World surface mask", Float) = 0
        _OutlineRef("Surface reference", Float) = 0
        _OutlineCompare("Surface comparison", Float) = 6
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            Stencil { Ref [_OutlineRef] ReadMask [_OutlineMask] Comp [_OutlineCompare] Pass Keep }
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Outline
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            float4 _FFWorldFog;

            float EyeDepth(float2 uv)
            {
                float z = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, uv, 0).r;
                return unity_OrthoParams.w > .5 ? LinearDepthToEyeDepth(z) : LinearEyeDepth(z, _ZBufferParams);
            }

            // Only ink the nearer side of a break. Opposing samples cancel
            // planar slopes, including a road seen at a grazing angle.
            float Ridge(float center, float a, float b, float pixel)
            {
                float nearSlope = min(abs(a - center), abs(b - center));
                return smoothstep(.5, 1.8, (a + b - 2 * center) / (pixel + nearSlope));
            }

            half4 Outline(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;
                // Depth may be a RenderGraph alias without a material texel
                // size. Use the actual scaled viewport, including upscalers.
                float2 size = GetScaledScreenParams().xy;
                float stroke = clamp(round(size.y / 600.0), 1, 4);
                float2 stepUV = stroke / size;
                float z = EyeDepth(uv);
                float pixel = 2 * (unity_OrthoParams.w > .5 ? 1 : z) * stepUV.y / abs(UNITY_MATRIX_P._m11);
                float x = Ridge(z, EyeDepth(uv - float2(stepUV.x, 0)), EyeDepth(uv + float2(stepUV.x, 0)), pixel);
                float y = Ridge(z, EyeDepth(uv - float2(0, stepUV.y)), EyeDepth(uv + float2(0, stepUV.y)), pixel);
                float fog = _FFWorldFog.a * z;
                // Preserve black ink in the player's immediate surroundings.
                // Only fade the outline as the surface enters distance fog.
                return half4(0, 0, 0, max(x, y) * (1 - smoothstep(.5, 1.9, fog)));
            }
            ENDHLSL
        }
    }
}
