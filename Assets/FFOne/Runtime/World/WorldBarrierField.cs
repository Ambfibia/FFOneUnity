using System;
using System.Collections.Generic;
using UnityEngine;

namespace FFOne.World
{
    // One authored Plane08 per EPbarrier supplies the wall's position, tangent
    // and material. The generator body and its emissive shell stay in place.
    internal static class WorldBarrierField
    {
        const string Prefab = ":CustomAssetBundle-b4f543c102ded400fbc6f1da25d9679a#";
        const int Field = 5516;
        static readonly int SpanId = Shader.PropertyToID("_Span");
        static readonly int OpenEndsId = Shader.PropertyToID("_OpenEnds");

        internal readonly struct Panel
        {
            internal readonly Vector3 Center;
            internal readonly Vector3 Right;
            internal readonly float Radius;

            internal Panel(Vector3 center, Vector3 right, float radius)
            {
                Center = center;
                Right = Vector3.ProjectOnPlane(right, Vector3.up).normalized;
                Radius = radius;
            }
        }

        internal static void Bind(Dictionary<string, List<Transform>> nodes)
        {
            var panels = new List<Panel>();
            var surfaces = new List<MeshRenderer>();
            foreach (var pair in nodes)
            {
                int start = pair.Key.IndexOf(Prefab, StringComparison.Ordinal);
                if (start < 0 || !int.TryParse(pair.Key.AsSpan(start + Prefab.Length), out int mesh)) continue;
                // Only consume the old wave planes and their marker. The two
                // sphere meshes (4959 and 5531) use their authored transforms.
                if (mesh is not (4890 or >= 5514 and <= 5521 or 5529 or 5530 or 5645 or 5646)) continue;
                foreach (var target in pair.Value)
                {
                    if (!target) continue;
                    var renderer = target.GetComponentInChildren<MeshRenderer>(true);
                    if (!renderer) continue;
                    if (mesh != Field)
                    {
                        renderer.enabled = false;
                        continue;
                    }

                    // Preserve the original clip's maximum reach, including
                    // the smaller generator scale used in the tutorial.
                    float radius = renderer.localBounds.extents.x * Mathf.Abs(renderer.transform.lossyScale.x) * 80.5f;
                    panels.Add(new Panel(renderer.bounds.center, renderer.transform.right, radius));
                    surfaces.Add(renderer);
                }
            }

            // Resolve all neighbours from the untouched source transforms.
            var properties = new MaterialPropertyBlock();
            for (int i = 0; i < panels.Count; i++)
            {
                var panel = panels[i];
                bool left = FindEnd(panel, -panel.Right, panels, out var a);
                bool right = FindEnd(panel, panel.Right, panels, out var b);
                Fit(surfaces[i], panel.Radius, a, b, left, right, properties);
            }
        }

        internal static bool FindEnd(Panel panel, Vector3 direction, List<Panel> panels, out Vector3 end)
        {
            end = panel.Center + direction * panel.Radius;
            float nearest = float.PositiveInfinity;
            foreach (var other in panels)
            {
                var offset = other.Center - panel.Center;
                float reach = panel.Radius + other.Radius;
                // Some cells have coincident perimeters on separate floors.
                if (Mathf.Abs(offset.y) > reach) continue;
                offset.y = 0;
                // Sparse runs reach 89 m between 50 m emitters. Do not
                // bridge separate stretches beyond 1.8 diameters.
                float distance = offset.sqrMagnitude;
                if (distance >= nearest || distance > 3.24f * reach * reach || Vector3.Dot(offset, direction) <= 0) continue;

                var join = (panel.Center + other.Center) * 0.5f;
                float cross = Vector3.Cross(direction, other.Right).y;
                if (Mathf.Abs(cross) < 0.5f)
                {
                    // Along a straight run, share the midpoint despite small
                    // differences in spacing and alignment between emitters.
                    if (Mathf.Abs(Vector3.Cross(direction, offset).y) > reach * 0.35f ||
                        Mathf.Abs(Vector3.Cross(other.Right, offset).y) > reach * 0.35f) continue;
                }
                else
                {
                    // At corners both panels must reach their intersection.
                    float along = Vector3.Cross(offset, other.Right).y / cross;
                    float across = Vector3.Cross(offset, direction).y / cross;
                    if (along <= 0 || along > panel.Radius * 3.2f || Mathf.Abs(across) > other.Radius * 3.2f) continue;
                    join.x = panel.Center.x + direction.x * along;
                    join.z = panel.Center.z + direction.z * along;
                }
                nearest = distance;
                end = join;
            }
            return nearest < float.PositiveInfinity;
        }

        static void Fit(MeshRenderer renderer, float radius, Vector3 a, Vector3 b,
            bool left, bool right, MaterialPropertyBlock properties)
        {
            var horizontal = b - a;
            horizontal.y = 0;
            float width = horizontal.magnitude;
            if (width < 0.01f) return;
            var target = renderer.transform;
            var bounds = renderer.localBounds;
            target.rotation = Quaternion.LookRotation(Vector3.Cross(horizontal, Vector3.up));
            // Enclose the entire slope in the culling bounds. The shader fades
            // the top and bottom along the line between the two shared ends.
            float height = 2 * radius + Mathf.Abs(b.y - a.y);
            var size = Vector3.Scale(bounds.size, target.lossyScale);
            target.localScale = Vector3.Scale(target.localScale, new Vector3(width / size.x, height / size.y, 1));
            target.position = (a + b) * 0.5f - target.TransformVector(bounds.center);
            renderer.GetPropertyBlock(properties);
            properties.SetVector(SpanId, new Vector4(width, radius, a.y, b.y));
            properties.SetVector(OpenEndsId, new Vector4(left ? 0 : 1, right ? 0 : 1, 0, 0));
            renderer.SetPropertyBlock(properties);
            renderer.enabled = true;
        }
    }
}
