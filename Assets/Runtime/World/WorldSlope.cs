using System;
using System.Collections.Generic;
using UnityEngine;

namespace FFOne.World
{
    internal sealed class WorldSlope
    {
        internal static readonly List<WorldSlope> Loaded = new();
        internal readonly HashSet<Collider> Surfaces = new();
        internal readonly int ObjectId;
        internal readonly float Speed;
        internal readonly Vector3[] Points;

        internal WorldSlope(WorldSceneSlope trigger)
        {
            ObjectId = trigger.ObjectId;
            Speed = trigger.Speed;
            if (ObjectId <= 0 || !float.IsFinite(Speed) || Speed <= 0 ||
                trigger.Waypoints == null || trigger.Waypoints.Length < 2)
                throw new InvalidOperationException("Invalid slope path " + ObjectId);
            Points = new Vector3[trigger.Waypoints.Length];
            for (int i = 0; i < Points.Length; i++)
            {
                var waypoint = trigger.Waypoints[i];
                if (!waypoint) throw new InvalidOperationException($"Missing waypoint {i} on slope {ObjectId}");
                Points[i] = waypoint.position;
                if (!float.IsFinite(Points[i].sqrMagnitude) || i > 0 && Points[i] == Points[i - 1])
                    throw new InvalidOperationException($"Invalid waypoint {i} on slope {ObjectId}");
            }
            foreach (var model in trigger.Models)
            {
                if (!model) throw new InvalidOperationException("Missing model on slope " + ObjectId);
                // Include every visible piece so short sections do not fade before their neighbours.
                WorldObjectRange.MarkDynamic(model);
                foreach (var surface in model.GetComponentsInChildren<Collider>(true))
                    if (!surface.isTrigger) Surfaces.Add(surface);
            }
        }

        internal static WorldSlope Find(Collider surface)
        {
            foreach (var slope in Loaded)
                if (slope.Surfaces.Contains(surface)) return slope;
            return null;
        }

