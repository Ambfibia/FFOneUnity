Shader "FFOne/NativeWater"
{
    Properties
    {
        _BumpMap("Accepted bump",2D)="bump"{}
        _ReflectiveColor("Accepted reflective gradient",2D)="white"{}
        _Fresnel("Retained Fresnel",2D)="white"{}
        _Color("Source color",Vector)=(1,1,1,1)
        _HorizonColor("Horizon",Vector)=(.5,.5,.5,1)
        _FoamColor("Foam",Vector)=(1,1,1,1)
        _RefrColor("Retained refraction",Vector)=(1,1,1,1)
        WaveSpeed("Wave speed",Vector)=(1,1,1,1)
        _WaveScale("Wave scale",Float)=.1
        _InfectionPulse("Infection pulse strength",Range(0,1))=0
        _AerialTint("Aerial tint and opacity",Vector)=(1,1,1,0)
        _ReflDistort("Retained reflection distortion",Float)=0
        _RefrDistort("Retained refraction distortion",Float)=0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+2" "RenderType"="Transparent" }
        Pass
        {
            // ffWater writes the surface before the additive waterfall and spray.
            // Without its depth the submerged end of the stream shows through.
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite On
            ColorMask RGB
            Cull Back
            HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            TEXTURE2D(_BumpMap); SAMPLER(sampler_BumpMap);
            TEXTURE2D(_ReflectiveColor); SAMPLER(sampler_ReflectiveColor);
            float4 _FFWorldFog;
            CBUFFER_START(UnityPerMaterial)
            float4 _Color,_HorizonColor,_FoamColor,_RefrColor,WaveSpeed,_AerialTint;
            float _WaveScale,_ReflDistort,_RefrDistort,_InfectionPulse;
            CBUFFER_END
            float _FFWorldElapsedSeconds;
            struct Input { float4 position:POSITION; float3 normal:NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Output { float4 position:SV_POSITION; float3 world:TEXCOORD0; float3 normal:TEXCOORD1; float2 uvA:TEXCOORD2; float2 uvB:TEXCOORD3; };
            Output Vertex(Input value)
            {
                UNITY_SETUP_INSTANCE_ID(value);
                Output result; result.world=TransformObjectToWorld(value.position.xyz); result.position=TransformWorldToHClip(result.world);
                result.normal=normalize(TransformObjectToWorldNormal(value.normal));
                float4 phase=(WaveSpeed*(_FFWorldElapsedSeconds/20)+float4(-value.position.x,value.position.z,-value.position.x,value.position.z))*_WaveScale;
                result.uvA=phase.xy*float2(.4,.45); result.uvB=phase.wz; return result;
            }
            half4 Fragment(Output value):SV_Target
            {
                // Infinite projection keeps whole neighbouring tiles in the
                // raster pass. Discard water beyond the finite culling plane.
                float eyeDepth = max(-TransformWorldToView(value.world).z, 0);
                float rangeRatio = eyeDepth / _ProjectionParams.z;
                clip(1 - rangeRatio);
                float3 bump=SAMPLE_TEXTURE2D(_BumpMap,sampler_BumpMap,float2(value.uvA.x,1-value.uvA.y)).rgb+SAMPLE_TEXTURE2D(_BumpMap,sampler_BumpMap,float2(value.uvB.x,1-value.uvB.y)).rgb-1;
                float3 view=normalize(GetCameraPositionWS()-value.world); view.x=-view.x;
                float coordinate=dot(view.xzy,bump);
                half4 reflection=SAMPLE_TEXTURE2D(_ReflectiveColor,sampler_ReflectiveColor,float2(coordinate,.5));
                half3 horizon=lerp(LinearToSRGB(reflection.rgb),_HorizonColor.rgb,reflection.a);
                half3 foam=lerp(_FoamColor.rgb,horizon,value.normal.y);
                float pulse = .5 - .5 * cos(_FFWorldElapsedSeconds * 3.14159265);
                half3 color = SRGBToLinear(foam * _Color.rgb);
                color = lerp(color, color * 1.35, _InfectionPulse * pulse);
                // In the bridge flyover, the high view sees a deep pool below the skyline.
                // Keep the near-surface wave treatment as the camera descends.
                half aerial = smoothstep(60, 110, GetCameraPositionWS().y - value.world.y) * _AerialTint.a;
                half alpha = saturate(reflection.a * _HorizonColor.a * 2 * _Color.a);
                color = lerp(color, color * _AerialTint.rgb, aerial);
                // Neighbour water extends beyond the terrain and culling plane.
                // Match the terrain fog in encoded colour, including the distant waves.
                float depth = eyeDepth * _FFWorldFog.a;
                float transmission = exp(-depth * depth);
                color = SRGBToLinear(lerp(_FFWorldFog.rgb, LinearToSRGB(color), transmission));
                float horizonFade = smoothstep(.85, 1, rangeRatio);
                half opacity = lerp(alpha, 1, aerial) * (1 - horizonFade);
                if (opacity <= 0) discard;
                return half4(color, opacity);
            }
            ENDHLSL
        }
    }
}
