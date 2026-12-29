Shader "Hidden/FFOne/WorldUnderwater"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Fragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Assets/Rendering/Shaders/WaterClock.hlsl"
            float4 _Immersion;
            float4 _Waterline;

            half4 Fragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;
                float2 p = uv * 2 - 1;
                float t = WaterSeconds();
                float2 wave = sin(uv.yx * float2(32, 18) + t * float2(1.7, -1.2));
                wave += .6 * sin((uv.xy + uv.yx) * float2(17, 27) - t * 1.4);
                // URP already applies the target's Y orientation to screen UVs.
                float2 screen = GetNormalizedScreenSpaceUV(input.positionCS);
                float level = (_Waterline.x + dot(screen, _Waterline.yz)) / _Waterline.w;
                level += wave.y * .006 * _Immersion.w;
                float strength = smoothstep(-.012, .012, level) * lerp(.8, 1, _Immersion.x);
                float2 offset = wave * .003 * strength * _Immersion.w * saturate(1 - p * p);
                half4 scene = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv + offset);
                half3 filter = lerp(half3(.34, .82, .96), half3(.68, .93, .26), _Immersion.y);
                half3 haze = lerp(half3(.008, .108, .165), half3(.079, .24, .013), _Immersion.y);
                half3 submerged = scene.rgb * filter + haze * (.42 + .08 * wave.x);
                submerged *= (1 - .16 * dot(p, p)) * (1 - .48 * _Immersion.z);
                half3 result = lerp(scene.rgb, submerged, strength);
                half rim = 1 - smoothstep(.001, .009, abs(level));
                result = lerp(result, lerp(half3(.54, 1, 1), half3(.7, 1, .1), _Immersion.y), rim * .55);
                return half4(result, scene.a);
            }
            ENDHLSL
        }
    }
}
