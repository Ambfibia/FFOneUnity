#ifndef FFONE_GROUND_CONTROL
#define FFONE_GROUND_CONTROL

TEXTURE2D(_RoadEdges);

half4 SampleControl(float2 uv)
{
    float2 size = _Control_TexelSize.zw;
    float2 paintUV = (uv * (size - 1.0) + 0.5) * _Control_TexelSize.xy;
    float2 dx = ddx(paintUV), dy = ddy(paintUV);
    // The kerb is at an exact cell boundary, not half way through a bilinear blend.
    // Sample the road cell on the exposed side. Keep continuous gradients for mips.
    half edge = SAMPLE_TEXTURE2D_LOD(_RoadEdges, sampler_PointClamp, uv, 0).r;
    float2 center = (floor(uv * size) + 0.5) * _Control_TexelSize.xy;
    return SAMPLE_TEXTURE2D_GRAD(_Control, sampler_Control, lerp(paintUV, center, edge), dx, dy);
}
#endif
