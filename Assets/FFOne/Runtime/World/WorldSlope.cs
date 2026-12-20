using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace FFOne.World
{
    internal sealed class WorldSlope
    {
        internal readonly WorldBehaviour Owner;
        internal readonly int ObjectId;
        internal readonly float Speed;
        internal readonly Vector3[] Points;

        WorldSlope(WorldBehaviour owner, int objectId, float speed, Vector3[] points)
        {
            Owner = owner;
            ObjectId = objectId;
            Speed = speed;
            Points = points;
        }

        internal static WorldSlope Read(WorldBehaviour owner, JToken trigger, Dictionary<string, JToken> waypoints)
        {
            float speed = (float?)trigger["speed"] ?? 0;
            int id = (int?)trigger["objectId"] ?? 0;
            int count = (int?)trigger["waypointCount"] ?? 0;
            if (id <= 0 || !float.IsFinite(speed) || speed <= 0 || count < 2 || count > waypoints.Count) return null;
            var points = new Vector3[count];
            string node = (string)trigger["head"];
            for (int i = 0; i < count; i++)
            {
                if (node == null || !waypoints.TryGetValue(node, out var waypoint) ||
                    waypoint["worldMatrix"] is not JArray matrix) return null;
                // Waypoint.transform.position is authoritative. The serialized point is relative to its parent.
                points[i] = owner.transform.TransformPoint(WorldBehaviour.NativeMatrix(matrix).MultiplyPoint3x4(Vector3.zero));
                if (!float.IsFinite(points[i].sqrMagnitude) || i > 0 && points[i] == points[i - 1]) return null;
                if (i == count - 1 && node != (string)trigger["tail"]) return null;
                node = (string)waypoint["next"];
            }
            return node == null ? new WorldSlope(owner, id, speed, points) : null;
        }

        internal bool Supports(CharacterController motor, out float normalY)
        {
            normalY = 0;
            // A capsule can ride the lip between two descending meshes, leaving the
            // floor under its centre more than a step below the bottom of the capsule.
            var center = motor.transform.TransformPoint(motor.center);
            float reach = motor.height * .5f + motor.radius + motor.stepOffset + motor.skinWidth;
            if (!Physics.Raycast(center, Vector3.down, out var hit, reach, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore) || hit.normal.y <= 0 ||
                !Owner.Slopes.TryGetValue(hit.collider, out var route) || route != this) return false;
            normalY = hit.normal.y;
            return true;
        }

        internal int NearestSegment(Vector3 position)
        {
            int segment = 0;
            float best = float.PositiveInfinity;
            for (int i = 0; i + 1 < Points.Length; i++)
            {
                Vector3 d = Points[i + 1] - Points[i];
                float fraction = Mathf.Clamp01(Vector3.Dot(position - Points[i], d) / d.sqrMagnitude);
                float distance = (position - (Points[i] + d * fraction)).sqrMagnitude;
                if (distance < best) { best = distance; segment = i; }
            }
            return segment;
        }
    }

    internal struct SlopeMotion
    {
        internal WorldSlope Route { get; private set; }
        internal Vector3 Drift { get; private set; }
        internal float Speed { get; private set; }
        internal float Heading { get; private set; }
        internal float PathHeading { get; private set; }
        int segment;

        internal void Begin(WorldSlope route, Vector3 position, float heading)
        {
            Route = route;
            segment = route.NearestSegment(position);
            Drift = Vector3.zero;
            Speed = 0;
            Heading = PathHeading = heading;
        }

        internal Vector3 Step(Vector3 position, float normalY, float side, float forward, float delta)
        {
            var points = Route.Points;
            var target = points[segment + 1];
            if (segment + 2 < points.Length && ((target - position).magnitude < .3f * Route.Speed ||
                Vector3.Dot(position - target, target - points[segment]) >= 0)) segment++;
            var direction = (points[segment + 1] - points[segment]).normalized;
            // EpUpdate damps horizontal drift and adds this frame's downhill impulse.
            Drift = Vector3.Lerp(new Vector3(Drift.x, 0, Drift.z), direction, .065f * delta * 30);
            Speed = (2 - normalY) * Route.Speed * .135f;
            PathHeading = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
            Heading = Mathf.LerpAngle(Heading, PathHeading + side * 35, 1.8f * delta);
            var lateral = Quaternion.Euler(0, Heading, 0) * Vector3.right * (side * .3f * 10);
            return Drift * (Speed * (2 + forward) * Route.Speed * .3f) + lateral - Vector3.up * NativePlayerMotor.Gravity;
        }
    }
}
