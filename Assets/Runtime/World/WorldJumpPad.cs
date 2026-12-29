using System.Collections.Generic;
using UnityEngine;

namespace FFOne.World
{
    internal sealed class WorldJumpPad
    {
        internal static readonly List<WorldJumpPad> Loaded = new();
        readonly WorldSceneJumpPad owner;
        readonly Transform[] models;
        readonly Vector3 center;
        readonly float radius;
        internal readonly float Power;

        // Strong pads are still ascending when the automatic impulse period expires.
        internal static float Advance(float velocity, float age, bool held, float delta)
        {
            if (age < 2.5f || held) return NativePlayerMotor.AdvanceJump(velocity, delta);
            const float gravity = NativePlayerMotor.Gravity;
            if (velocity > 0) velocity *= Mathf.Pow(.5f, 60 * delta);
            float extra = velocity > 0 ? 1 : Mathf.InverseLerp(-gravity * .5f, -gravity, velocity);
            float change = gravity * delta * (1 + extra);
            if (Mathf.Abs(velocity) < .75f) change *= .3f;
            return Mathf.Max(-2 * gravity, velocity - change);
        }

        internal WorldJumpPad(WorldSceneJumpPad trigger)
        {
            owner = trigger;
            models = trigger.Models;
            center = trigger.transform.TransformPoint(trigger.Center);
            // A sphere collider uses the largest absolute scale, even on a stretched pad.
            var scale = trigger.transform.lossyScale;
            radius = trigger.Radius *
                Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            Power = trigger.Power;
        }

        internal bool Valid => models is { Length: > 0 } && float.IsFinite(Power) && Power > 0 &&
            float.IsFinite(radius) && radius > 0;

        internal bool Supports(Collider surface)
        {
            if (!surface || !owner || !owner.isActiveAndEnabled || owner.Pad != this) return false;
            foreach (var model in models)
                if (model && surface.transform.IsChildOf(model)) return true;
            return false;
        }

        internal float DistanceSquared(Vector3 midpoint, float halfSegment, float motorRadius)
        {
            var offset = center - midpoint;
            offset.y -= Mathf.Clamp(offset.y, -halfSegment, halfSegment);
            float reach = radius + motorRadius;
            return offset.sqrMagnitude <= reach * reach ? offset.sqrMagnitude : float.PositiveInfinity;
        }

        internal static WorldJumpPad Find(WorldStreamer stream, CharacterController motor)
        {
            var midpoint = motor.transform.TransformPoint(motor.center);
            float radius = motor.radius;
            float half = Mathf.Max(0, motor.height * .5f - radius);
            float best = float.PositiveInfinity;
            WorldJumpPad nearest = null;
            foreach (var pad in Loaded)
            {
                float distance = pad.DistanceSquared(midpoint, half, radius);
                if (distance >= best || !pad.owner || !pad.owner.isActiveAndEnabled ||
                    !stream.Owns(pad.owner.transform)) continue;
                nearest = pad;
                best = distance;
            }
            return nearest;
        }
    }

    // Entering the sphere only arms the pad. The motor must also touch that pad's own surface.
    internal struct JumpPadContact
    {
        WorldJumpPad inside, armed;
        float expires;

        internal void Update(WorldJumpPad current, float now)
        {
            if (current != inside && current != null)
            {
                armed = current;
                expires = now + 3;
            }
            inside = current;
            if (now > expires) armed = null;
        }

        internal float Consume(Collider surface)
        {
            if (armed == null || !armed.Supports(surface)) return 0;
            float power = armed.Power;
            armed = null;
            return power;
        }
    }
}
