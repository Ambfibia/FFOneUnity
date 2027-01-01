using UnityEngine;

namespace FFOne.World
{
    // One instance per streamed world. Consumers without a camera (such as
    // animated ponytails) only sample the velocity of the foreground world.
    internal sealed class WorldWind
    {
        static readonly float[] StreamChances = { 0, 0, .1f, .2f, .3f, .5f, .6f, .7f, .8f, .9f, 1 };
        static readonly int[] Thresholds = { 150, 404, 704, 934, 964, 984, 994, 999, 1000, 1000, 1000 };
        static WorldWind active;
        readonly System.Random random = new();
        Vector3 direction;
        float nextChange, nextBurst, nextRibbons, volume, silenceAt, nextSound;
        bool blowing;
        int? forced;
        int savedStrength;
        bool savedBlowing;
        float forcedAt;
        internal int Strength { get; private set; }
        internal Vector3 Flow { get; private set; }
        internal bool ShowRibbons { get; private set; }
        internal float Heading => Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
        internal float Phase { get; private set; }

        internal static bool Enabled => active != null;
        internal static Vector3 Velocity => active?.Flow ?? Vector3.zero;
        internal static float Speed => Velocity.magnitude;
        internal static int StrengthFor(int ticket)
        {
            for (int i = 0; i < Thresholds.Length; i++)
                if (ticket < Thresholds[i]) return i;
            return 0;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Reset() => active = null;

        internal void Stop()
        {
            if (active == this) active = null;
            forced = null;
            nextChange = silenceAt = nextSound = volume = 0;
            ShowRibbons = false;
            Strength = 0;
            Flow = Vector3.zero;
        }

        float Range(float min, float max) => Mathf.Lerp(min, max, (float)random.NextDouble());

        internal float Advance(float now, float delta, float clipLength, int? command = null)
        {
            active = this;
            if (forced != command)
            {
                if (!forced.HasValue)
                {
                    savedStrength = Strength;
                    savedBlowing = blowing;
                    forcedAt = now;
                    if (direction == Vector3.zero) direction = Vector3.forward;
                }
                if (!command.HasValue)
                {
                    nextChange += now - forcedAt;
                    nextBurst += now - forcedAt;
                }
                forced = command;
                Strength = command ?? savedStrength;
                blowing = command.HasValue ? Strength > 0 : savedBlowing;
                // Manual wind should last the full minute, including an immediate calm at zero.
                Flow = blowing ? direction * Strength : Vector3.zero;
                nextSound = silenceAt = nextRibbons = now;
            }
            if (!forced.HasValue && now >= nextChange)
            {
                nextChange = now + Range(240, 1800);
                direction = Quaternion.Euler(0, Range(0, 360), 0) * Vector3.forward;
                int previous = Strength;
                Strength = StrengthFor(random.Next(1000));
                blowing = Strength > 0;
                nextBurst = now + Range(4, 12);
                nextRibbons = now;
                if (Strength != previous || silenceAt == 0)
                {
                    bool fading = volume > 0;
                    silenceAt = now;
                    nextSound = fading ? now + Range(40, 600) : now;
                }
            }

            if (!forced.HasValue && Strength is > 0 and < 4 && now >= nextBurst)
            {
                blowing = !blowing;
                nextBurst = now + (blowing ? Range(4, 12) : Range(3, 60));
                nextRibbons = now;
            }
            if (now >= nextRibbons)
            {
                ShowRibbons = blowing && random.NextDouble() < StreamChances[Strength];
                nextRibbons = now + 5;
            }

            Flow = Vector3.MoveTowards(Flow, blowing ? direction * Strength : Vector3.zero, delta * 2);
            Phase += delta * Flow.magnitude;
            if (Strength > 4 && now >= nextSound && clipLength > 0)
            {
                silenceAt = now + Mathf.Min(clipLength, Range(7, 18));
                nextSound = silenceAt + Range(40, 600);
            }
            float target = now < silenceAt ? .1f + .15f * (Strength - 5) : 0;
            volume = Mathf.MoveTowards(volume, target, delta * .5f);
            return volume;
        }
    }
}
