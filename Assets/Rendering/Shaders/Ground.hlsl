#pragma multi_compile _ _TERRAIN_INSTANCED_PERPIXEL_NORMAL
#pragma multi_compile_fragment _ _ALPHATEST_ON
#pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
#pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
#pragma multi_compile_fragment _ _ADDITIONAL_LIGHTS
#pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
#pragma multi_compile_fragment _ _CLUSTER_LIGHT_LOOP
#pragma multi_compile _ _LIGHT_LAYERS
#pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
#pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
#pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
#include "Packages/com.unity.render-pipelines.universal/Shaders/Terrain/TerrainLitInput.hlsl"
#include "Packages/com.unity.render-pipelines.universal/Shaders/Terrain/TerrainLitPasses.hlsl"
#include "GroundControl.hlsl"
#include "WorldToon.hlsl"
#include "WorldLighting.hlsl"
#include "WorldParallax.hlsl"

float4 _FFWorldFog;
float _FFOneToonGround;

// Each lattice point owns one translated, mirrored and quarter-turned copy.
// Rotate the gradients with the UV so mip selection stays continuous at a seam.
half4 GroundStamp(TEXTURE2D_PARAM(tex, samp), float2 cell, float2 uv, float2 dx, float2 dy)
{
    float3 hash = frac(cell.xyx * float3(.1031, .1030, .0973));
    hash += dot(hash, hash.yzx + 33.33);
    float4 random = frac((hash.xxyy + hash.yzzx) * hash.zyxz);
    float2 mirror = step(.5, random.zw) * 2 - 1;
    float swapAxes = step(.5, frac(random.w * 2));
    float2 stamp = lerp(uv, uv.yx, swapAxes) * mirror + random.xy;
    dx = lerp(dx, dx.yx, swapAxes) * mirror;
    dy = lerp(dy, dy.yx, swapAxes) * mirror;
    return SAMPLE_TEXTURE2D_GRAD(tex, samp, stamp, dx, dy);
}

half4 GroundLayer(TEXTURE2D_PARAM(tex, samp), TEXTURE2D_PARAM(mask, maskSampler),
    float2 uv, float3 positionWS, half depth, float2 origin, float2 scale,
    half variation, half weight, half3 tint, half smoothness, half source)
{
    float2 dx = ddx(uv), dy = ddy(uv);
    // The mask's blue remap range is the physical depth in metres. Only
    // deterministic layers have relief, so their seams line up with the kerb.
    UNITY_BRANCH if (depth > 0)
        uv = ReliefUV(TEXTURE2D_ARGS(mask, maskSampler), uv, positionWS, depth * saturate(weight * 8));
    half4 layer = 0;
    UNITY_BRANCH if (weight > 0 && variation > .5)
    {
        // Work in world space so even layers with 20 m repeats meet across 512 m tiles.
        uv += origin * scale;
        float2 grid = float2(uv.x - uv.y * .57735027, uv.y * 1.15470054);
        float2 cell = floor(grid);
        float2 f = frac(grid);
        float upper = step(1, f.x + f.y);
        float3 blend = float3(abs(1 - f.x - f.y), lerp(f, 1 - f.yx, upper));
        blend = blend * blend * blend;
        blend /= dot(blend, 1.0);
        layer = GroundStamp(TEXTURE2D_ARGS(tex, samp), cell + upper, uv, dx, dy) * blend.x
              + GroundStamp(TEXTURE2D_ARGS(tex, samp), cell + float2(1,0), uv, dx, dy) * blend.y
              + GroundStamp(TEXTURE2D_ARGS(tex, samp), cell + float2(0,1), uv, dx, dy) * blend.z;
    }
    else if (weight > 0) layer = SAMPLE_TEXTURE2D_GRAD(tex, samp, uv, dx, dy);
    layer.rgb *= tint;
    layer.a = source < .5 ? layer.a * smoothness : source < 1.5 ? layer.a : smoothness;
    return layer * weight;
}

