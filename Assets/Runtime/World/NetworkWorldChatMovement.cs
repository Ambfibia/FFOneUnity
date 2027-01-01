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
        bool flightBeforeNoClip;
        internal bool NoClip { get; private set; }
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
            if (!requested) DisableNoClip();
            StopSlope();
            LeaveSlider();
            ResetJumpPad();
            autoRun = Jumping = nanoJumpFresh = false;
            nanoDashTime = vertical = jumpAge = JumpLaunchVelocity = 0;
            MoveDirection = 0;
            Velocity = Vector3.zero;
            return chatFlight;
        }

        internal bool SetNoClip(bool enabled)
        {
            if (NoClip == enabled) return NoClip;
            if (!enabled)
            {
                DisableNoClip();
                if (!flightBeforeNoClip) SetChatFlight(false);
                return false;
            }
            if (!motor || !CanFly) return false;
            flightBeforeNoClip = chatFlight;
            SetChatFlight(true);
            NoClip = true;
            motor.detectCollisions = false;
            if (contacts) contacts.enabled = false;
            return true;
        }

        void DisableNoClip()
        {
            if (!NoClip) return;
            NoClip = false;
            if (motor) motor.detectCollisions = true;
            if (contacts && !Riding) contacts.enabled = true;
        }

        internal CollisionFlags StepChatFlight(Vector3 horizontal, bool canInput, bool ascend, bool descend, float delta)
        {
            vertical = canInput && ascend != descend ? GroundSpeed(1) * (ascend ? 1 : -1) : 0;
            if (!canInput || delta <= 0 || horizontal == Vector3.zero && vertical == 0)
                return CollisionFlags.None;

            var before = motor.transform.position;
            var displacement = (horizontal + Vector3.up * vertical) * delta;
            var flags = CollisionFlags.None;
            // detectCollisions affects other bodies. Move still sweeps the controller itself.
            if (NoClip) motor.transform.position = before + displacement;
            else
            {
                int steps = Mathf.CeilToInt(delta * 60);
                for (int i = 0; i < steps; i++) flags |= motor.Move(displacement / steps);
            }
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
