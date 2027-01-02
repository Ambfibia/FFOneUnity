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
        readonly List<Renderer> hiddenForLauncher = new();
        readonly List<Renderer> hiddenLauncherModels = new();
        internal bool AimingLauncher => launcher != null;
        internal bool UsingLauncher => AimingLauncher || launcherFlight;
        internal float LauncherGauge => launcherCharge.Gauge;
        internal event Action<Vector3, Vector3, float> LauncherMoved;
        internal event Action<string> LauncherSound;
        internal bool HasLauncherTarget => LauncherTarget() != null;

        WorldLauncher LauncherTarget()
        {
            if (!motor || !LocalReady || !MovementEnabled || InputBlocked || playerDead || BuffMovementBlocked ||
                Riding || Ziplining || PersonalVehicleMounted || UsingLauncher) return null;
            var target = contacts.Nearest<WorldSceneLauncher>(Stream);
            return target ? target.Launcher : null;
        }

        internal bool TryStartLauncher()
        {
            var target = LauncherTarget();
            if (target == null) return false;
            StopSlope();
            ResetJumpPad();
            LeaveSlider();
            autoRun = freeCamera = nanoJumpFresh = false;
            nanoDashTime = playerAttackUntil = 0;
            MoveDirection = 0;
            Velocity = Vector3.zero;
            avatar.CancelEmote();
            if (TryGetPlayerAnimation(out var animation)) animation.CancelUpperMotion();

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

        internal static Vector3 AdvanceLauncherFlight(Vector3 velocity, float delta)
        {
            velocity.y = NativePlayerMotor.AdvanceJump(velocity.y, delta);
            return velocity;
        }

        bool TickLauncher()
        {
            if (!UsingLauncher) return false;
            if (playerDead || !MovementEnabled || Riding || PersonalVehicleMounted ||
                AimingLauncher && !launcher.Active)
            {
                StopLauncher();
                return false;
            }
            if (launcherFlight)
            {
                TickLauncherFlight();
                return true;
            }
            if (!InputBlocked && Application.isFocused &&
                (GameplayInput.Pressed(GameplayAction.Escape) || Gamepad.current?.buttonEast.wasPressedThisFrame == true))
            {
                StopLauncher();
                UpdateCamera();
                return true;
            }
            // South also boards the launcher. Its first release must never fire the shot.
            if (Time.frameCount == launcherEntryFrame) return true;
            if (!LocalReady || InputBlocked || BuffMovementBlocked || !Application.isFocused)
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
            IsometricCamera.SetProjection(View, false);
            float heading = launcher.InitialRotation.y + launcherAim.y + 180;
            View.transform.SetPositionAndRotation(launcher.CameraPosition, Quaternion.Euler(launcherAim.x, heading, 0));
        }

        void FireLauncher()
        {
            LauncherSound?.Invoke("launcher_stoppower");
            yaw = launcher.InitialRotation.y + launcherAim.y + 180;
            var forward = View.transform.forward;
            var start = launcher.CameraPosition + forward * 5;
            var launchVelocity = forward * Mathf.Lerp(launcher.MinPower, launcher.MaxPower, LauncherGauge);
            StopLauncher();
            // The barrel can end inside the collision margin. Commit the launch
            // in a presented cell and let flight wait there for the next step.
            var grid = WorldTileReference.Grid(start);
            if (!Stream.Includes(grid.x, grid.y) || !Stream.TilePresented(WorldTileReference.IdAt(grid.x, grid.y))) return;
            launcherFlight = true;
            NativePlayerMotor.Teleport(motor, start);
            Player.rotation = Quaternion.Euler(0, yaw, 0);
            avatar.SetLauncherPresentation(true);
            Velocity = launchVelocity;
            Jumping = true;
            jumpAge = vertical = 0;
            Stream.Anchor = start;
            LauncherMoved?.Invoke(start, Velocity, Player.eulerAngles.y);
            nextLaunchUpdate = Time.unscaledTime + .1f;
            LauncherSound?.Invoke("launcher_firing");
            UpdateCamera();
        }

        void TickLauncherFlight()
        {
            float dt = Mathf.Min(.1f, Time.deltaTime);
            var before = Player.position;
            var nextVelocity = AdvanceLauncherFlight(Velocity, dt);
            if (!CanAdvanceRoute(before + nextVelocity * dt))
            {
                cameraPending = true;
                return;
            }
            Velocity = nextVelocity;
            var flags = motor.Move(Velocity * dt);
            if (RevertUncoveredStep(before)) flags = CollisionFlags.Sides;
            if ((flags & (CollisionFlags.Sides | CollisionFlags.Below)) != 0)
            {
                StopLauncher();
                Velocity = Vector3.zero;
                vertical = jumpAge = JumpLaunchVelocity = 0;
                Jumping = (flags & CollisionFlags.Below) == 0;
                if (Jumping) JumpKey = JumpKey == uint.MaxValue ? 1073741823 : JumpKey + 1;
                if (TryGetPlayerAnimation(out var animation))
                    animation.UpdateLocomotion(0, 0, !Jumping, Jumping,
                        WorldWeaponCatalog.AnimationPrefix(weaponEquipType), false, dt, vertical);
                LauncherMoved?.Invoke(Player.position, Vector3.zero, Player.eulerAngles.y);
            }
            else if (Time.unscaledTime >= nextLaunchUpdate)
            {
                LauncherMoved?.Invoke(Player.position, Velocity, Player.eulerAngles.y);
                nextLaunchUpdate = Time.unscaledTime + .1f;
            }
            Stream.Anchor = Player.position;
            UpdateCamera();
        }
    }
}
