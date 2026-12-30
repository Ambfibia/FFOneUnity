using UnityEngine;

namespace FFOne.World
{
    /// <summary>Primary cnAvatarThirdPersonMove.UpdateVehicleAcceleration/Coasting horizontal state.</summary>
    public sealed class PersonalVehicleMotion
    {
        public Vector3 Momentum { get; private set; }
        float directionalSpeedCap;
        float lastMultiplier = 1;
        bool rollingBack;

        static float Grade(Vector3 normal, Vector3 heading)
        {
            // The component of the surface normal along travel points downhill.
            // A cross-slope has no effect; the cap is reached at 45 degrees.
            float grade = normal.y > .001f
                ? Mathf.Atan2(Vector3.Dot(normal, heading), normal.y) * Mathf.Rad2Deg : 0;
            return Mathf.Clamp(grade / 45, -1, 1);
        }
        public void Reset(Vector3 velocity = default)
        {
            // VehicleToggle carries the rider's movement into vehicleMomentum.
            Momentum = new Vector3(velocity.x, 0, velocity.z);
            directionalSpeedCap = 0;
            lastMultiplier = 1;
            rollingBack = false;
        }
        public Vector3 Step(float side, float forward, float yaw, float speed, bool grounded, float delta,
            Vector3 normal = default, bool jumping = false, bool egg = false,
            float uphillPenalty = NativePlayerMotor.DefaultUphillPenalty * .01f,
            float rollbackAcceleration = NativePlayerMotor.DefaultRollbackAcceleration * .01f)
        {
            if (speed <= 0) { Reset(); return Momentum; }
            Vector3 direction = Quaternion.Euler(0, yaw, 0) * new Vector3(side, 0, forward).normalized;
            var downhill = new Vector3(normal.x, 0, normal.z).normalized;
            // Releasing W during rollback must not turn gravity into ordinary coasting.
            var heading = direction != Vector3.zero ? direction : rollingBack ? -downhill : Momentum.normalized;
            float grade = grounded && !jumping ? Grade(normal, heading) : 0;
            float scale = (1 + .2f * Mathf.Max(grade, 0)) * (jumping ? .9f : 1) * (egg ? 1.1f : 1);
            // Change the current momentum once when the modifier changes, including
            // while coasting. Multiplying it every frame would stack the jump penalty.
            Momentum *= scale / lastMultiplier;
            lastMultiplier = scale;
            speed *= scale;
            // Subtract from the board's rated speed before the directional caps.
            // A steep grade must never make a negative cap or invert the jump multiplier.
            float penalty = Mathf.Max(0, -grade) * uphillPenalty;
            rollingBack = penalty > speed;
            if (rollingBack)
            {
                directionalSpeedCap = speed * 1.2f;
                float along = Vector3.Dot(Momentum, downhill);
                Momentum = along < 0 ? Vector3.zero :
                    downhill * Mathf.Min(directionalSpeedCap, along + rollbackAcceleration * delta);
                return Momentum;
            }
            speed -= penalty;
            if (Mathf.Abs(side) < .0001f && Mathf.Abs(forward) < .0001f)
            {
                // Preserve the original 60 Hz coast even on high-refresh displays.
                if (penalty > 0) Momentum = Vector3.ClampMagnitude(Momentum, speed * 1.35f);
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
