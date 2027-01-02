using UnityEngine;

namespace FFOne.World
{
    public sealed partial class NetworkWorldController
    {
        SlopeMotion slopeMotion;
        internal bool Sliding => slopeMotion.Route != null;
        internal SlopeMotion CurrentSlope => slopeMotion;

        void StopSlope() => slopeMotion = default;

        bool TickSlope(float side, float forward, float delta, bool grounded, bool jumpPressed)
        {
            // The capsule can already touch the upper lip while the ground
            // probe still sees the lower section. Floor verifies the grade.
            grounded |= motor.isGrounded;
            if (playerDead || PersonalVehicleMounted || BuffMovementBlocked || vertical > 0 || jumpPadPower > 0 ||
                !Sliding && !grounded)
            {
                StopSlope();
                return false;
            }

            // Resolve the floor after the whole sweep. The last callback may
            // belong to a seam or a wall instead of the surface under the feet.
            if (!WorldSlope.Floor(motor, Sliding, out var floor, slopeMotion.Drift) ||
                WorldSlope.Find(floor.collider) is not WorldSlope route || !Stream.Owns(floor.collider) ||
                (!grounded && slopeMotion.Route != route) || !route.OnTrack(floor, motor))
            {
                if (Sliding) LeaveSlope(side, forward, delta);
                return false;
            }
            if (slopeMotion.Route != route)
            {
                LeaveSlider();
                ResetJumpPad();
                nanoJumpFresh = false;
                nanoDashTime = vertical = 0;
                Jumping = autoRun = freeCamera = false;
                slopeMotion.Begin(route, Player.position, Player.eulerAngles.y);
                if (TryGetPlayerAnimation(out var animation)) animation.ResetLocomotion();
                avatar.PlayLocomotion("slide", true);
            }

            if (delta <= 0) return true;
            var before = Player.position;
            int steps = Mathf.CeilToInt(delta * 60);
            float dt = delta / steps;
            float normalY = floor.normal.y;
            bool supported = true;
            for (int i = 0; i < steps; i++)
            {
                var velocity = slopeMotion.Step(Player.position, normalY, side, forward, dt,
                    motor.collisionFlags != CollisionFlags.None);
                motor.Move(velocity * dt);
                if (RevertUncoveredStep(before))
                {
                    supported = false;
                    break;
                }
                supported = route.Supports(motor, out normalY, slopeMotion.Drift);
                if (!supported) break;
            }
            yaw = slopeMotion.Heading;
            Player.rotation = Quaternion.Euler(0, yaw, 0);
            MoveDirection = WorldCoordinates.Direction(side, forward);
            Velocity = (Player.position - before) / delta;
            // EpUpdate finishes the slide sweep before jumping. Air control
            // starts next frame and never inherits the accumulated slide drift.
            if (jumpPressed || !supported) LeaveSlope(side, forward, delta, jumpPressed);
            Moved?.Invoke(Player.position, yaw);
            Stream.Anchor = Player.position;
            cameraPending = true;
            return true;
        }

        void LaunchFromSlope(float speed)
        {
            jumpInput = default;
            LaunchJump();
            vertical = JumpLaunchVelocity = speed;
            Velocity = Vector3.up * speed;
        }

        void LeaveSlope(float side, float forward, float delta, bool jumpPressed = false)
        {
            StopSlope();
            bool grounded = !jumpPressed && NativePlayerMotor.IsGrounded(motor, vertical);
            if (!grounded) LaunchFromSlope(jumpPressed ? BuffJumpVelocity : 0);
            if (TryGetPlayerAnimation(out var animation))
                animation.UpdateLocomotion(side, forward, grounded, !grounded,
                    WorldWeaponCatalog.AnimationPrefix(weaponEquipType), false, delta, vertical);
        }
    }
}
