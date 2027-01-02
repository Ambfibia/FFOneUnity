Shader "Hidden/FFOne/WorldLightGlows"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Cull Off ZWrite Off ZTest LEqual
            Blend One One
            ColorMask RGB

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Bulb
            {
                float4 positionRadius;
                float4 color;
            };
            StructuredBuffer<Bulb> _FFLightGlows;
            float4 _FFWorldFog;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 offset : TEXCOORD0;
                half3 tint : TEXCOORD1;
            };

            Varyings Vert(uint vertex : SV_VertexID, uint instance : SV_InstanceID)
            {
                const float2 corners[6] = {
                    float2(-1, -1), float2(-1, 1), float2(1, 1),
                    float2(-1, -1), float2(1, 1), float2(1, -1)
                };
                Bulb bulb = _FFLightGlows[instance];
                float3 center = TransformWorldToView(bulb.positionRadius.xyz);
                float radius = bulb.positionRadius.w;
                // Place the glow at the near surface of its housing, retaining scene occlusion.
                center.z += min(radius * .35, .28);
                float depth = max(0, -center.z);
                float4 clip = mul(UNITY_MATRIX_P, float4(center, 1));
                float2 extent = radius * abs(float2(UNITY_MATRIX_P._m00, UNITY_MATRIX_P._m11));
                // Keep a small, stable core when a bulb projects to less than one pixel.
                extent = max(extent, 6 * clip.w / GetScaledScreenParams().xy);
                float fog = depth * _FFWorldFog.w * .5;
                Varyings output;
                output.offset = corners[vertex];
                output.positionCS = clip;
                output.positionCS.xy += output.offset * extent;
                output.tint = bulb.color.rgb * (bulb.color.a * exp(-fog * fog));
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half squared = dot(input.offset, input.offset);
                half core = saturate(1 - squared * 10);
                half halo = saturate(1 - squared);
                return half4(input.tint * (core + .32h * halo * halo * halo), 0);
            }
            ENDHLSL
        }
    }
}
