Shader "FFOne/Pavement"
{
    Properties
    {
        [MainTexture] _BaseMap("Albedo", 2D) = "white" {}
        [MainColor] _BaseColor("Color", Color) = (1,1,1,1)
        [NoScaleOffset] _ParallaxMap("Height (B)", 2D) = "white" {}
        _Parallax("Relief depth (metres)", Range(0, .08)) = 0
        _Metallic("Metallic", Range(0,1)) = 0
        _Smoothness("Smoothness", Range(0,1)) = 0
        [HideInInspector] _Cull("Cull", Float) = 2
        [HideInInspector] _ZWrite("Depth write", Float) = 1
        [HideInInspector] _AlphaToMask("Alpha to mask", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForwardOnly" }
            Stencil { Ref 1 WriteMask 3 Comp Always Pass Replace }
            Cull [_Cull]
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex LitPassVertex
            #pragma fragment PavementFragment
            #pragma multi_compile_instancing
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"
            #include "WorldParallax.hlsl"
            #include "WorldLighting.hlsl"
            float4 _FFWorldFog;

            // Sidewalks are opaque URP Lit meshes, separate from the terrain.
            void PavementFragment(Varyings input, out half4 color : SV_Target0)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                input.uv = ReliefUV(TEXTURE2D_ARGS(_ParallaxMap, sampler_ParallaxMap), input.uv, input.positionWS, _Parallax);
                LitPassFragment(input, color);
                UNITY_BRANCH if (_FFWorldDarkness.w > 0)
                {
                    half3 base = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).rgb * _BaseColor.rgb;
                    color.rgb = WorldNightLight(color.rgb, base, input.positionWS, input.positionCS, input.normalWS);
                }
                // Match the district and underwater fog of the adjacent ground.
                if (_FFWorldFog.a > 0)
                {
                    float depth = _FFWorldFog.a * max(0, -TransformWorldToView(input.positionWS).z);
                    color.rgb = SRGBToLinear(lerp(_FFWorldFog.rgb, LinearToSRGB(color.rgb), exp(-depth * depth)));
                }
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/SHADOWCASTER"
        UsePass "Universal Render Pipeline/Lit/DEPTHONLY"
        UsePass "Universal Render Pipeline/Lit/DEPTHNORMALS"
        UsePass "Universal Render Pipeline/Lit/META"
    }
    Fallback "Universal Render Pipeline/Lit"
}
