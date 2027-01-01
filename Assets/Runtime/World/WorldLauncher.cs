using UnityEngine;

namespace FFOne.World
{
    internal sealed class WorldLauncher
    {
        internal readonly WorldSceneLauncher Owner;
        internal Vector3 CameraPosition => Owner.transform.position + Vector3.up * CameraHeight;
        internal Vector3 InitialRotation => Owner.transform.eulerAngles + Owner.InitialRotation;
        internal readonly Renderer[] Models;
        const float CameraHeight = 1.4f;
        const float RotationSpeed = 1.6f / .0334f;
        internal Vector2 MaximumRotation => Owner.AimLimits;
        internal float MinPower => Owner.MinimumPower;
        internal float MaxPower => Owner.MaximumPower;
        internal bool Active => Owner && Owner.Active && Owner.Launcher == this;

        internal WorldLauncher(WorldSceneLauncher launcher)
        {
            Owner = launcher;
            Models = WorldObjectRange.RenderersOf(launcher.Models);
        }

        internal Vector2 Aim(Vector2 current, float horizontal, float up, float delta)
        {
            float step = RotationSpeed * delta;
            return new Vector2(Mathf.Clamp(current.x - up * step, -MaximumRotation.x, 0),
                Mathf.Clamp(current.y + horizontal * step, -MaximumRotation.y, MaximumRotation.y));
        }
    }
}
