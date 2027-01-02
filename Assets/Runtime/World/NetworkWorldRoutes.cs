using UnityEngine;

namespace FFOne.World
{
    internal sealed class AdminRoutePlayback
    {
        internal readonly struct Point
        {
            internal readonly Vector3 Position;
            internal readonly float Speed, Stop;

            internal Point(Vector3 position, float speed, float stop)
            {
                Position = position;
                Speed = speed;
                Stop = stop;
            }
        }

        readonly Point[] points;
        readonly bool cyclic;
        float waiting, inputDuration;
        int target = 1;

        internal bool Running { get; }
        internal bool Finished => target >= points.Length && waiting <= 0;
        internal Vector3 Position { get; private set; }

        internal AdminRoutePlayback(Point[] points, bool cyclic, bool running)
        {
            this.points = points;
            this.cyclic = cyclic;
            Running = running;
            Position = points[0].Position;
            waiting = points[0].Stop;
        }

        internal bool Interrupted(bool moving, float elapsed)
        {
            inputDuration = moving ? inputDuration + elapsed : 0;
            return inputDuration > 1;
        }

        internal Vector3 NextPosition(float delta)
        {
            if (waiting > 0 || Finished) return Position;
            var point = points[target];
            return Vector3.MoveTowards(Position, point.Position, point.Speed * delta);
        }

        internal void Advance(Vector3 next, float delta)
        {
            if (waiting > 0)
            {
                waiting -= delta;
                return;
            }
            if (Finished) return;
            var point = points[target];
            Position = next;
            if (Position != point.Position) return;
            waiting = point.Stop;
            if (++target == points.Length && cyclic) target = 0;
        }
    }

    public sealed partial class NetworkWorldController
    {
        AdminRoutePlayback routePreview;

        internal void CancelAdminRoute() => routePreview = null;

        internal bool PlayAdminRoute(AdminRoutePlayback route)
        {
            // The shard sends GOTO before the route rows. A later correction supersedes the demo.
            if (!Player || !avatar || !CanFly || (Player.position - route.Position).sqrMagnitude > 1) return false;
            autoRun = false;
            wallRun = default;
            routePreview = route;
            avatar.CancelEmote();
            return true;
        }

        bool TickAdminRoute(bool steering, float delta)
        {
            var route = routePreview;
            if (route == null) return false;
            if (!CanFly || BuffMovementBlocked || route.Finished || route.Interrupted(steering, Time.unscaledDeltaTime))
            {
                routePreview = null;
                return false;
            }
            var before = Player.position;
            var position = route.NextPosition(delta);
            if (InputBlocked || !CanAdvanceRoute(position))
            {
                Velocity = Vector3.zero;
                MoveDirection = 0;
                cameraPending = true;
                return true;
            }
            route.Advance(position, delta);
            Player.position = position;
            if (RevertUncoveredStep(before))
            {
                routePreview = null;
                return false;
            }
            var displacement = position - before;
            var forward = Vector3.ProjectOnPlane(displacement, Vector3.up);
            if (forward.sqrMagnitude > .000001f) Player.rotation = Quaternion.LookRotation(forward);
            Velocity = delta > 0 ? displacement / delta : Vector3.zero;
            bool moving = displacement.sqrMagnitude > .000001f;
            MoveDirection = WorldCoordinates.Direction(0, moving ? 1 : 0);
            if (TryGetPlayerAnimation(out var animation))
                animation.UpdateLocomotion(0, moving ? 1 : 0, true, false, LocomotionPrefix,
                    false, delta, walking: !route.Running);
            if (moving) Moved?.Invoke(position, Player.eulerAngles.y);
            Stream.Anchor = position;
            cameraPending = true;
            return true;
        }
    }
}
