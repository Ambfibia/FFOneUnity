using System.Collections.Generic;
using UnityEngine;

namespace FFOne.World
{
    internal sealed class WorldZipline
    {
        internal static readonly List<WorldZipline> Loaded = new();
        internal readonly WorldSceneZipline Owner;
        internal readonly Camera View;
        internal readonly Vector3 Start, End;
        internal readonly float Speed;
        readonly Matrix4x4 worldToTrigger;
        readonly Vector3 center, size, axis;
        readonly WorldSceneZipline.VolumeShape shape;
        readonly float radius, halfSegment;

        internal bool Active => Owner && Owner.isActiveAndEnabled && Owner.Route == this;

        internal WorldZipline(WorldSceneZipline route, Camera view)
        {
            Owner = route;
            View = view;
            var placement = route.transform;
            worldToTrigger = placement.worldToLocalMatrix;
            Start = placement.TransformPoint(route.From);
            End = placement.TransformPoint(route.To);
            Speed = Mathf.Abs(route.Speed);
            center = route.Center;
            size = route.Size;
            radius = Mathf.Max(0, route.Radius);
            halfSegment = Mathf.Max(0, Mathf.Abs(route.Height) * .5f - radius);
            axis = route.Direction switch
            {
                WorldSceneZipline.CapsuleAxis.X => Vector3.right,
                WorldSceneZipline.CapsuleAxis.Z => Vector3.forward,
                _ => Vector3.up
            };
            shape = route.Shape;
        }

        internal bool Valid
        {
            get
            {
                float length = Vector3.Distance(Start, End);
                return float.IsFinite(length) && length > .01f && float.IsFinite(Speed) && Speed > 0;
            }
        }

        internal bool Contains(Vector3 position)
        {
            var offset = worldToTrigger.MultiplyPoint3x4(position) - center;
            if (shape == WorldSceneZipline.VolumeShape.Box)
                return Mathf.Abs(offset.x) <= Mathf.Abs(size.x) * .5f &&
                    Mathf.Abs(offset.y) <= Mathf.Abs(size.y) * .5f && Mathf.Abs(offset.z) <= Mathf.Abs(size.z) * .5f;
            if (shape == WorldSceneZipline.VolumeShape.Capsule)
                offset -= axis * Mathf.Clamp(Vector3.Dot(offset, axis), -halfSegment, halfSegment);
            return offset.sqrMagnitude <= radius * radius;
        }

        internal static WorldZipline Find(Camera view, Vector3 position)
        {
            WorldZipline nearest = null;
            float nearestDistance = float.PositiveInfinity;
            foreach (var route in Loaded)
            {
                if (route.View != view || !route.Active || !route.Contains(position)) continue;
                float distance = (route.Start - position).sqrMagnitude;
                if (distance < nearestDistance) { nearest = route; nearestDistance = distance; }
            }
            return nearest;
        }
    }
}
