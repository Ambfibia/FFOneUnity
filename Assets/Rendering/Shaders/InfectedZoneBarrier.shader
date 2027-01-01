Shader "FFOne/InfectedZoneBarrier"
{
    Properties
    {
        [NoScaleOffset] _MainTex ("Source rings", 2D) = "gray" {}
        _Period ("Wave cycle (s)", Range(2, 20)) = 6
        _Intensity ("Intensity", Range(0, 3)) = 1
        [PerRendererData] _Span ("Width, half height, left Y, right Y", Vector) = (3, 1.5, 0, 0)
        [PerRendererData] _Emitter ("Generator center and radius", Vector) = (0, 0, 0, 0)
        [PerRendererData] _LeftEmitter ("Left generator", Vector) = (0, 0, 0, 0)
        [PerRendererData] _RightEmitter ("Right generator", Vector) = (0, 0, 0, 0)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent+10" }
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest LEqual
            ColorMask RGB
            Blend SrcAlpha One

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

            TEXTURE2D(_MainTex);
            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_TexelSize;
                float _Period, _Intensity;
            CBUFFER_END
            UNITY_INSTANCING_BUFFER_START(Barrier)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Span)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Emitter)
                UNITY_DEFINE_INSTANCED_PROP(float4, _LeftEmitter)
                UNITY_DEFINE_INSTANCED_PROP(float4, _RightEmitter)
            UNITY_INSTANCING_BUFFER_END(Barrier)
            float4 _FFWorldFog;

            struct Attributes
            {
                float3 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 world : TEXCOORD0;
                float3 center : TEXCOORD1;
                float3 left : TEXCOORD2;
                float3 right : TEXCOORD3;
            };

            float3 RelativePosition(float3 world, float4 emitter)
            {
                return emitter.w > 0 ? (world - emitter.xyz) / emitter.w : float3(2, 0, 0);
            }

            Varyings Vert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float4 span = UNITY_ACCESS_INSTANCED_PROP(Barrier, _Span);
                float4 emitter = UNITY_ACCESS_INSTANCED_PROP(Barrier, _Emitter);
                Varyings output;
                float3 world = TransformObjectToWorld(input.positionOS);
                output.positionCS = TransformWorldToHClip(world);
                output.world = world;
                output.center = RelativePosition(world, emitter);
                output.left = RelativePosition(world, UNITY_ACCESS_INSTANCED_PROP(Barrier, _LeftEmitter));
                output.right = RelativePosition(world, UNITY_ACCESS_INSTANCED_PROP(Barrier, _RightEmitter));
                // An unbound prefab preview has no world generator yet.
                if (emitter.w <= 0)
                {
                    float side = step(0, input.positionOS.x);
                    output.center = float3((side - 0.5) * span.x, world.y - lerp(span.z, span.w, side), 0) / span.y;
                }
                return output;
            }

            // Read a diameter of motttt.dds by radius. The original RGBA falloff
            // survives magnification without projecting the 128x128 block edges.
            half3 Rings(float radius, float footprint, float light)
            {
                half3 result = 0;
                UNITY_BRANCH if (radius < 1)
                {
                    float mip = log2(max(1, footprint * _MainTex_TexelSize.z * 0.5));
                    half4 tex = SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_TrilinearClamp,
                        float2(0.5 + radius * 0.5, 0.5), mip);
                    // Source fixed function: texture * primary DOUBLE, texture alpha.
                    // Fold the two coincident planes into the same additive pass.
                    result = SRGBToLinear(saturate(LinearToSRGB(tex.rgb) * (2 * light))) * (2 * tex.a);
                }
                return result;
            }

            half3 Layer(float3 radii, float3 footprint, float light)
            {
                return Rings(radii.x, footprint.x, light) + Rings(radii.y, footprint.y, light)
                    + Rings(radii.z, footprint.z, light);
            }

            half3 Wave(float3 radii, float3 footprint, float age, float emission)
            {
                half3 result = 0;
                UNITY_BRANCH if (age >= 0 && age < 1)
                {
                    // The clip starts at 1/80 scale and eases at both ends.
                    float scale = lerp(1.0 / 80.5, 1, lerp(smoothstep(0, 1, age), age, 0.25));
                    // Use the same diffuse level on both faces and across corners.
                    float light = 0.5 * (1 - age) + emission * (1 - smoothstep(0, 1, age));
                    result = Layer(radii / scale, footprint / scale, light);
                }
                return result;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 radii = float3(length(input.center), length(input.left), length(input.right));
                float3 footprint = fwidth(radii);
                // EPbarrier1 nif-default (#1093), in frames at 30 Hz. Plane03
                // and Plane10 use the non-emissive variant of the material.
                float frame = frac(_Time.y / _Period) * 180;
                const float emission = 0.705882;
                // Keep a faint impression at full reach during the gap between bursts.
                half3 color = Layer(radii, footprint, 0.5 * emission)
                    + Wave(radii, footprint, frame / 60, emission)
                    + Wave(radii, footprint, (frame - 20) / 50, 0)
                    + Wave(radii, footprint, (frame - 30) / 50, emission)
                    + Wave(radii, footprint, (frame - 40) / 60, emission)
                    + Wave(radii, footprint, (frame - 80) / 60, emission)
                    + Wave(radii, footprint, (frame - 120) / 60, emission);

                float viewDistance = distance(GetCameraPositionWS(), input.world);
                float density = _FFWorldFog.a * 0.45;
                float fade = smoothstep(0.25, 2, viewDistance) * exp(-density * density * viewDistance * viewDistance);
                return half4(color * _Intensity, fade);
            }
            ENDHLSL
        }
    }
}
