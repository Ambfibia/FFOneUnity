using System;
using System.Collections.Generic;
using FFOne.Content;
using FFOne.Network;
using FFOne.UI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace FFOne.World
{
    public sealed partial class NetworkWorldController
    {
        enum DetachedMode { Off, Free, Photo }
        DetachedMode detachedMode;
        float previousTimeScale;
        internal bool DetachedCameraActive => detachedMode != DetachedMode.Off;
        internal bool PhotoMode => detachedMode == DetachedMode.Photo;
        internal bool PreserveAdminMotion => autoRun || avatar && avatar.HasActiveEmote;
        internal event Action DetachedCameraExited;

        internal bool CanEnterDetachedCamera(bool photo) =>
            !DetachedCameraActive && isActiveAndEnabled && View && Player && MovementEnabled &&
            !playerDead && !Riding && !Ziplining && !UsingLauncher && !RewardSubject &&
            (photo ? !ReportingProjectile : cameraInput.Admin);

        // The local rocket/grenade motor owes the shard an impact. Let it finish
        // before stopping the simulation, including a late FIRE acknowledgement.
        bool ReportingProjectile
        {
            get
            {
                foreach (var key in projectiles.Keys)
                    if (key.player == projectilePlayerId) return true;
                return false;
            }
        }

        internal bool TryEnterDetachedCamera(bool photo)
        {
            if (!CanEnterDetachedCamera(photo)) return false;
            ClearCameraFocus();
            jumpInput.CancelPress();
            IsometricCamera.SetProjection(View, false);
            View.fieldOfView = cameraInput.Fov;
            if (projection)
            {
                projection.SetSilhouette(null);
                projection.SetSpeedBlur(0);
            }
            detachedMode = photo ? DetachedMode.Photo : DetachedMode.Free;
            if (Stream) Stream.DetachedView = View.transform;
            if (photo)
            {
                // The normal follow boom can look through NPCs. Start this
                // sweep inside the player's capsule before pausing physics.
                Physics.SyncTransforms();
                ConstrainPhotoCamera(Player.position + Vector3.up);
                // The socket, frontend and camera keep running on real time.
                if (damagePulse) damagePulse.enabled = false;
                previousTimeScale = Time.timeScale;
                Time.timeScale = 0;
            }
            return true;
        }

        internal void ExitDetachedCamera()
        {
            if (!DetachedCameraActive) return;
            bool resume = PhotoMode;
            detachedMode = DetachedMode.Off;
            if (Stream) Stream.DetachedView = null;
            if (resume)
            {
                Time.timeScale = previousTimeScale;
                foreach (int npc in endedWarnings) CancelEruption(npc);
                endedWarnings.Clear();
                foreach (var key in endedProjectiles)
                    if (projectiles.Remove(key, out var shot) && shot) Destroy(shot.gameObject);
                endedProjectiles.Clear();
            }
            cameraInput.Release();
            if (SecretCamera && projection) projection.SetSilhouette(PlayerRig);
            cameraPending = true;
            DetachedCameraExited?.Invoke();
            if (resume && Replicas && Replicas.isActiveAndEnabled) Replicas.ResumePresentation();
        }

        readonly HashSet<int> endedWarnings = new();
        readonly HashSet<(int player, int slot)> endedProjectiles = new();

        internal void RecordPhotoEffects(ProtocolFrame frame, ProjectileUpdate shot)
        {
            if (shot is { Phase: ProjectilePhase.Hit } && projectiles.ContainsKey((shot.PlayerId, shot.Slot)))
                endedProjectiles.Add((shot.PlayerId, shot.Slot));
            if (frame.PacketType is 0x31000025 or ProtocolNpcSkill.Hit or ProtocolNpcSkill.Corruption)
            {
                int npc = Protocol0104.Read32(frame.Payload, 0);
                if (eruptions.ContainsKey(npc) || corruptionWarnings.ContainsKey(npc)) endedWarnings.Add(npc);
            }
        }

        GameObject suspendedView;

        void OnEnable()
        {
            if (suspendedView)
            {
                var cameraRoot = suspendedView;
                suspendedView = null;
                cameraRoot.SetActive(true);
                cameraPending = true;
            }
            if (PersonalVehicleMounted) ConfigureVehicleEngine(PersonalVehicleId);
        }

        void OnDisable()
        {
            vehicleMotion.ReleaseBody();
            ExitDetachedCamera();
            cameraInput.Release();
            jumpInput.CancelPress();
            StopComputerLoop();
            GameAudio.StopLoop(vehicleEngine);
            // Deactivating the hierarchy already suspends the camera and projection.
            if (ownedRoot && View && View.gameObject.activeInHierarchy)
            {
                suspendedView = View.gameObject;
                suspendedView.SetActive(false);
            }
        }

        // Only photo mode suspends the motor. In free mode it still owns gravity,
        // platform contacts, autorun, emotes and the player's network position.
        bool TickDetachedCamera()
        {
            var keys = Keyboard.current;
            if (!View || !Player || !MovementEnabled || playerDead || !PhotoMode && !cameraInput.Admin ||
                GameplayInput.Pressed(GameplayAction.Escape) ||
                Gamepad.current?.buttonEast.wasPressedThisFrame == true)
            {
                ExitDetachedCamera();
                ConsumeHudInput();
                return true;
            }
            var origin = View.transform.position;
            bool readMouse = cameraInput.Capture(!InputBlocked, flyingCamera: true);
            if (Application.isFocused && !InputBlocked)
            {
                float delta = Mathf.Min(.1f, Time.unscaledDeltaTime);
                var (mouse, pad, turn) = ReadLookInput(readMouse, delta, out _);
                var (side, forward, _) = GameplayInput.Movement();
                bool descend = keys?.shiftKey.isPressed == true || PhotoMode && Gamepad.current?.buttonWest.isPressed == true;
                float lift = (GameplayInput.Held(GameplayAction.Jump) ? 1 : 0) - (descend ? 1 : 0);
                FlyCamera(View.transform, mouse + pad + Vector2.right * turn, new Vector3(side, lift, forward),
                    keys?.altKey.isPressed == true, delta);
            }
            if (PhotoMode) ConstrainPhotoCamera(origin);
            return PhotoMode;
        }

        void ConstrainPhotoCamera(Vector3 origin)
        {
            var eye = View.transform;
            LimitPhotoPosition(eye, Player.position);
            eye.position = origin + NativePlayerCamera.ResolveOffset(View, Player, origin, eye.position - origin, photo: true);
        }

        internal static void LimitPhotoPosition(Transform eye, Vector3 player)
        {
            const float radius = 2500 * .01f;
            eye.position = player + Vector3.ClampMagnitude(eye.position - player, radius);
        }

        internal static void FlyCamera(Transform eye, Vector2 look, Vector3 movement, bool fast, float delta)
        {
            var angles = eye.eulerAngles;
            float pitch = Mathf.Clamp(Mathf.DeltaAngle(0, angles.x) + look.y, -89, 89);
            float yaw = angles.y + look.x;
            // Flight uses the horizontal heading. Looking down must not change altitude.
            var horizontal = Vector3.ClampMagnitude(new Vector3(movement.x, 0, movement.z), 1);
            var direction = Quaternion.Euler(0, yaw, 0) * horizontal + Vector3.up * movement.y;
            float speed = NativePlayerMotor.RunSpeed * (fast ? 4 : 1);
            eye.SetPositionAndRotation(eye.position + direction * (speed * delta), Quaternion.Euler(pitch, yaw, 0));
        }
    }

    public sealed partial class NetworkWorldEntities
    {
        // Session keeps the authoritative interest set. Keep only the latest change
        // of each kind per actor, so a long exposure never queues a packet replay.
        readonly Dictionary<(WorldEntityKind, int), List<WorldUpdate>> photoChanges = new();

        void RememberChange(WorldUpdate update)
        {
            var key = (update.Entity.Kind, update.Entity.Id);
            if (update.Kind == WorldUpdateKind.Leave && !views.ContainsKey(key))
            {
                photoChanges.Remove(key);
                return;
            }
            if (!photoChanges.TryGetValue(key, out var changes)) photoChanges.Add(key, changes = new());
            if (update.Kind is WorldUpdateKind.Enter or WorldUpdateKind.Leave) changes.Clear();
            for (int i = 0; i < changes.Count; i++)
            {
                var old = changes[i];
                if (old.Kind != update.Kind) continue;
                update.HasHeading |= old.HasHeading;
                if (old.Kind == WorldUpdateKind.Equipment && old.EquipmentSlot == 0) update.EquipmentSlot = 0;
                changes.RemoveAt(i);
                break;
            }
            changes.Add(update);
        }

        internal void ResumePresentation()
        {
            foreach (var (key, changes) in photoChanges)
            {
                foreach (var change in changes) Changed(change);
                if (views.TryGetValue(key, out var view) && view && view.isActiveAndEnabled &&
                    changes.Exists(c => c.Kind == WorldUpdateKind.Move))
                    view.SnapToDestination(world.Stream);
            }
            photoChanges.Clear();
        }
    }
}
