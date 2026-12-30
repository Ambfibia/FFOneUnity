Shader "Hidden/FFOne/WorldGlow"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
        TEXTURE2D_X(_FFGlowTexture);
        float3 _FFWorldTint;

        float4 Encoded(float2 uv)
        {
            float4 c = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv);
            return float4(LinearToSRGB(c.rgb), c.a);
        }

        float4 Tap(float2 uv, float radius)
        {
            float2 d = _BlitTexture_TexelSize.xy * radius;
            return .25 * (Encoded(uv - d) + Encoded(uv + d) +
                Encoded(uv + float2(d.x, -d.y)) + Encoded(uv + float2(-d.x, d.y)));
        }

        // The legacy mask is inverse opacity, not a luminance threshold.
        float4 Mask(Varyings input) : SV_Target
        {
            float4 c = Tap(input.texcoord, 1);
            return float4(SRGBToLinear(c.rgb * (20.0 / 255.0) * (1 - saturate(c.a))), 0);
        }

        float4 Blur0(Varyings input) : SV_Target { return float4(SRGBToLinear(Tap(input.texcoord, .5).rgb), 0); }
        float4 Blur1(Varyings input) : SV_Target { return float4(SRGBToLinear(Tap(input.texcoord, 1.5).rgb), 0); }
        float4 Blur2(Varyings input) : SV_Target { return float4(SRGBToLinear(Tap(input.texcoord, 2.5).rgb), 0); }
        float4 Blur3(Varyings input) : SV_Target { return float4(SRGBToLinear(Tap(input.texcoord, 3.5).rgb), 0); }
        float3 DistrictLight(float3 encoded)
        {
            // Preserve low values on dark walls and the silhouettes in front
            // of them. Bright ground and props receive the full district tint.
            float level = max(encoded.r, max(encoded.g, encoded.b));
            return encoded * lerp(1.0, _FFWorldTint, smoothstep(.04, .5, level));
        }
        float4 TintOnly(Varyings input) : SV_Target
        {
            float4 c = Encoded(input.texcoord);
            return float4(SRGBToLinear(DistrictLight(c.rgb)), c.a);
        }
        float4 Compose(Varyings input) : SV_Target
        {
            float4 c = Encoded(input.texcoord);
            float3 glow = SAMPLE_TEXTURE2D_X(_FFGlowTexture, sampler_LinearClamp, input.texcoord).rgb;
            return float4(SRGBToLinear(saturate(DistrictLight(c.rgb) + LinearToSRGB(glow) * 3.6)), c.a);
        }
        ENDHLSL
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Mask
            ENDHLSL
        }
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Blur0
            ENDHLSL
        }
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Blur1
            ENDHLSL
        }
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Blur2
            ENDHLSL
        }
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Blur3
            ENDHLSL
        }
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Compose
            ENDHLSL
        }
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment TintOnly
            ENDHLSL
        }
    }
}
