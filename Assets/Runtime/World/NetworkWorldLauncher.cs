using System;
using System.Collections.Generic;
using FFOne.UI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace FFOne.World
{
    [Flags]
    internal enum LauncherSignal { None = 0, Started = 1, Pulse = 2, Fired = 4 }

    internal struct LauncherCharge
    {
        internal float Gauge { get; private set; }
        bool charging, descending;

        internal LauncherSignal Step(bool pressed, bool released, float delta)
        {
            var signal = LauncherSignal.None;
            if (!charging)
            {
                if (!pressed) return signal;
                charging = true;
                signal = LauncherSignal.Started | LauncherSignal.Pulse;
            }

            // One second in either direction. The release frame still advances the gauge.
            Gauge += descending ? -delta : delta;
            if (Gauge > 1 || Gauge < 0)
            {
                Gauge = Mathf.Clamp01(Gauge);
                descending = !descending;
                signal |= LauncherSignal.Pulse;
            }
            if (released)
            {
                charging = false;
                signal |= LauncherSignal.Fired;
            }
            return signal;
        }
    }

    public sealed partial class NetworkWorldController
    {
        WorldLauncher launcher;
        Vector2 launcherAim;
        LauncherCharge launcherCharge;
        int launcherEntryFrame;
        float nextLaunchUpdate;
        bool launcherFlight;
        Vector3 launcherVelocity;
        readonly List<Renderer> hiddenForLauncher = new();
        readonly List<Renderer> hiddenLauncherModels = new();
        internal bool AimingLauncher => launcher != null;
        internal bool UsingLauncher => AimingLauncher || launcherFlight;
        internal float LauncherGauge => launcherCharge.Gauge;
        internal event Action<Vector3, Vector3, float> LauncherMoved;
        internal event Action<string> LauncherSound;
        internal bool HasLauncherTarget => LauncherTarget() != null;

        WorldLauncher LauncherTarget() =>
            Player && motor && IsReady && MovementEnabled && !InputBlocked && !playerDead && !BuffMovementBlocked &&
            !Riding && !Ziplining && !PersonalVehicleMounted && !UsingLauncher ? WorldLauncher.Find(View, motor) : null;

        internal bool TryStartLauncher()
        {
            var target = LauncherTarget();
            if (target == null) return false;
            StopSlope();
            ResetJumpPad();
            LeaveSlider();
            autoRun = freeCamera = nanoJump = nanoJumpFresh = false;
            nanoDashTime = playerAttackUntil = 0;
            MoveDirection = 0;
            Velocity = Vector3.zero;
            avatar.CancelEmote();
            avatar.PlayerAnimation?.CancelUpperMotion();

            launcher = target;
            launcherEntryFrame = Time.frameCount;
            launcherAim = Vector2.zero;
            launcherCharge = default;
            HideLauncherAvatar();
            // WorldObjectRange controls forceRenderingOff on scenery, even while aiming.
            foreach (var renderer in launcher.Models)
            {
                if (!renderer || !renderer.enabled) continue;
                renderer.enabled = false;
                hiddenLauncherModels.Add(renderer);
            }
            UpdateLauncherCamera();
            LauncherSound?.Invoke("launcher_clickon");
            return true;
        }

        void HideLauncherAvatar()
        {
            foreach (var renderer in avatar.GetComponentsInChildren<Renderer>())
            {
                if (renderer.forceRenderingOff) continue;
                renderer.forceRenderingOff = true;
                hiddenForLauncher.Add(renderer);
            }
        }

        void StopLauncher()
        {
            if (!UsingLauncher) return;
            foreach (var renderer in hiddenForLauncher) if (renderer) renderer.forceRenderingOff = false;
            hiddenForLauncher.Clear();
            foreach (var renderer in hiddenLauncherModels) if (renderer) renderer.enabled = true;
            hiddenLauncherModels.Clear();
            launcher = null;
            launcherCharge = default;
            if (launcherFlight && avatar) avatar.SetLauncherPresentation(false);
            launcherFlight = false;
        }

        internal static Vector3 SteerLauncher(Vector3 ballisticVelocity, float heading, float side)
        {
            var right = Quaternion.Euler(0, heading, 0) * Vector3.right;
            return ballisticVelocity + right * (side * NativePlayerMotor.RunSpeed);
        }

        bool TickLauncher()
        {
            if (!UsingLauncher) return false;
            if (playerDead || !MovementEnabled || Riding || PersonalVehicleMounted ||
                AimingLauncher && (!launcher.Owner || !launcher.Owner.isActiveAndEnabled))
            {
                StopLauncher();
                return false;
            }
            if (launcherFlight)
            {
                if (IsReady) TickLauncherFlight();
                return true;
            }
            if (!InputBlocked && Application.isFocused && (Keyboard.current?.escapeKey.wasPressedThisFrame == true ||
                GameplayInput.Pressed(GameplayAction.Escape) || Gamepad.current?.buttonEast.wasPressedThisFrame == true))
            {
                StopLauncher();
                UpdateCamera();
                return true;
            }
            // South also boards the launcher. Its first release must never fire the shot.
            if (Time.frameCount == launcherEntryFrame) return true;
            if (!IsReady || InputBlocked || BuffMovementBlocked || !Application.isFocused)
            {
                launcherCharge = default;
                return true;
            }

            float horizontal = (GameplayInput.Held(GameplayAction.Right) || GameplayInput.Held(GameplayAction.RightTurn) ? 1 : 0) -
                (GameplayInput.Held(GameplayAction.Left) || GameplayInput.Held(GameplayAction.LeftTurn) ? 1 : 0);
            float up = (GameplayInput.Held(GameplayAction.Up) ? 1 : 0) - (GameplayInput.Held(GameplayAction.Down) ? 1 : 0);
            launcherAim = launcher.Aim(launcherAim, horizontal, up, Mathf.Min(.1f, Time.deltaTime));
            UpdateLauncherCamera();

            var signal = launcherCharge.Step(GameplayInput.Pressed(GameplayAction.Jump),
                GameplayInput.Released(GameplayAction.Jump), Time.deltaTime);
            if ((signal & LauncherSignal.Started) != 0) LauncherSound?.Invoke("launcher_startpower");
            if ((signal & LauncherSignal.Pulse) != 0) LauncherSound?.Invoke("launcher_powerpulse");
            if ((signal & LauncherSignal.Fired) != 0) FireLauncher();
            return true;
        }

        void UpdateLauncherCamera()
        {
            float heading = launcher.InitialRotation.y + launcherAim.y + 180;
            View.transform.SetPositionAndRotation(launcher.CameraPosition, Quaternion.Euler(launcherAim.x, heading, 0));
        }

        void FireLauncher()
        {
            LauncherSound?.Invoke("launcher_stoppower");
            yaw = launcher.InitialRotation.y + launcherAim.y + 180;
            var forward = View.transform.forward;
            var start = launcher.CameraPosition + forward * 5;
            launcherVelocity = forward * Mathf.Lerp(launcher.MinPower, launcher.MaxPower, LauncherGauge);
            StopLauncher();
            launcherFlight = true;
            NativePlayerMotor.Teleport(motor, start);
            Player.rotation = Quaternion.Euler(0, yaw, 0);
            avatar.SetLauncherPresentation(true);
            Velocity = launcherVelocity;
            Jumping = true;
            jumpAge = vertical = 0;
            Stream.Anchor = start;
            LauncherMoved?.Invoke(start, launcherVelocity, yaw);
            nextLaunchUpdate = Time.unscaledTime + .1f;
            LauncherSound?.Invoke("launcher_firing");
            UpdateCamera();
        }

        void TickLauncherFlight()
        {
            float dt = Mathf.Min(.1f, Time.deltaTime);
            launcherVelocity.y = NativePlayerMotor.AdvanceJump(launcherVelocity.y, false, 0, dt, variable: false);
            float side = !InputBlocked && !BuffMovementBlocked && Application.isFocused
                ? (GameplayInput.Held(GameplayAction.Right) ? 1 : 0) - (GameplayInput.Held(GameplayAction.Left) ? 1 : 0)
                : 0;
            // Lateral input offsets this frame's movement without accumulating sideways acceleration.
            Velocity = SteerLauncher(launcherVelocity, yaw, side);
            var flags = motor.Move(Velocity * dt);
            if ((flags & (CollisionFlags.Sides | CollisionFlags.Below)) != 0)
            {
                StopLauncher();
                Velocity = Vector3.zero;
                vertical = jumpAge = JumpLaunchVelocity = 0;
                Jumping = (flags & CollisionFlags.Below) == 0;
                if (Jumping) JumpKey = JumpKey == uint.MaxValue ? 1073741823 : JumpKey + 1;
                avatar.PlayerAnimation?.UpdateLocomotion(0, 0, !Jumping, Jumping,
                    WorldWeaponCatalog.AnimationPrefix(weaponEquipType), false, dt, vertical);
                LauncherMoved?.Invoke(Player.position, Vector3.zero, yaw);
            }
            else if (Time.unscaledTime >= nextLaunchUpdate)
            {
                LauncherMoved?.Invoke(Player.position, Velocity, yaw);
                nextLaunchUpdate = Time.unscaledTime + .1f;
            }
            Stream.Anchor = Player.position;
            UpdateCamera();
        }
    }
}
