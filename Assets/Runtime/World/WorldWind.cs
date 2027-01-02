using UnityEngine;

namespace FFOne.World
{
    // One instance per streamed world. Consumers without a camera (such as
    // animated ponytails) only sample the velocity of the foreground world.
    internal sealed class WorldWind
    {
        const int MinimumGustStrength = 4;
        static readonly float[] StreamChances = { .3f, .5f, .6f, .7f, .8f, .9f, 1 };
        WindDistribution distribution = WindDistribution.Default;
        static WorldWind active;
        readonly System.Random random = new();
        Vector3 direction;
        float nextChange, nextRibbons, volume;
        bool sheltered;
        int? forced;
        int savedStrength;
        float forcedAt;
        internal int Strength { get; private set; }
        internal Vector3 Flow { get; private set; }
        internal bool CanGust => Strength >= MinimumGustStrength;
        internal bool ShowRibbons { get; private set; }
        internal float Heading => Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
        internal float Phase { get; private set; }

        // Speed classes are cm/s. A change of district can turn the flow gradually.
        internal Vector3 PlayerDrift
        {
            get
            {
                if (active != this) return Vector3.zero;
                int speed = Strength switch { 6 => 1, 7 => 5, 8 => 10, 9 => 50, 10 => 100, _ => 0 };
                return speed == 0 ? Vector3.zero : Flow.normalized * (speed * .01f);
            }
        }

        internal static bool Enabled => active != null;
        internal static Vector3 Velocity => active?.Flow ?? Vector3.zero;
        // The trees keep a light breeze even in a lull. Retain the last
        // weather direction without driving grass, hair, particles or audio.
        internal static Vector3 FoliageVelocity => active != null && active.sheltered ? Vector3.zero :
            Velocity.sqrMagnitude >= 1 ? Velocity :
            active != null && active.direction != Vector3.zero ? active.direction : Vector3.forward;
        internal static float Speed => Velocity.magnitude;
        internal static int StrengthFor(int ticket) => WindDistribution.Default.StrengthFor(ticket);

        internal void SetDistribution(WindDistribution value)
        {
            if (distribution == value) return;
            distribution = value;
            // A manual command still owns the full minute, even across a district boundary.
            nextChange = float.NegativeInfinity;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Reset() => active = null;

        internal void Suspend()
        {
            if (active == this) active = null;
            volume = 0;
        }

        internal void Stop()
        {
            Suspend();
            sheltered = false;
            forced = null;
            nextChange = nextRibbons = Phase = 0;
            ShowRibbons = false;
            Strength = 0;
            Flow = direction = Vector3.zero;
        }

        // An indoor calm must also suppress the ambient breeze used by trees and leaves.
        internal void Shelter()
        {
            Stop();
            sheltered = true;
            active = this;
        }

        float Range(float min, float max) => Mathf.Lerp(min, max, (float)random.NextDouble());

        internal float Advance(float now, float delta, float clipLength, int? command = null)
        {
            active = this;
            sheltered = false;
            if (forced != command)
            {
                if (!forced.HasValue)
                {
                    savedStrength = Strength;
                    forcedAt = now;
                    if (direction == Vector3.zero) direction = Vector3.forward;
                }
                if (!command.HasValue) nextChange += now - forcedAt;
                forced = command;
                Strength = command ?? savedStrength;
                // Restore a paused forecast only while it still applies. After crossing
                // into a new district, ease out of the command from its actual velocity.
                if (command.HasValue || now < nextChange)
                    Flow = direction * Strength;
                nextRibbons = now;
            }
            if (!forced.HasValue && now >= nextChange)
            {
                nextChange = now + Range(240, 1800);
                direction = Quaternion.Euler(0, Range(0, 360), 0) * Vector3.forward;
                Strength = distribution.StrengthFor(random.Next(1000));
                nextRibbons = now;
            }

            if (now >= nextRibbons)
            {
                ShowRibbons = CanGust && random.NextDouble() < StreamChances[Strength - MinimumGustStrength];
                nextRibbons = now + 5;
            }

            Flow = Vector3.MoveTowards(Flow, direction * Strength, delta * 2);
            Phase += delta * Flow.magnitude;
            // The ambience source loops independently of individual visible gusts.
            float target = Strength >= 5 && clipLength > 0 ? .1f + .15f * (Strength - 5) : 0;
            volume = Mathf.MoveTowards(volume, target, delta * .5f);
            return volume;
        }
    }
}
