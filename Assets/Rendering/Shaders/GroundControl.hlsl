#ifndef FFONE_GROUND_CONTROL
#define FFONE_GROUND_CONTROL

TEXTURE2D(_RoadEdges);

half4 SampleControl(float2 uv)
{
    float2 size = _Control_TexelSize.zw;
    float2 paintUV = (uv * (size - 1.0) + 0.5) * _Control_TexelSize.xy;
    float2 dx = ddx(paintUV), dy = ddy(paintUV);
    half4 cell = SAMPLE_TEXTURE2D_LOD(_RoadEdges, sampler_PointClamp, uv, 0);
    half4 offset = half4(_MaskMapRemapOffset0.z, _MaskMapRemapOffset1.z,
                         _MaskMapRemapOffset2.z, _MaskMapRemapOffset3.z);
    half4 masked = half4(_LayerHasMask0, _LayerHasMask1, _LayerHasMask2, _LayerHasMask3);
    half4 paving = masked * step(.5h, offset);
    // Flat hardscape uses .25 in the otherwise unused height offset.
    half4 hard = max(masked, step(.125h, offset) * (1 - step(.375h, offset)));
    // B encodes open ground (0), its border (64), hard ground (128 or
    // 192 at a kerb) and paving (255). Use the same filter across the
    // entire carriageway, including the centre and the last row of asphalt.
    half4 control = 0;
    UNITY_BRANCH if (cell.b > .375h)
    {
        bool paved = cell.b > .875h;
        half4 paint = SAMPLE_TEXTURE2D_LOD(_Control, sampler_PointClamp, uv, 0);
        half4 natural = (1 - masked) * step(.5h, offset);
        half4 keep = 1 - natural - (paved ? 0 : paving);
        half weight = (paved ? 1 : cell.g) - cell.a;
        control = paint * keep / max(weight, HALF_MIN);
    }
    else UNITY_BRANCH if (cell.b > 0)
    {
        // Keep the soil blend continuous up to the exact road boundary.
        // The divisor includes the unmasked layers from every terrain pass.
        half ground = SAMPLE_TEXTURE2D_LOD(_RoadEdges, sampler_LinearClamp, paintUV, 0).r;
        half4 paint = SAMPLE_TEXTURE2D_LOD(_Control, sampler_LinearClamp, paintUV, 0);
        // Near a tile corner the entire filter can fall under the kerb.
        if (ground < .0625h)
        {
            paint = SAMPLE_TEXTURE2D_LOD(_Control, sampler_PointClamp, uv, 0);
            ground = cell.r;
        }
        control = paint * (1 - hard) / max(ground, HALF_MIN);
    }
    else
        control = SAMPLE_TEXTURE2D_GRAD(_Control, sampler_Control, paintUV, dx, dy);
    return control;
}
#endif
