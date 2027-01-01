using UnityEngine;

namespace FFOne.World
{
    internal sealed class WorldJumpPad
    {
        readonly WorldSceneJumpPad owner;
        readonly Transform[] models;
        internal readonly float Power;

        // Strong pads are still ascending when the automatic impulse period expires.
        internal static float Advance(float velocity, float age, bool held, float delta)
        {
            // Releasing can brake the remaining upward impulse of a strong pad.
            // Gravity and terminal speed are the same for every descent.
            if (velocity <= 0 || age < 2.5f || held) return NativePlayerMotor.AdvanceJump(velocity, delta);
            const float gravity = NativePlayerMotor.Gravity;
            velocity *= Mathf.Pow(.5f, 60 * delta);
            return Mathf.Max(0, velocity - 2 * gravity * delta);
        }

        internal WorldJumpPad(WorldSceneJumpPad trigger)
        {
            owner = trigger;
            models = trigger.Models;
            Power = trigger.Power;
        }

        internal bool Valid => models is { Length: > 0 } && float.IsFinite(Power) && Power > 0;

        internal bool Supports(Collider surface)
        {
            if (!surface || surface.isTrigger || !owner || !owner.Active || owner.Pad != this) return false;
            foreach (var model in models)
                if (model && surface.transform.IsChildOf(model)) return true;
            return false;
        }
    }

    // Entering the trigger only arms the pad. The motor must also touch that pad's own surface.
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