        // A side contact from CharacterController.Move can be a rim, even when
        // the near side of the capsule is actually resting on another object.
        internal static bool Floor(CharacterController motor, bool riding, out RaycastHit hit, Vector3 drift = default)
        {
            var center = motor.transform.TransformPoint(motor.center);
            // The sphere can still rest against the previous lip after the
            // centre has gone over it. Include its radius for a moving rider.
            float gap = riding ? .15f * NativePlayerMotor.Gravity : motor.radius + motor.stepOffset + motor.skinWidth;
            if (riding && drift.sqrMagnitude > 0) gap += motor.radius;
            float reach = motor.height * .5f + gap;
            if (!Physics.Raycast(center, Vector3.down, out hit, reach, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore)) return false;
            float minUp = Mathf.Cos(motor.slopeLimit * Mathf.Deg2Rad);
            if (hit.normal.y < minUp)
            {
                // The bevel between two sections can be almost vertical. Look
                // beyond a descending lip only, never up a wall or across a rim.
                drift.y = 0;
                if (!riding || hit.distance < motor.height * .5f || Vector3.Dot(hit.normal, drift.normalized) < .5f)
                    return false;
                var ahead = center + drift.normalized * (2 * motor.radius);
                return Physics.Raycast(ahead, Vector3.down, out hit, reach,
                           Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                       hit.distance > motor.height * .5f && hit.normal.y >= minUp;
            }
            // On a grade the bottom sphere touches uphill of the centre ray.
            float fromSphere = hit.distance - (motor.height * .5f - motor.radius);
            return riding || fromSphere * hit.normal.y <= motor.radius + motor.stepOffset + motor.skinWidth;
        }

        internal bool Supports(CharacterController motor, out float normalY, Vector3 drift = default)
        {
            normalY = 0;
            if (!Floor(motor, true, out var hit, drift) || !Surfaces.Contains(hit.collider) ||
                !OnTrack(hit, motor)) return false;
            normalY = hit.normal.y;
            return true;
        }

        internal bool OnTrack(RaycastHit floor, CharacterController motor)
        {
            // The bed and both raised edges can share one mesh and identical
            // normals. Trace the cross-section towards the path. A bank is
            // continuous, whereas a rim has a step, a gap or a steep inside face.
            int segment = NearestSegment(floor.point);
            var along = Points[segment + 1] - Points[segment];
            along.y = 0;
            var inward = Points[segment] - floor.point;
            inward.y = 0;
            if (along.sqrMagnitude > 0)
                inward += along * Mathf.Clamp01(-Vector3.Dot(inward, along) / along.sqrMagnitude);
            float distance = inward.magnitude;
            if (distance <= motor.skinWidth) return true;
            int count = Mathf.CeilToInt(distance / motor.radius);
            float height = floor.point.y;
            float step = motor.stepOffset;
            float minUp = Mathf.Cos(motor.slopeLimit * Mathf.Deg2Rad);
            for (int i = 1; i <= count; ++i)
            {
                var origin = floor.point + inward * ((float)i / count);
                origin.y = height + step;
                if (!Physics.Raycast(origin, Vector3.down, out var next, 2 * step, Physics.DefaultRaycastLayers,
                        QueryTriggerInteraction.Ignore) || next.normal.y < minUp ||
                    !Surfaces.Contains(next.collider)) return false;
                height = next.point.y;
            }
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

        internal int StartTarget(Vector3 position)
        {
            // StartSlope selects a waypoint in 3D. On the outgoing side of a
            // bend it can already target the next node while the incoming
            // segment remains the closest cross-section for the floor check.
            int closest = 0;
            float best = float.PositiveInfinity;
            for (int i = 0; i < Points.Length; i++)
            {
                float distance = (Points[i] - position).sqrMagnitude;
                if (distance >= best) continue;
                best = distance;
                closest = i;
            }
            if (closest + 1 < Points.Length && Vector3.Dot(Points[closest] - position, Points[closest + 1] - position) < 0)
                closest++;
            return closest;
        }
    }

    internal struct SlopeMotion
    {
        internal WorldSlope Route { get; private set; }
        internal Vector3 Drift { get; private set; }
        internal float Speed { get; private set; }
        internal float Heading { get; private set; }
        internal float PathHeading { get; private set; }
        int target;

        internal void Begin(WorldSlope route, Vector3 position, float heading)
        {
            Route = route;
            target = route.StartTarget(position);
            Drift = Vector3.zero;
            Speed = 0;
            Heading = PathHeading = heading;
        }

        internal Vector3 Step(Vector3 position, float normalY, float side, float forward, float delta, bool contact = true)
        {
            var points = Route.Points;
            // A landing midway down a short section starts with no drift.
            // Looking a full turn ahead from rest can send the player straight onto a rim.
            float lead = .3f * Route.Speed * (target == 0 ? 1 : Drift.magnitude);
            bool passed = target > 0 && Vector3.Dot(position - points[target], points[target] - points[target - 1]) >= 0;
            if (target + 1 < points.Length && ((points[target] - position).magnitude < lead || passed)) target++;
            var from = target == 0 ? position : points[target - 1];
            var direction = (points[target] - from).normalized;
            // A short airborne step across a seam still damps drift but adds no downhill impulse.
            Drift = Vector3.Lerp(new Vector3(Drift.x, 0, Drift.z), contact ? direction : Vector3.zero, .065f * delta * 30);
            Speed = (2 - normalY) * Route.Speed * .135f;
            PathHeading = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
            Heading = Mathf.LerpAngle(Heading, PathHeading + side * 35, 1.8f * delta);
            var lateral = Quaternion.Euler(0, Heading, 0) * Vector3.right * (side * .3f * 10);
            return Drift * (Speed * (2 + forward) * Route.Speed * .3f) + lateral - Vector3.up * NativePlayerMotor.Gravity;
        }
    }
}