// Unity assigns groups of four layers without a group index. For the world's
// maskless layers the unused height minimum opts individual layers into bombing.
#define GROUND_LAYER(i, uv, weight) GroundLayer(TEXTURE2D_ARGS(_Splat##i, sampler_Splat0), TEXTURE2D_ARGS(_Mask##i, sampler_Splat0), \
    uv, input.positionWS, _MaskMapRemapScale##i.z * _LayerHasMask##i, origin, _Splat##i##_ST.xy, \
    _MaskMapRemapOffset##i.z * (1 - _LayerHasMask##i), weight, _DiffuseRemapScale##i.rgb, _Smoothness##i, _SmoothnessSource##i)

half4 GroundFragment(Varyings input) : SV_Target
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    #ifdef _ALPHATEST_ON
        ClipHoles(input.uvMainAndLM.xy);
    #endif
#ifdef TERRAIN_SPLAT_BASEPASS
    half coverage = 1;
    half4 surface = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uvMainAndLM.xy);
    half metallic = SAMPLE_TEXTURE2D(_MetallicTex, sampler_MetallicTex, input.uvMainAndLM.xy).r;
#else
    half4 weights = SampleControl(input.uvMainAndLM.xy);
    half coverage = dot(weights, 1.0h);
    #ifdef TERRAIN_SPLAT_ADDPASS
        clip(coverage - .005h);
    #endif
    weights /= max(coverage, HALF_MIN);
    float2 origin = input.positionWS.xz / 512.0 - input.uvMainAndLM.xy;
    half4 surface = GROUND_LAYER(0, input.uvSplat01.xy, weights.x)
                  + GROUND_LAYER(1, input.uvSplat01.zw, weights.y)
                  + GROUND_LAYER(2, input.uvSplat23.xy, weights.z)
                  + GROUND_LAYER(3, input.uvSplat23.zw, weights.w);
    half metallic = dot(weights, half4(_Metallic0, _Metallic1, _Metallic2, _Metallic3));
#endif

    InputData data;
    InitializeInputData(input, half3(0, 0, 1), data);
    if (_FFOneToonGround > .5 || _FFOneCelShading > .5)
    {
        // Use the slope only for the bands. Evaluate the same underlying light
        // as flat ground so a second smooth hillside gradient cannot bleed in.
        if (_FFOneCelShading > .5)
            surface.rgb = SRGBToLinear(WorldCelPaint(LinearToSRGB(surface.rgb)));
        surface.rgb *= SRGBToLinear(WorldToonTint(data.normalWS, input.positionWS, true, _FFOneToonGround > .5));
        data.normalWS = half3(0, 1, 0);
    }
    URP_LIGHT_ACCUM4 color;
    if (_FFWorldDarkness.x > .5)
    {
        half3 tint = CaveTint(input.positionWS, input.clipPos, data.normalWS, _FFWorldDarkness.x);
        color = half4(SRGBToLinear(LinearToSRGB(surface.rgb) * tint), 1);
    }
    else
    {
        InitializeBakedGIData(input, data);
        color = UniversalFragmentPBR(data, surface.rgb, metallic, half3(0,0,0), surface.a, 1, half3(0,0,0), coverage);
        color.rgb = WorldNightLight(color.rgb, surface.rgb, input.positionWS, input.clipPos, data.normalWS);
    }
    // Sample the camera's district and immersion fog just like NativeWorld.
    // Each additive pass contributes only its share of the fog colour.
    if (_FFWorldFog.a > 0)
    {
        float depth = _FFWorldFog.a * max(0, -TransformWorldToView(input.positionWS).z);
        color.rgb = SRGBToLinear(lerp(_FFWorldFog.rgb, LinearToSRGB(color.rgb), exp(-depth * depth)));
    }
    color.rgb *= coverage;
    return half4(ClampExposed(data.preExposureMultiplier * color.rgb), 1);
}
