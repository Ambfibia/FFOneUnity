#ifndef FFONE_WORLD_TOON
#define FFONE_WORLD_TOON

float _FFOneCelShading;

// Band the value of the paint before lighting. Quantizing the channels
// separately would change the hue, especially in the green terrain layers.
half3 WorldCelPaint(half3 paint)
{
    float value = dot(paint, float3(.2126, .7152, .0722));
    float tone = value * 7;
    float width = clamp(fwidth(tone) * .5, .12, .5);
    float level = (floor(tone) + smoothstep(.5 - width, .5 + width, frac(tone))) / 7;
    return saturate(lerp(value, level, .72) + (paint - value) * 1.18);
}

// Cel alone uses two light levels. The optional toon ramp gives that surface
// a midtone as well, without lighting the same albedo twice.
half3 WorldToonTint(float3 normalWS, float3 positionWS, bool terrain, bool toon)
{
    float3 sun = GetMainLight().direction;
    float facing = dot(normalWS, sun);
    half3 tint = 1;
    if (_FFOneCelShading > .5)
    {
        float key = terrain ? facing - sun.y : facing;
        float aa = max(fwidth(key) * .65, .008);
        float edge = terrain ? -.125 : .22;
        float lit = smoothstep(edge - aa, edge + aa, key);
        half3 shade = terrain ? half3(.68h, .64h, .86h) : half3(.65h, .59h, .79h);
        half3 light = half3(1.09h, 1.06h, 1);
        if (toon)
        {
            float highlight = terrain ? .22 : .64;
            light = lerp(half3(.98h, .95h, 1), half3(1.21h, 1.16h, 1.06h),
                smoothstep(highlight - aa, highlight + aa, key));
        }

        // Keep the grazing edge narrow even on long walls and shallow hills.
        float view = abs(dot(normalWS, GetWorldSpaceNormalizeViewDir(positionWS)));
        float inkWidth = min(fwidth(view) * 1.6, .2);
        float ink = smoothstep(0, max(inkWidth, .0001), view);
        tint = lerp(shade, light, lit) * lerp(.38, 1, ink);
    }
    else
    {
        // Keep level roads neutral and allow for small bumps in the height field.
        float width = max(fwidth(facing), terrain ? .045 : .015);
        float2 edges = terrain ? sun.y + float2(-.30, .24) : float2(.08, .54);
        float2 bands = smoothstep(edges - width, edges + width, facing);
        half3 shadow = terrain ? half3(.80h, .77h, .90h) : half3(.75h, .65h, .87h);
        half3 mid = terrain ? 1 : half3(.94h, .89h, 1);
        half3 lit = terrain ? half3(1.12h, 1.10h, 1.04h) : 1;
        tint = lerp(lerp(shadow, mid, bands.x), lit, bands.y);
    }
    return tint;
}

#endif
