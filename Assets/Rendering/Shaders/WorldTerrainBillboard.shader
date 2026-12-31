Shader "FFOne/WorldTerrainBillboard"
{
    Properties
    {
        _MainTex("Detail texture", 2D) = "white" {}
        _WavingTint("Fade color", Color) = (.7,.6,.5,0)
        _WaveAndDistance("Wave and distance", Vector) = (12,3.6,1,1)
        _Cutoff("Cutoff", Float) = .5
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="GrassBillBoard" "Queue"="Geometry+200" "DisableBatching"="True" }
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull Off ZWrite On
            HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/Shaders/Terrain/WavingGrassInput.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

            float4 _FFWorldAmbienceLight, _FFWorldFog, _FFGrassContact;
            struct Attributes
            {
                float4 positionOS : POSITION;
                float4 tangent : TANGENT;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float eyeDepth : TEXCOORD1;
                half4 color : COLOR;
            };
            Varyings Vertex(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings output;
                // Terrain stores billboard corner offsets in the tangent, unlike baked grass meshes.
                // All four corners share the root. Compress only the height, leaving
                // the base planted, and attenuate wind as the blade folds down.
                float3 delta = TransformObjectToWorld(input.positionOS.xyz) - _FFGrassContact.xyz;
                float pressure = _FFGrassContact.w * (1 - smoothstep(.08, .95, dot(delta.xz, delta.xz)))
                    * (1 - smoothstep(.18, .65, abs(delta.y)));
                float2 offset = input.tangent.xy;
                offset.y *= 1 - .82 * pressure;
                TerrainBillboardGrass(input.positionOS, offset);
                output.color = TerrainWaveGrass(input.positionOS, offset.y, input.color);
                float3 world = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(world);
                output.eyeDepth = max(-TransformWorldToView(world).z, 0);
                output.uv = input.uv;
                return output;
            }
            float4 Fragment(Varyings input) : SV_Target
            {
                float4 value = SampleBaseMap(input.uv) * input.color;
                clip(value.a - _Cutoff);
                // Match WorldTerrainGrass. The world composite treats inverse alpha as glow.
                float3 light = lerp(1.0, _FFWorldAmbienceLight.rgb, saturate(_FFWorldAmbienceLight.a));
                float depth = _FFWorldFog.a * input.eyeDepth;
                float3 color = lerp(_FFWorldFog.rgb, LinearToSRGB(value.rgb) * light, exp(-depth * depth));
                return float4(SRGBToLinear(color), 1);
            }
            ENDHLSL
        }
    }
}
