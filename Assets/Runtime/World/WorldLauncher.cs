using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace FFOne.World
{
    internal sealed class WorldLauncher
    {
        internal static readonly List<WorldLauncher> Loaded = new();
        internal readonly WorldBehaviour Owner;
        internal readonly Camera View;
        internal readonly Vector3 Center, CameraPosition, InitialRotation, MaximumRotation;
        internal readonly Renderer[] Models;
        const float CameraHeight = 1.4f;
        const float RotationSpeed = 1.6f / .0334f;
        internal readonly float Radius, MinPower, MaxPower;
        internal readonly int ObjectId;
        internal WorldLauncher(WorldBehaviour owner, Camera view, JToken record, Renderer[] models)
        {
            Owner = owner;
            View = view;
            var placement = owner.transform.localToWorldMatrix * WorldBehaviour.NativeMatrix(record["worldMatrix"]);
            // The sphere center is already expressed in Unity local coordinates. The camera
            // belongs at the launcher's pivot, independently of the trigger's vertical offset.
            Center = placement.MultiplyPoint3x4(WorldBehaviour.Vector(record["startPosition"]));
            CameraPosition = placement.MultiplyPoint3x4(Vector3.zero) + Vector3.up * CameraHeight;
            Models = models;
            Radius = (float)record["radius"];
            InitialRotation = placement.rotation.eulerAngles + WorldBehaviour.Vector(record["initialRotation"]);
            MaximumRotation = WorldBehaviour.Vector(record["maxRotation"]);
            MinPower = (float)record["minPower"];
            MaxPower = (float)record["maxPower"];
            ObjectId = (int)record["objectId"];
        }

        internal WorldLauncher(WorldBehaviour owner, Camera view, WorldLauncherPlacement placement)
        {
            Owner = owner;
            View = view;
            Center = owner.transform.TransformPoint(placement.Center);
            CameraPosition = owner.transform.TransformPoint(placement.Center + placement.OriginOffset) + Vector3.up * CameraHeight;
            Models = WorldBehaviour.Renderers(owner.Resolve(new JObject { ["models"] = new JArray(placement.Models) }));
            InitialRotation = new Vector3(0, owner.transform.eulerAngles.y + placement.Heading, 0);
            MaximumRotation = new Vector3(placement.AimLimits.x, placement.AimLimits.y, 0);
            Radius = placement.Radius;
            MinPower = placement.MinimumPower;
            MaxPower = placement.MaximumPower;
            ObjectId = placement.ObjectId;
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
                if (launcher.View != view || !launcher.Owner || !launcher.Owner.isActiveAndEnabled || !launcher.Owner.Ready) continue;
                float distance = launcher.DistanceSquared(midpoint, halfSegment, motor.radius);
                if (distance >= best) continue;
                closest = launcher;
                best = distance;
            }
            return closest;
        }
    }
}
