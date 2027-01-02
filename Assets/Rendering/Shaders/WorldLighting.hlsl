#ifndef FFONE_WORLD_LIGHTING
#define FFONE_WORLD_LIGHTING

// Bound only while rendering the world camera. X is indoor light exposure (0 outside),
// Y also fades in local lighting across the outdoor night districts.
// Z enables local light on scenery near an active point source in daylight.
// W stores the additional night-time dimming, independent of indoor lighting.
float4 _FFWorldDarkness;

half3 WorldLocalLight(float3 positionWS, float4 positionCS, half3 normalWS, half wrap, out half3 incident)
{
    half3 reflected = 0;
    incident = 0;
    #if defined(_ADDITIONAL_LIGHTS)
        InputData inputData = (InputData)0;
        inputData.positionWS = positionWS;
        inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(positionCS);
        uint lightCount = GetAdditionalLightsCount();
        LIGHT_LOOP_BEGIN(lightCount)
            Light lamp = GetAdditionalLight(lightIndex, positionWS, half4(1, 1, 1, 1), true);
            half diffuse = lerp(saturate(dot(normalWS, lamp.direction)), 1, wrap);
            half3 incoming = lamp.color * (lamp.distanceAttenuation * diffuse);
            incident += incoming;
            reflected += incoming * lamp.shadowAttenuation;
        LIGHT_LOOP_END
    #endif
    return reflected;
}

half3 WorldLocalLight(float3 positionWS, float4 positionCS, half3 normalWS, half wrap)
{
    half3 incident;
    return WorldLocalLight(positionWS, positionCS, normalWS, wrap, incident);
}

half3 WorldSkyAttenuation()
{
    half3 tint = lerp(1, half3(.06h, .13h, .25h), _FFWorldDarkness.w);
    return tint * tint;
}

// Keep the direct contribution of nearby lamps while fading the sky and sun.
half3 WorldNightLight(half3 lit, half3 albedo, float3 positionWS, float4 positionCS, half3 normalWS)
{
    half3 result = lit;
    UNITY_BRANCH if (_FFWorldDarkness.w > 0)
    {
        half3 lamp = WorldLocalLight(positionWS, positionCS, normalWS, .25h);
        result = lerp(albedo * saturate(lamp), lit, WorldSkyAttenuation());
    }
    return result;
}

// Native artwork is shaded in sRGB. Compress the peak near a mushroom cap
// without bleaching the hue, and retain a little blue detail between pools.
half3 CaveTint(float3 positionWS, float4 positionCS, half3 normalWS, half exposure)
{
    half3 incident;
    half3 light = WorldLocalLight(positionWS, positionCS, normalWS, .4h, incident);
    // At high exposure, normalizing by the shaded value would brighten a
    // penumbra almost as much as the floor in full light.
    half3 reference = _FFWorldDarkness.x > 1 ? incident : light;
    half peak = max(reference.r, max(reference.g, reference.b));
    return half3(.29h, .32h, .4h) + sqrt(light / (1 + peak)) * (.92h * exposure);
}

#endif
