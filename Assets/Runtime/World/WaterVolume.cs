using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FFOne.World
{
    // The local origin lies on the upper face. A deep or wholly submerged scene can
    // define the camera's medium without adding a solid collider to the player motor.
    [DisallowMultipleComponent]
    public sealed class WaterVolume : MonoBehaviour
    {
        public enum Medium { Water, FusionMatter, Air }

        public Medium Liquid;
        [Min(.01f)] public float Width = 32;
        [Min(.01f)] public float Length = 32;
        [Min(.01f)] public float Depth = 24;
        [Min(1)] public float Visibility = 32;
        [Range(0, 2)] public float Distortion = 1;

        static readonly HashSet<WaterVolume> active = new();

        void OnEnable() => active.Add(this);
        void OnDisable() => active.Remove(this);

        internal static bool At(Vector3 position, PhysicsScene physics, float margin, out Immersion result)
        {
            result = default;
            bool found = false;
            foreach (var volume in active)
            {
                if (!volume || volume.gameObject.scene.GetPhysicsScene() != physics) continue;
                var point = volume.transform.InverseTransformPoint(position);
                if (Mathf.Abs(point.x) > volume.Width * .5f || Mathf.Abs(point.z) > volume.Length * .5f ||
                    point.y < -volume.Depth) continue;
                if (volume.Liquid == Medium.Air)
                {
                    if (point.y > 0) continue;
                    result = default;
                    return true;
                }
                var normal = volume.transform.worldToLocalMatrix.transpose.MultiplyVector(Vector3.up).normalized;
                float depth = Vector3.Dot(volume.transform.position - position, normal);
                if (depth < -margin) continue;
                if (!found || depth > result.Depth)
                    result = new Immersion(depth, volume.Liquid == Medium.FusionMatter,
                        volume.Visibility, volume.Distortion, normal);
                found = true;
            }
            return found;
        }

        void OnDrawGizmosSelected()
        {
            var previous = Gizmos.matrix;
            var color = Gizmos.color;
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = Liquid switch
            {
                Medium.FusionMatter => Color.green,
                Medium.Water => Color.cyan,
                _ => Color.white
            };
            Gizmos.DrawWireCube(Vector3.down * (Depth * .5f), new Vector3(Width, Depth, Length));
            Gizmos.matrix = previous;
            Gizmos.color = color;
        }
    }

    internal readonly struct Immersion
    {
        const int Liquids = (1 << SurfaceInfection.WaterLayer) | (1 << SurfaceInfection.FusionMatterLayer);
        // Existing water colliders are upward-facing sheets with no bottom.
        // Bound the search so an unrelated cave far below a lake stays dry.
        const float SearchHeight = 16;

        internal readonly float Depth, Strength, Visibility, Distortion;
        internal readonly Vector3 Normal;
        internal readonly bool Infected;
        internal bool HasSurface => Visibility > 0;

        internal Immersion(float depth, bool infected, float visibility, float distortion, Vector3 normal)
        {
            Normal = normal;
            Depth = depth;
            Strength = Mathf.SmoothStep(0, 1, depth / .25f);
            Infected = infected;
            Visibility = Mathf.Max(1, visibility);
            Distortion = distortion;
        }

        internal static Immersion Sample(PhysicsScene physics, Vector3 position, float margin = 0)
        {
            if (WaterVolume.At(position, physics, margin, out var volume)) return volume;
            // Cast down from above as Physics.queriesHitBackfaces is normally false.
            if (!physics.Raycast(position + Vector3.up * SearchHeight, Vector3.down, out var hit,
                    SearchHeight + margin, Liquids, QueryTriggerInteraction.Ignore) ||
                hit.collider is not MeshCollider) return default;
            bool infected = hit.collider.gameObject.layer == SurfaceInfection.FusionMatterLayer;
            var normal = hit.normal.y < 0 ? -hit.normal : hit.normal;
            return new Immersion(Vector3.Dot(hit.point - position, normal), infected, infected ? 15 : 32, 1, normal);
        }

        internal Vector4 Fog(Vector4 atmosphere)
        {
            if (Strength <= 0) return atmosphere;
            float density = Mathf.Sqrt(-Mathf.Log(.02f)) / Visibility;
            var water = Infected ? new Vector4(.24f, .49f, .065f, density) : new Vector4(.048f, .34f, .44f, density);
            return Vector4.Lerp(atmosphere, water, Strength);
        }
    }
}
