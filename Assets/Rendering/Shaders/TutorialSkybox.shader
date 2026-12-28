Shader "FFOne/TutorialSkybox"
{
    Properties
    {
        [NoScaleOffset] _FusionStar("Planet Fusion", 2D) = "black" {}
        _FusionStarScale("Planet scale", Float) = 1
        _Tint("Encoded sky tint", Vector) = (.5,.5,.5,1)
        _FrontTex("Front", 2D) = "white" {}
        _BackTex("Back", 2D) = "white" {}
        _LeftTex("Left", 2D) = "white" {}
        _RightTex("Right", 2D) = "white" {}
        _UpTex("Up", 2D) = "white" {}
        _DownTex("Down", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" }
        Cull Off ZWrite Off
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
        TEXTURE2D(_FrontTex); SAMPLER(sampler_FrontTex);
        TEXTURE2D(_BackTex); SAMPLER(sampler_BackTex);
        TEXTURE2D(_LeftTex); SAMPLER(sampler_LeftTex);
        TEXTURE2D(_RightTex); SAMPLER(sampler_RightTex);
        TEXTURE2D(_UpTex); SAMPLER(sampler_UpTex);
        TEXTURE2D(_DownTex); SAMPLER(sampler_DownTex);
        float4 _FrontTex_ST, _BackTex_ST, _LeftTex_ST, _RightTex_ST, _UpTex_ST, _DownTex_ST;
        TEXTURE2D(_FusionStar); SAMPLER(sampler_FusionStar);
        float _FusionStarScale;
        float4 _Tint;
        float4 _FFWorldFog;
        struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
        struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float3 ray : TEXCOORD1; };
        Varyings Vertex(Attributes input)
        {
            Varyings output;
            output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
            output.uv = input.uv;
            output.ray = TransformObjectToWorldDir(input.positionOS.xyz, false);
            return output;
        }
        // The source fixed-function texture matrices scale the side faces
        // around their (0,1) pivot. Unity's six-sided skybox ignores these
        // matrices, placing clouds at the horizon instead of the cyan band.
        float2 SideUV(float2 uv, float4 st) { return (uv - float2(0,1)) * st.xy + float2(0,1) + st.zw; }
        half4 Palette(float3 ray, half4 sample)
        {
            half3 sky = SRGBToLinear(saturate(LinearToSRGB(sample.rgb) * _Tint.rgb * 2));
            // A high camera sees the lower sky beyond a finite set of terrain
            // meshes. Match their fog limit before the visible horizon.
            if (_FFWorldFog.a > 0)
            {
                float elevation = normalize(ray).y;
                sky = lerp(SRGBToLinear(_FFWorldFog.rgb), sky, smoothstep(0, .18, elevation));
            }
            // FusionStar is a 10 x 10 plane at (0, 8, 12) relative to the camera,
            // fixed to the world axes. Intersect the sky ray so it never clips terrain.
            float2 uv = (ray.xy * (12 / max(ray.z, .0001)) - float2(0, 8)) / (10 * max(_FusionStarScale, .001)) + .5;
            half4 planet = SAMPLE_TEXTURE2D(_FusionStar, sampler_FusionStar, saturate(uv));
            half mask = ray.z > 0 && all(uv >= 0) && all(uv <= 1) ? planet.a : 0;
            return half4(lerp(sky, planet.rgb, mask), 1);
        }
        half4 Front(Varyings i) : SV_Target { return Palette(i.ray, SAMPLE_TEXTURE2D(_FrontTex,sampler_FrontTex,SideUV(i.uv,_FrontTex_ST))); }
        half4 Back(Varyings i) : SV_Target { return Palette(i.ray, SAMPLE_TEXTURE2D(_BackTex,sampler_BackTex,SideUV(i.uv,_BackTex_ST))); }
        half4 Left(Varyings i) : SV_Target { return Palette(i.ray, SAMPLE_TEXTURE2D(_LeftTex,sampler_LeftTex,SideUV(i.uv,_LeftTex_ST))); }
        half4 Right(Varyings i) : SV_Target { return Palette(i.ray, SAMPLE_TEXTURE2D(_RightTex,sampler_RightTex,SideUV(i.uv,_RightTex_ST))); }
        half4 Up(Varyings i) : SV_Target { return Palette(i.ray, SAMPLE_TEXTURE2D(_UpTex,sampler_UpTex,(_FrontTex_ST.y > 1 ? float2(1-i.uv.y,i.uv.x) : i.uv)*_UpTex_ST.xy+_UpTex_ST.zw)); }
        half4 Down(Varyings i) : SV_Target { return Palette(i.ray, SAMPLE_TEXTURE2D(_DownTex,sampler_DownTex,i.uv*_DownTex_ST.xy+_DownTex_ST.zw)); }
        ENDHLSL
        Pass { HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Front
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Back
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Left
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Right
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Up
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Down
        ENDHLSL }
    }
}
