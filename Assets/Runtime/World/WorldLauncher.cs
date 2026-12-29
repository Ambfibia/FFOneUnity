using System;
using System.Collections.Generic;
using UnityEngine;

namespace FFOne.World
{
    internal sealed class WorldLauncher
    {
        internal static readonly List<WorldLauncher> Loaded = new();
        internal readonly WorldSceneLauncher Owner;
        internal readonly Camera View;
        internal readonly Vector3 Center, CameraPosition, InitialRotation, MaximumRotation;
        internal readonly Renderer[] Models;
        const float CameraHeight = 1.4f;
        const float RotationSpeed = 1.6f / .0334f;
        internal readonly float Radius, MinPower, MaxPower;
        internal readonly int ObjectId;
        internal bool Active => Owner && Owner.isActiveAndEnabled && Owner.Launcher == this;

        internal WorldLauncher(WorldSceneLauncher launcher, Camera view)
        {
            Owner = launcher;
            View = view;
            var pivot = launcher.transform;
            // The camera belongs at the barrel pivot, independently of the trigger offset.
            Center = pivot.TransformPoint(launcher.Center);
            CameraPosition = pivot.position + Vector3.up * CameraHeight;
            Models = WorldObjectRange.RenderersOf(launcher.Models);
            InitialRotation = pivot.eulerAngles + launcher.InitialRotation;
            MaximumRotation = launcher.AimLimits;
            Radius = launcher.Radius;
            MinPower = launcher.MinimumPower;
            MaxPower = launcher.MaximumPower;
            ObjectId = launcher.ObjectId;
        }

        internal Vector2 Aim(Vector2 current, float horizontal, float up, float delta)
        {
            float step = RotationSpeed * delta;
            return new Vector2(Mathf.Clamp(current.x - up * step, -MaximumRotation.x, 0),
                Mathf.Clamp(current.y + horizontal * step, -MaximumRotation.y, MaximumRotation.y));
        }

        internal float DistanceSquared(Vector3 midpoint, float halfSegment, float motorRadius)
        {
            var offset = Center - midpoint;
            offset.y -= Mathf.Clamp(offset.y, -halfSegment, halfSegment);
            // The authored trigger radius is already in world units.
            float reach = Radius + motorRadius;
            return offset.sqrMagnitude <= reach * reach ? offset.sqrMagnitude : float.PositiveInfinity;
        }

        internal static WorldLauncher Find(Camera view, CharacterController motor)
        {
            var midpoint = motor.transform.TransformPoint(motor.center);
            float halfSegment = Mathf.Max(0, motor.height * .5f - motor.radius);
            WorldLauncher closest = null;
            float best = float.PositiveInfinity;
            foreach (var launcher in Loaded)
            {
                if (launcher.View != view || !launcher.Active) continue;
                float distance = launcher.DistanceSquared(midpoint, halfSegment, motor.radius);
                if (distance >= best) continue;
                closest = launcher;
                best = distance;
            }
            return closest;
        }
    }
}
