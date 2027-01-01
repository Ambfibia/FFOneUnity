#ifndef FFONE_WORLD_PARALLAX
#define FFONE_WORLD_PARALLAX

// Project a metre of travel into this triangle's UVs. Imported meshes do
// not always have tangents, and mirrored or rotated UVs are common.
float2 ReliefRay(float3 positionWS, float2 uvDx, float2 uvDy, float depth, out int steps)
{
    float3 dx = ddx(positionWS), dy = ddy(positionWS);
    float3 plane = cross(dx, dy);
    float area2 = max(dot(plane, plane), 1e-20);
    float3 view = GetWorldSpaceNormalizeViewDir(positionWS);
    float facing = saturate(abs(dot(plane, view)) * rsqrt(area2));
    steps = (int)lerp(18, 6, facing);
    float2 weights = float2(dot(cross(view, dy), plane), dot(cross(dx, view), plane)) / area2;
    float2 ray = (uvDx * weights.x + uvDy * weights.y) * depth / max(facing, .22);
    float fade = 1 - smoothstep(9, 24, distance(GetCameraPositionWS(), positionWS));
    // At a grazing angle cap travel rather than pull in unrelated atlas regions.
    return ray * (fade * min(1, .055 / max(length(ray), 1e-6)));
}

float2 ReliefUV(TEXTURE2D_PARAM(heights, heightSampler), float2 uv, float3 positionWS, float depth)
{
    float2 dx = ddx(uv), dy = ddy(uv);
    int steps;
    float2 ray = ReliefRay(positionWS, dx, dy, depth, steps);
    float2 result = uv;
    UNITY_BRANCH if (dot(ray, ray) >= 1e-9)
    {
        // White is the top of the surface. Search for the first intersection
        // then interpolate between the samples on either side of it.
        float stride = rcp((float)steps);
        float gap = 1 - SAMPLE_TEXTURE2D_GRAD(heights, heightSampler, uv, dx, dy).b;
        float hit = 1;
        [loop] for (int i = 1; i <= steps; i++)
        {
            float t = i * stride;
            float next = 1 - SAMPLE_TEXTURE2D_GRAD(heights, heightSampler, uv - ray * t, dx, dy).b - t;
            if (next <= 0)
            {
                hit = t - stride * saturate(-next / max(gap - next, 1e-6));
                break;
            }
            gap = next;
        }
        result = uv - ray * hit;
    }
    return result;
}

#endif
