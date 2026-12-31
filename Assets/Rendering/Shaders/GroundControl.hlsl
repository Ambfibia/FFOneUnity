#ifndef FFONE_GROUND_CONTROL
#define FFONE_GROUND_CONTROL

TEXTURE2D(_RoadEdges);

half4 SampleControl(float2 uv)
{
    float2 size = _Control_TexelSize.zw;
    float2 paintUV = (uv * (size - 1.0) + 0.5) * _Control_TexelSize.xy;
    float2 dx = ddx(paintUV), dy = ddy(paintUV);
    half2 cell = SAMPLE_TEXTURE2D_LOD(_RoadEdges, sampler_PointClamp, uv, 0).rg;
    UNITY_BRANCH if (cell.r > .5h)
    {
        // Keep grass, soil and road blends continuous. Filter their combined
        // weight exactly like the paint, then remove paving in every pass.
        half ground = SAMPLE_TEXTURE2D_LOD(_RoadEdges, sampler_LinearClamp, paintUV, 0).g;
        half4 paint = SAMPLE_TEXTURE2D_LOD(_Control, sampler_LinearClamp, paintUV, 0);
        // Near a tile corner the entire filter can fall under the kerb.
        if (ground < .0625h)
        {
            paint = SAMPLE_TEXTURE2D_LOD(_Control, sampler_PointClamp, uv, 0);
            ground = cell.g;
        }
        half4 offset = half4(_MaskMapRemapOffset0.z, _MaskMapRemapOffset1.z,
                             _MaskMapRemapOffset2.z, _MaskMapRemapOffset3.z);
        half4 masked = half4(_LayerHasMask0, _LayerHasMask1, _LayerHasMask2, _LayerHasMask3);
        return paint * (1 - masked * step(.5h, offset)) / max(ground, HALF_MIN);
    }
    return SAMPLE_TEXTURE2D_GRAD(_Control, sampler_Control, paintUV, dx, dy);
}
#endif
