#ifndef FFONE_STATION_MOTION
#define FFONE_STATION_MOTION

float2 AnimatedOffset()
{
    float2 offset = frac(_Time.y * _MainTexMotion.xy);
    if (_MainTexMotion.w > 0)
    {
        // Retrobution Effects #2018 and #2040, Board_10. Each transition
        // lasts one frame. The neighbouring hold keys have zero tangent,
        // the step keys half a row/frame and the final key a full row/frame.
        float frame = fmod(_Time.y * _MainTexMotion.z, _MainTexMotion.w);
        float4 delta = frame - _MainTexRowKeys;
        float4 t = saturate(delta + 1);
        float4 before = saturate(delta + 2);
        float4 after = saturate(delta);
        float4 rows = t*t*(3 - 2*t) + .5*(t*(1-t)*(1-t) - before*before*(1-before));
        rows -= float4(.5,.5,.5,1) * t*t*(1-t);
        rows.xyz += .5 * after.xyz*(1-after.xyz)*(1-after.xyz);
        offset.y -= dot(rows, float4(.25,.25,.25,.25));
    }
    return offset;
}

#endif
