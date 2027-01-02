using UnityEngine;

namespace FFOne.World
{
    internal readonly struct WorldDaylight
    {
        internal const float Sunrise = 6.5f, Sunset = 19.5f;
        internal const float OverheadDimming = .3f;
        internal static bool LampsOn(float hour) => hour < 9.5f || hour >= 21;
        static readonly float[] Hours = { 0, 12, 6, 3, 1, .5f, 1f / 6, 0 };
        internal readonly Vector3 Sun, Shadow;
        internal readonly float Night, Dimming;
        internal bool Day => Sun.y > 0;
        internal bool Active => Sun != Vector3.zero;

        internal WorldDaylight(float hour, int refresh)
        {
            Night = Mathf.SmoothStep(1, 0, Mathf.InverseLerp(6, 12, hour)) +
                Mathf.SmoothStep(0, 1, Mathf.InverseLerp(18, 24, hour));
            Dimming = Night * .9f;
            Sun = Direction(hour);
            Shadow = refresh switch
            {
                0 => Vector3.zero, // Preserve the artist's directional light.
                7 => Sun,
                _ => Direction(ShadowHour(hour, Hours[refresh]))
            };
        }

        // X points east. Keep Planet Fusion on the opposite (north) side of the sky.
        static Vector3 Direction(float hour)
        {
            if (hour < Sunrise || hour >= Sunset) return Vector3.down;
            float angle = Mathf.PI * ((hour - Sunrise) / (Sunset - Sunrise));
            float elevation = Mathf.Sin(angle);
            return new Vector3(Mathf.Cos(angle), .8660254f * elevation, -.5f * elevation);
        }

        static float ShadowHour(float hour, float interval)
        {
            // Centre each hold on its sample. Blend for the first minute at the
            // boundary so a large interval never causes a one-frame jump.
            const float noon = (Sunrise + Sunset) * .5f;
            float sample = noon + Mathf.Floor((hour - noon) / interval + .5f) * interval;
            float transition = Mathf.Clamp01((hour - sample + .5f * interval) * 60);
            float Clamp(float h) => Mathf.Clamp(h, Sunrise + .25f, Sunset - .25f);
            return Mathf.SmoothStep(Clamp(sample - interval), Clamp(sample), transition);
        }
    }
}
