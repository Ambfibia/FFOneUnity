Shader "FFOne/InfectedZoneBarrier"
{
    Properties
    {
        _Tint ("Field color", Color) = (0.54, 0.96, 1, 1)
        _CellHeight ("Cell height (m)", Range(0.2, 2)) = 0.72
        _Period ("Sweep period (s)", Range(2, 20)) = 10
        _Intensity ("Intensity", Range(0, 3)) = 1
        [PerRendererData] _Span ("Width, half height, left Y, right Y", Vector) = (3, 1.5, 0, 0)
        [PerRendererData] _OpenEnds ("Open ends", Vector) = (1, 1, 0, 0)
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
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _Tint;
                float _CellHeight, _Period, _Intensity;
            CBUFFER_END
            UNITY_INSTANCING_BUFFER_START(Barrier)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Span)
                UNITY_DEFINE_INSTANCED_PROP(float4, _OpenEnds)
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
                float2 grid : TEXCOORD1;
                float3 edge : TEXCOORD2;
                float3 normal : TEXCOORD3;
            };

            Varyings Vert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float4 span = UNITY_ACCESS_INSTANCED_PROP(Barrier, _Span);
                float2 open = UNITY_ACCESS_INSTANCED_PROP(Barrier, _OpenEnds).xy;
                Varyings output;
                float3 world = TransformObjectToWorld(input.positionOS);
                output.positionCS = TransformWorldToHClip(world);
                output.world = world;
                output.normal = TransformObjectToWorldDir(float3(0, 0, 1));
                // Fit whole pairs of columns between joins. Rows and sweep share
                // world height, including where two panels turn a corner.
                float side = step(0, input.positionOS.x);
                float columns = max(1, round(span.x / (1.55 * _CellHeight)));
                output.grid = float2(side * columns, world.y / _CellHeight);
                float2 ends = float2(side, 1 - side) * span.x;
                float center = lerp(span.z, span.w, side);
                output.edge = float3(ends + (1 - open) * 4, (world.y - center) / span.y);
                return output;
            }

            // Signed distance to the horizontal and diagonal sides in two
            // staggered rows of flat-topped hexagons.
            float HexEdge(float2 grid)
            {
                float2 p = abs(frac(grid + 0.5) - 0.5);
                return 0.5 - max(p.y, dot(p, float2(1.5, 0.5)));
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 grid = input.grid;
                float edge = max(HexEdge(grid), HexEdge(grid + 0.5));
                float pixel = max(fwidth(grid.x) * 1.55, fwidth(grid.y));
                float width = 0.034 + pixel * 0.42;
                float rim = exp2(-edge * edge / (width * width)) * (0.034 / width);
                float halo = exp2(-edge * edge * 68);
                float cells = (rim + 0.22 * halo) * (1 - smoothstep(0.16, 0.42, pixel));

                // A soft crest travels down the field. The lattice stays still
                // and lingers behind it before fading back to a faint veil.
                float phase = frac(_Time.y / _Period + input.world.y / 40);
                float crest = min(phase, 1 - phase);
                float wave = exp2(-crest * crest * 1050);
                float pulse = smoothstep(0, 0.21, phase) * (1 - smoothstep(0.31, 0.68, phase));
                float light = 0.07 + 0.93 * pulse + 0.26 * wave;
                float energy = cells * light * 0.24;
                float veil = 0.015 + 0.032 * pulse + 0.19 * wave;

                float fade = smoothstep(0, 4, min(input.edge.x, input.edge.y));
                fade *= 1 - smoothstep(0.74, 1, abs(input.edge.z));
                float3 view = GetCameraPositionWS() - input.world;
                float viewDistance = length(view);
                float facing = abs(dot(view, input.normal)) / max(0.001, viewDistance);
                fade *= smoothstep(0.02, 0.46, facing);
                float density = max(0.017, _FFWorldFog.a);
                fade *= smoothstep(0.25, 2, viewDistance) * exp(-density * density * viewDistance * viewDistance);
                fade *= _Intensity * _Tint.a;
                float3 radiance = _Tint.rgb * (energy + veil * 0.56);
                return half4(radiance * fade, saturate((energy * 0.32 + veil) * fade));
            }
            ENDHLSL
        }
    }
}
