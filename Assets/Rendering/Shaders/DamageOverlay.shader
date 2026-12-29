Shader "FFOne/DamageOverlay"
{
    Properties
    {
        _Hit ("Hit", Color) = (1, .22, .08, .28)
        _Critical ("Critical hit", Color) = (1, .08, .02, .44)
        _Infection ("Infection", Color) = (.45, 1, .04, .23)
        _Width ("Edge width", Range(.01, 1)) = .38
        [HideInInspector] _DamageWeights ("Weights", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Name "Damage overlay"
            ZWrite Off ZTest Always Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Fragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Hit, _Critical, _Infection, _DamageWeights;
                half _Width;
            CBUFFER_END

            half4 Fragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half2 offset = abs(input.texcoord * 2 - 1);
                half2 edge = smoothstep(1 - _Width, 1, offset);
                half3 opacity = _DamageWeights.xyz * half3(_Hit.a, _Critical.a, _Infection.a);
                half total = opacity.x + opacity.y + opacity.z;
                half3 tint = (_Hit.rgb * opacity.x + _Critical.rgb * opacity.y + _Infection.rgb * opacity.z)
                    / max(total, .0001h);
                return half4(tint, saturate(total) * (edge.x + edge.y - edge.x * edge.y));
            }
            ENDHLSL
        }
    }
}
