using UnityEngine;

namespace FFOne.World
{
    public sealed partial class NetworkWorldController
    {
        WorldSlope slopeSupport;
        float slopeNormalY;
        SlopeMotion slopeMotion;
        internal bool Sliding => slopeMotion.Route != null;
        internal SlopeMotion CurrentSlope => slopeMotion;

        void StopSlope()
        {
            slopeSupport = null;
            slopeMotion = default;
        }

        bool TickSlope(float side, float forward, float delta, bool jumpPressed, out bool jumpOff)
        {
            jumpOff = false;
            var route = slopeSupport;
            if (route == null || !route.Owner || !route.Owner.isActiveAndEnabled || !route.Owner.Ready ||
                playerDead || PersonalVehicleMounted || BuffMovementBlocked || vertical > 0 || jumpPadPower > 0)
            {
                StopSlope();
                return false;
            }

            if (jumpPressed)
            {
                jumpOff = true;
                StopSlope();
                return false;
            }
            if (slopeMotion.Route != route)
            {
                LeaveSlider();
                ResetJumpPad();
                nanoJump = nanoJumpFresh = false;
                nanoDashTime = vertical = 0;
                Jumping = autoRun = freeCamera = false;
                slopeMotion.Begin(route, Player.position, Player.eulerAngles.y);
                avatar.PlayerAnimation?.ResetLocomotion();
                avatar.PlayLocomotion("slide", true);
            }

            if (delta <= 0) return true;
            var before = Player.position;
            int steps = Mathf.CeilToInt(delta * 60);
            float dt = delta / steps;
            for (int i = 0; i < steps && slopeSupport == route; i++)
            {
                slopeSupport = null;
                var velocity = slopeMotion.Step(Player.position, slopeNormalY, side, forward, dt);
                motor.Move(velocity * dt);
                // Move can miss a contact at a downhill seam. Keep the drift only if the same
                // slide still supports the capsule.
                if (slopeSupport == null && route.Supports(motor, out slopeNormalY))
                    slopeSupport = route;
            }
            yaw = slopeMotion.Heading;
            Player.rotation = Quaternion.Euler(0, yaw, 0);
            MoveDirection = WorldCoordinates.Direction(side, forward);
            Velocity = (Player.position - before) / delta;
            if (slopeSupport == null) StopSlope();
            Moved?.Invoke(Player.position, yaw);
            Stream.Anchor = Player.position;
            cameraPending = true;
            return true;
        }
    }
}
