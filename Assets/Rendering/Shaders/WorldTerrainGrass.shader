Shader "FFOne/WorldTerrainGrass"
{
    Properties { _MainTex("Accepted detail atlas", 2D) = "white" {} }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="TransparentCutout" "Queue"="AlphaTest" }
        Pass
        {
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull Off ZWrite On
            HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Fragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            float4 _FFWorldAmbienceLight, _FFWorldFog;
            float4 _FFGrassWind;
            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
            struct Attributes { float4 positionOS:POSITION; float2 uv:TEXCOORD0; float4 color:COLOR; };
            struct Varyings { float4 positionCS:SV_POSITION; float2 uv:TEXCOORD0; float4 color:COLOR; float eyeDepth:TEXCOORD1; };
            Varyings Vertex(Attributes input)
            {
                float3 world = TransformObjectToWorld(input.positionOS.xyz);
                world.xz += input.uv.y * _FFGrassWind.xy * (.06 + .02 * sin(dot(world.xz, _FFGrassWind.xy) - 4 * _Time.y));
                Varyings output; output.positionCS=TransformWorldToHClip(world);
                output.eyeDepth=max(-TransformWorldToView(world).z, 0);
                output.uv=input.uv; output.color=input.color; return output;
            }
            float4 Fragment(Varyings input):SV_Target
            {
                float4 value=SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,input.uv)*input.color;
                clip(value.a-.5);
                float3 light=lerp(1.0, _FFWorldAmbienceLight.rgb, saturate(_FFWorldAmbienceLight.a));
                float depth=_FFWorldFog.a*input.eyeDepth;
                value.rgb=SRGBToLinear(lerp(_FFWorldFog.rgb, LinearToSRGB(value.rgb)*light, exp(-depth*depth)));
                // Coverage ends at clip(). The world composite reads inverse alpha
                // as glow, even behind later RGB-only surfaces such as tree bark.
                return float4(value.rgb, 1);
            }
            ENDHLSL
        }
    }
}
