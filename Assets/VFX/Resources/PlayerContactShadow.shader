Shader "FFOne/PlayerContactShadow"
{
    SubShader
    {
        Tags { "Queue"="Transparent+1" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };
            Varyings Vert(Attributes input)
            {
                Varyings output;
                // Treehouse grass writes depth up to 5.3 cm above the collider.
                // Add 3.5 cm to the plane's 2.5 cm clearance along the view ray
                // so the footprint stays put. Limit the bias at grazing angles.
                float3 world = TransformObjectToWorld(input.positionOS.xyz);
                float3 normal = TransformObjectToWorldNormal(float3(0, 1, 0));
                float3 view = GetWorldSpaceNormalizeViewDir(world);
                world += view * (.035 / max(dot(normal, view), .2));
                output.positionCS = TransformWorldToHClip(world);
                output.uv = input.uv * 2 - 1;
                return output;
            }
            half4 Frag(Varyings input) : SV_Target
            {
                float radius = length(input.uv);
                // Blending is linear. Keep a dark core wide enough to show
                // around both boots and soften only the outer edge.
                float alpha = .66 * (1 - smoothstep(.40, 1, radius));
                return half4(0, 0, 0, alpha);
            }
            ENDHLSL
        }
    }
}
