#ifndef FFONE_WORLD_SHADOWS
#define FFONE_WORLD_SHADOWS

float3 _LightDirection;
float3 _LightPosition;

float4 WorldShadowPosition(float3 positionWS, float3 normalWS)
{
    #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
        float3 lightDirection = normalize(_LightPosition - positionWS);
    #else
        float3 lightDirection = _LightDirection;
    #endif
    float3 biased = ApplyShadowBias(positionWS, normalWS, lightDirection);
    return ApplyShadowClamping(TransformWorldToHClip(biased));
}

// Native materials combine their palette in sRGB. Retain ambient colour in
// full shade and let URP fade the last cascade into the surrounding district.
half3 WorldShadowTint(float3 positionWS)
{
    half3 tint = 1;
    if (MainLightShadowsAvailable())
    {
        half fade = GetMainLightShadowFade(positionWS);
        UNITY_BRANCH if (fade < 1)
        {
            float4 coord = TransformWorldToShadowCoord(positionWS, false);
            half attenuation = SampleMainLightRealtimeShadow(coord, false);
            tint = lerp(half3(.67h, .62h, .78h), 1, lerp(attenuation, 1, fade));
        }
    }
    return tint;
}

#endif
