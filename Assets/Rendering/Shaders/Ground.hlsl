#pragma multi_compile _ _TERRAIN_INSTANCED_PERPIXEL_NORMAL
#pragma multi_compile_fragment _ _ALPHATEST_ON
#pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
#pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
#pragma multi_compile_fragment _ _ADDITIONAL_LIGHTS
#pragma multi_compile_fragment _ _CLUSTER_LIGHT_LOOP
#pragma multi_compile _ _LIGHT_LAYERS
#pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
#pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
#pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
#include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
#include "Packages/com.unity.render-pipelines.universal/Shaders/Terrain/TerrainLitInput.hlsl"
#include "Packages/com.unity.render-pipelines.universal/Shaders/Terrain/TerrainLitPasses.hlsl"
#include "GroundControl.hlsl"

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

half4 GroundLayer(TEXTURE2D_PARAM(tex, samp), float2 uv, float2 origin, float2 scale,
    half variation, half weight, half3 tint, half smoothness, half source)
{
    float2 dx = ddx(uv), dy = ddy(uv);
    UNITY_BRANCH if (weight <= 0) return 0;
    half4 layer;
    UNITY_BRANCH if (variation > .5)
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
    else layer = SAMPLE_TEXTURE2D_GRAD(tex, samp, uv, dx, dy);
    layer.rgb *= tint;
    layer.a = source < .5 ? layer.a * smoothness : source < 1.5 ? layer.a : smoothness;
    return layer * weight;
}

// Unity assigns groups of four layers without a group index. For the world's
// maskless layers the unused height minimum opts individual layers into bombing.
#define GROUND_LAYER(i, uv, weight) GroundLayer(TEXTURE2D_ARGS(_Splat##i, sampler_Splat0), uv, origin, _Splat##i##_ST.xy, \
    _MaskMapRemapOffset##i.z * (1 - _LayerHasMask##i), weight, _DiffuseRemapScale##i.rgb, _Smoothness##i, _SmoothnessSource##i)

half4 GroundFragment(Varyings input) : SV_Target
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    #ifdef _ALPHATEST_ON
        ClipHoles(input.uvMainAndLM.xy);
    #endif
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

    InputData data;
    InitializeInputData(input, half3(0, 0, 1), data);
    InitializeBakedGIData(input, data);
    URP_LIGHT_ACCUM4 color = UniversalFragmentPBR(data, surface.rgb, metallic, half3(0,0,0), surface.a, 1, half3(0,0,0), coverage);
    SplatmapFinalColor(color, input.clipPos);
    return half4(ClampExposed(data.preExposureMultiplier * color.rgb), 1);
}
