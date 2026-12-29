using UnityEngine;

namespace FFOne.World
{
    /// <summary>Primary cnAvatarThirdPersonMove.UpdateVehicleAcceleration/Coasting horizontal state.</summary>
    public sealed class PersonalVehicleMotion
    {
        public Vector3 Momentum { get; private set; }
        float directionalSpeedCap;
        float lastMultiplier = 1;

        internal static float SpeedMultiplier(Vector3 normal, Vector3 heading, bool jumping, bool egg)
        {
            // The component of the surface normal along travel points downhill.
            // A cross-slope has no effect; the cap is reached at 45 degrees.
            float grade = normal.y > .001f
                ? Mathf.Atan2(Vector3.Dot(normal, heading), normal.y) * Mathf.Rad2Deg : 0;
            float slope = 1 + .2f * Mathf.Clamp(grade / 45, -1, 1);
            return slope * (jumping ? .9f : 1) * (egg ? 1.1f : 1);
        }
        public void Reset(Vector3 velocity = default)
        {
            // VehicleToggle carries the rider's movement into vehicleMomentum.
            Momentum = new Vector3(velocity.x, 0, velocity.z);
            directionalSpeedCap = 0;
            lastMultiplier = 1;
        }
        public Vector3 Step(float side, float forward, float yaw, float speed, bool grounded, float delta,
            Vector3 normal = default, bool jumping = false, bool egg = false)
        {
            if (speed <= 0) { Reset(); return Momentum; }
            Vector3 direction = Quaternion.Euler(0, yaw, 0) * new Vector3(side, 0, forward).normalized;
            var heading = direction == Vector3.zero ? Momentum.normalized : direction;
            float scale = SpeedMultiplier(normal, heading, jumping, egg);
            // Change the current momentum once when the modifier changes, including
            // while coasting. Multiplying it every frame would stack the jump penalty.
            Momentum *= scale / lastMultiplier;
            lastMultiplier = scale;
            speed *= scale;
            if (Mathf.Abs(side) < .0001f && Mathf.Abs(forward) < .0001f)
            {
                // Preserve the original 60 Hz coast even on high-refresh displays.
                Momentum = Momentum.magnitude > .1f ? Momentum * Mathf.Pow(grounded ? .98f : .997f, 60 * delta) : Vector3.zero;
                return Momentum;
            }
            float acceleration, multiplier;
            if (forward < 0) { acceleration = grounded ? .75f : .375f; multiplier = .54f; }
            else if (Mathf.Abs(side) > .9f && forward > .9f) { acceleration = grounded ? .8f : .45f; multiplier = 1.215f; }
            else if (Mathf.Abs(side) > .9f && forward < .1f)
            {
                acceleration = Momentum.magnitude > 10 ? grounded ? 2.5f : 1.25f : grounded ? .9f : .45f;
                multiplier = .9f;
            }
            else { acceleration = grounded ? .85f : .5f; multiplier = 1.35f; }
            directionalSpeedCap = speed * multiplier;
            var target = direction * directionalSpeedCap;
            Momentum = Vector3.Lerp(Momentum, target, acceleration * delta);
            Momentum = Vector3.Lerp(Momentum, target, Vector3.Dot(direction, Momentum.normalized) >= .8f ? 3 * delta : .0001f);
            Momentum = Vector3.ClampMagnitude(Momentum, directionalSpeedCap);
            return Momentum;
        }
        public Vector3 Bounce()
        {
            // UpdateVehicleAcceleration applies its directional cap after the obstacle
            // response too (IL_02ed–0384), so reversing or strafing cannot bounce at 7.5.
            Momentum = -Momentum.normalized * Mathf.Min(7.5f, directionalSpeedCap);
            return Momentum;
        }
    }
}
