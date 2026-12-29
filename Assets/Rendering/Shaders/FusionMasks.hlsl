#ifndef FFONE_FUSION_MASKS
#define FFONE_FUSION_MASKS

// FusionMatterLightDir packs three masks in a single sRGB texture. The clock
// is in seconds. The first scroll also warps the path of the electrical arcs.
float3 SampleFusionMasks(TEXTURE2D_PARAM(masks, maskSampler), float2 uv, float clock)
{
    float3 fusion = LinearToSRGB(SAMPLE_TEXTURE2D(masks, maskSampler, uv + float2(0, clock * .25)).rgb);
    float3 bubbles = LinearToSRGB(SAMPLE_TEXTURE2D(masks, maskSampler, uv + float2(0, clock * -.15)).rgb);
    float3 electricity = LinearToSRGB(SAMPLE_TEXTURE2D(masks, maskSampler,
        uv + float2(0, clock * -.35) + fusion.xy * .65).rgb);
    return float3(fusion.r, bubbles.g, electricity.b);
}

#endif
