using UnityEngine;

namespace FFOne.World
{
    public sealed partial class NetworkWorldController
    {
        // The streamer guarantees a 16 m collision margin at the start of a
        // movement frame. Update caps that frame at 0.1 s. GM values use cm/s.
        internal const int MaxChatMovementValue = 16000;

        float runSpeed = NativePlayerMotor.RunSpeed;
        float jumpSpeed = NativePlayerMotor.JumpSpeed;
        bool chatFlight;
        internal int ChatRunSpeed => Mathf.RoundToInt(runSpeed * 100);
        internal int ChatJumpSpeed => Mathf.RoundToInt(jumpSpeed * 100);
        internal bool ChatFlight => chatFlight;
        internal bool CanFly => !playerDead && !Riding && !PersonalVehicleMounted && !Ziplining && !UsingLauncher;

        internal void ApplyChatMovementValue(int kind, int value)
        {
            if (value < 0 || value > MaxChatMovementValue) return;
            // Only confirmed local GM_SET_VALUE replies change the base stats.
            // Keep the active jump, transport and temporary buff values intact.
            if (kind == 6) runSpeed = value / 100f;
            if (kind == 7) jumpSpeed = value / 100f;
        }

        internal bool SetChatFlight(bool? enabled)
        {
            bool requested = enabled ?? !chatFlight;
            if (requested == chatFlight || requested && !CanFly) return chatFlight;

            chatFlight = requested;
            StopSlope();
            LeaveSlider();
            ResetJumpPad();
            autoRun = Jumping = nanoJumpFresh = false;
            nanoDashTime = vertical = jumpAge = JumpLaunchVelocity = 0;
            MoveDirection = 0;
            Velocity = Vector3.zero;
            return chatFlight;
        }

        internal CollisionFlags StepChatFlight(Vector3 horizontal, bool canInput, bool ascend, bool descend, float delta)
        {
            vertical = canInput && ascend != descend ? GroundSpeed(1) * (ascend ? 1 : -1) : 0;
            if (!canInput || delta <= 0 || horizontal == Vector3.zero && vertical == 0)
                return CollisionFlags.None;

            // Keep the authored capsule and collision sweeps. A stationary hover
            // needs neither the walking motor's gravity nor its ground contact bias.
            var before = motor.transform.position;
            int steps = Mathf.CeilToInt(delta * 60);
            var step = (horizontal + Vector3.up * vertical) * (delta / steps);
            var flags = CollisionFlags.None;
            for (int i = 0; i < steps; i++) flags |= motor.Move(step);
            if (RevertUncoveredStep(before))
            {
                autoRun = false;
                flags = CollisionFlags.Sides;
            }
            // Sweeping down onto a moving platform can register passenger contact.
            LeaveSlider();
            return flags;
        }
    }
}
