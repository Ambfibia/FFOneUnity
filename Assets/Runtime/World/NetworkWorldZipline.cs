using System;
using FFOne.UI;
using UnityEngine;

namespace FFOne.World
{
    internal readonly struct ZiplineMovement
    {
        internal readonly Vector3 Start, Position, Direction;
        internal readonly float Moved, Length, Speed, Heading;
        internal readonly bool Started, Detached;

        internal ZiplineMovement(Vector3 start, Vector3 position, Vector3 direction, float moved,
            float length, float speed, float heading, bool started, bool detached)
        {
            Start = start; Position = position; Direction = direction;
            Moved = moved; Length = length; Speed = speed; Heading = heading;
            Started = started; Detached = detached;
        }
    }

    public sealed partial class NetworkWorldController
    {
        const float ZiplineSendInterval = .1f;
        const float DefaultZiplineHang = 2.2f;
        WorldZipline zipline;
        float ziplineDistance, ziplineLength, ziplinePacketTime;
        Vector3 ziplineDirection;
        int ziplineAttachFrame;
        internal bool Ziplining => zipline != null;
        internal bool HasZiplineTarget => ZiplineTarget() != null;
        internal event Action<ZiplineMovement> ZiplineMoved;

        WorldZipline ZiplineTarget()
        {
            if (!LocalReady || !MovementEnabled || InputBlocked || playerDead || BuffMovementBlocked ||
                Riding || PersonalVehicleMounted || Ziplining) return null;
            var target = contacts.Nearest<WorldSceneZipline>(Stream);
            var route = target ? target.Route : null;
            return route != null && Stream.CanMoveTo(route.Start) ? route : null;
        }

        internal bool TryStartZipline()
        {
            var route = ZiplineTarget();
            if (route == null) return false;
            StopSlope();
            ResetJumpPad();
            LeaveSlider();
            autoRun = false; freeCamera = false;
            zipline = route; ziplineAttachFrame = Time.frameCount;
            ziplineDistance = ziplinePacketTime = 0;
            ziplineLength = Vector3.Distance(route.Start, route.End);
            ziplineDirection = (route.End - route.Start) / ziplineLength;
            var forward = new Vector3(ziplineDirection.x, 0, ziplineDirection.z);
            if (forward.sqrMagnitude > .0001f) yaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
            Player.rotation = Quaternion.Euler(0, yaw, 0);
            NativePlayerMotor.Teleport(motor, route.Start - Vector3.up * DefaultZiplineHang);
            Stream.Anchor = Player.position;
            vertical = 0; Jumping = false; MoveDirection = 0;
            Velocity = ziplineDirection * route.Speed;
            if (avatar) avatar.SetZiplinePresentation(true);
            if (LocalNano) LocalNano.SetNano(0);
            PublishZipline(started: true);
            return true;
        }

        bool TickZipline()
        {
            if (!Ziplining) return false;
            if (!Player || !Stream || !MovementEnabled || !zipline.Active)
            {
                StopZipline();
                return false;
            }
            float delta = Mathf.Min(Time.deltaTime, .1f);
            if (Time.frameCount != ziplineAttachFrame)
            {
                float nextDistance = Mathf.Min(ziplineLength, ziplineDistance + zipline.Speed * delta);
                float hang = avatar ? avatar.ZiplineHangHeight(DefaultZiplineHang) : DefaultZiplineHang;
                Vector3 target = zipline.Start + ziplineDirection * nextDistance - Vector3.up * hang;
                // A jump can release the trolley even while the next cell is loading.
                bool detached = !InputBlocked && Application.isFocused && GameplayInput.Pressed(GameplayAction.Jump);
                if (CanAdvanceRoute(target))
                {
                    var before = Player.position;
                    motor.Move(target - before);
                    ziplineDistance = nextDistance;
                    ziplinePacketTime += delta;
                    detached |= RevertUncoveredStep(before);
                }
                if (detached || ziplineDistance >= ziplineLength)
                {
                    PublishZipline(detached: detached);
                    StopZipline();
                    Jumping = true;
                    jumpAge = 0; vertical = JumpLaunchVelocity = 0;
                    JumpKey = JumpKey == uint.MaxValue ? 1073741823 : JumpKey + 1;
                }
                else if (ziplinePacketTime >= ZiplineSendInterval) PublishZipline();
            }
            Stream.Anchor = Player.position;
            UpdateCamera();
            return true;
        }

        void PublishZipline(bool started = false, bool detached = false)
        {
            ziplinePacketTime = 0;
            ZiplineMoved?.Invoke(new ZiplineMovement(zipline.Start, Player.position, ziplineDirection, ziplineDistance,
                ziplineLength, zipline.Speed, Player.eulerAngles.y, started, detached));
        }

        void StopZipline(bool detached = false)
        {
            if (!Ziplining) return;
            if (detached && Player) PublishZipline(detached: true);
            zipline = null;
            Velocity = Vector3.zero;
            if (avatar) avatar.SetZiplinePresentation(false);
        }
    }
}
