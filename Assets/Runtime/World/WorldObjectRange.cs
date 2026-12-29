using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace FFOne.World
{
    // One rendering policy for the Environment branch. A model's native
    // renderers share its bounds, even if its mesh has several parts.
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-300)]
    public sealed class WorldObjectRange : MonoBehaviour
    {
        internal const float DefaultHorizon = 340;
        const float NearDistance = 130;

        sealed class Group
        {
            internal readonly List<Renderer> Renderers = new();
            internal Vector3 Minimum = Vector3.positiveInfinity;
            internal Vector3 Maximum = Vector3.negativeInfinity;
            internal Vector4 CenterEnd;
            internal float AuthoredEnd;
            internal bool Unbounded, Applied, ResidencyPending, HasNearParts;
            internal bool? Hidden;

            internal void Add(Transform model, Renderer[] renderers)
            {
                Renderers.AddRange(renderers);
                if (Unbounded) return;
                Vector3 localMin = Vector3.positiveInfinity, localMax = Vector3.negativeInfinity;
                foreach (var renderer in renderers)
                {
                    if (!renderer.TryGetComponent<MeshFilter>(out var filter) || !filter.sharedMesh)
                    {
                        Unbounded = true;
                        return;
                    }
                    var bounds = filter.sharedMesh.bounds;
                    Accumulate(bounds.min, bounds.max, model.worldToLocalMatrix * renderer.transform.localToWorldMatrix,
                        ref localMin, ref localMax);
                }
                Accumulate(localMin, localMax, model.localToWorldMatrix, ref Minimum, ref Maximum);
            }
        }

        static class RangeProperties
        {
            internal static readonly MaterialPropertyBlock Block = new();
            internal static readonly int RangeId = Shader.PropertyToID("_FFObjectRange");
        }

        readonly Dictionary<Transform, Group> models = new();
        readonly HashSet<Group> groups = new();
        readonly HashSet<Renderer> near = new();
        readonly WorldMaterialState.CellTextures textures = new();
        WorldStreamer stream;
        Camera view;
        Vector3 previousCamera;
        bool contractsChanged, hasCamera, started;
        float horizon, visibility;

        void Awake()
        {
            stream = WorldStreamer.ForScene(gameObject.scene);
            view = stream ? stream.View : Camera.main;
            foreach (Transform model in transform)
            {
                var renderers = model.GetComponentsInChildren<Renderer>(true);
                if (renderers.Length == 0) continue;
                bool supported = WorldMaterialState.Prepare(renderers, textures, stream);
                var group = new Group
                {
                    Unbounded = !supported || IsRailSegment(model.name) ||
                        model.GetComponentInChildren<Animation>(true) || model.GetComponentInChildren<Animator>(true)
                };
                group.Add(model, renderers);
                models.Add(model, group);
                groups.Add(group);
                group.HasNearParts = model.CompareTag("NearScenery");
                if (group.HasNearParts) near.UnionWith(renderers);
            }
        }

        // A barrier's own references define which renderers must fade together.
        internal void ShareBounds(Transform anchor, Transform part)
        {
            if (started || !part || !models.TryGetValue(anchor, out var group) ||
                !models.TryGetValue(part, out var other) || other == group) return;
            group.Minimum = Vector3.Min(group.Minimum, other.Minimum);
            group.Maximum = Vector3.Max(group.Maximum, other.Maximum);
            group.Unbounded |= other.Unbounded;
            group.HasNearParts |= other.HasNearParts;
            group.Renderers.AddRange(other.Renderers);
            groups.Remove(other);
            models[part] = group;
        }

        void Start()
        {
            started = true;
            foreach (var group in groups)
            {
                if (group.Unbounded || !TryContract(group.Minimum, group.Maximum, out group.CenterEnd))
                {
                    group.Unbounded = true;
                    continue;
                }
                group.AuthoredEnd = group.CenterEnd.w;
                ApplyRange(group);
            }
            SetHorizon(view ? view.farClipPlane : DefaultHorizon, stream ? stream.Visibility : 5);
        }

        void OnEnable()
        {
            if (!started) return;
            foreach (var group in groups)
                if (!group.Unbounded) ApplyRange(group);
        }

        void OnDisable()
        {
            hasCamera = false;
            foreach (var group in groups)
                if (group.Applied) ClearRange(group);
        }

        void OnDestroy() => textures.Release();

        public static void MarkDynamic(Transform target)
        {
            if (!target) return;
            var range = target.GetComponentInParent<WorldObjectRange>(true);
            if (!range) return;
            while (target && target.parent != range.transform) target = target.parent;
            if (!target || !range.models.TryGetValue(target, out var group)) return;
            group.Unbounded = true;
            if (group.Applied) ClearRange(group);
        }

        static void ClearRange(Group group)
        {
            foreach (var renderer in group.Renderers)
            {
                if (!renderer) continue;
                renderer.forceRenderingOff = false;
                SetRange(renderer, Vector4.zero);
            }
            group.Hidden = null;
            group.Applied = false;
        }

        void ApplyRange(Group group)
        {
            foreach (var renderer in group.Renderers)
                if (renderer) SetRange(renderer, group.CenterEnd);
            group.ResidencyPending = true;
            group.Applied = true;
            contractsChanged = true;
        }

        void LateUpdate()
        {
            if (!view) view = stream ? stream.View : Camera.main;
            if (!view) return;
            if (view.farClipPlane != horizon || stream && stream.Visibility != visibility)
                SetHorizon(view.farClipPlane, stream ? stream.Visibility : 5);
            Vector3 position = view.transform.position;
            bool moved = !hasCamera || (position - previousCamera).sqrMagnitude >= 16;
            if (!moved && !contractsChanged) return;
            if (moved) { hasCamera = true; previousCamera = position; }
            contractsChanged = false;
            UpdateResidency(position, moved);
        }

        internal void UpdateResidency(Vector3 position, bool cameraMoved)
        {
            foreach (var group in groups)
            {
                if (!group.Applied || !cameraMoved && !group.ResidencyPending) continue;
                group.ResidencyPending = false;
                float squared = (position - (Vector3)group.CenterEnd).sqrMagnitude;
                bool hide = squared >= group.CenterEnd.w * group.CenterEnd.w;
                if (group.Hidden == hide && !group.HasNearParts) continue;
                group.Hidden = hide;
                // Race visibility controls Renderer.enabled independently.
                foreach (var renderer in group.Renderers)
                {
                    if (!renderer) continue;
                    bool hidden = group.HasNearParts && near.Contains(renderer) ? squared >= NearDistance * NearDistance : hide;
                    if (renderer.forceRenderingOff != hidden) renderer.forceRenderingOff = hidden;
                }
            }
        }

        internal static Renderer[] RenderersOf(IEnumerable<Transform> models) => models.Where(model => model)
            .SelectMany(model => model.GetComponentsInChildren<Renderer>(true)).Distinct().ToArray();

        internal static bool AnyVisible(Renderer[] renderers)
        {
            foreach (var renderer in renderers)
                if (renderer && renderer.isVisible) return true;
            return false;
        }

        static bool IsRailSegment(string modelName)
        {
            // Published names are model-material-texture. Roads also use monorail textures.
            int end = modelName.IndexOf('-');
            if (end < 0) end = modelName.Length;
            const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
            return modelName.StartsWith("Rail_", comparison) ||
                modelName.StartsWith("Monorail_", comparison) ||
                modelName.StartsWith("MonorailBend_", comparison) ||
                modelName.StartsWith("Slide_", comparison) ||
                modelName.StartsWith("PartSlide_", comparison) ||
                modelName.IndexOf("_rail_", 0, end, comparison) >= 0 ||
                modelName.IndexOf("_monorail_", 0, end, comparison) >= 0 &&
                modelName.IndexOf("_car_", 0, end, comparison) < 0 ||
                modelName.StartsWith("ep_", comparison) &&
                modelName.IndexOf("_slide_", 0, end, comparison) >= 0;
        }

        // Only scenery already in the outermost distance band moves with the horizon.
        // Small props keep their authored fade distance during camera flyovers.
        internal void SetHorizon(float distance, float visibility)
        {
            horizon = distance;
            this.visibility = visibility;
            foreach (var group in groups)
            {
                if (group.Unbounded) continue;
                float end = group.AuthoredEnd >= DefaultHorizon ? distance :
                    Mathf.Min(distance, group.AuthoredEnd * (.5f + visibility * .1f));
                if (group.CenterEnd.w == end) continue;
                group.CenterEnd.w = end;
                ApplyRange(group);
            }
        }

        static void SetRange(Renderer renderer, Vector4 value)
        {
            var block = RangeProperties.Block;
            renderer.GetPropertyBlock(block);
            block.SetVector(RangeProperties.RangeId, value);
            renderer.SetPropertyBlock(block);
        }

        // Public for focused parity tests. The result is the exact decoded Rust tag in Unity space.
        public static bool TryContract(Vector3 minimum, Vector3 maximum, out Vector4 centerEnd)
        {
            centerEnd = Vector4.zero;
            Vector3 center = (minimum + maximum) * .5f;
            float radius = (maximum - minimum).magnitude * .5f;
            if (!Quantize(-center.x, -8192, 16, 512, out int x) || !Quantize(center.z, 0, 16, 512, out int z) ||
                !Quantize(center.y, -18000, 20, 1024, out int y) || float.IsNaN(radius) || float.IsInfinity(radius)) return false;
            int code = Mathf.Min(15, (int)Mathf.Floor((Mathf.Clamp(radius * 35, 75, DefaultHorizon) - 75) / 265 * 15 + .5f));
            Vector3 decoded = new(8192 - (x + .5f) * 16, -18000 + (y + .5f) * 20, (z + .5f) * 16);
            float end = 75 + code / 15f * 265;
            Vector3 low = Abs(minimum - decoded), high = Abs(maximum - decoded);
            Vector3 farthest = Vector3.Max(low, high);
            if (farthest.magnitude + 32 >= end) return false;
            centerEnd = new Vector4(decoded.x, decoded.y, decoded.z, end); return true;
        }
        static bool Quantize(float value, float minimum, float step, int levels, out int code)
        {
            code = 0;
            if (float.IsNaN(value) || float.IsInfinity(value) || value < minimum || value >= minimum + step * levels) return false;
            code = (int)Mathf.Floor((value - minimum) / step); return true;
        }
        static Vector3 Abs(Vector3 value) => new(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z));
        static void Accumulate(Vector3 minimum, Vector3 maximum, Matrix4x4 matrix, ref Vector3 aggregateMin, ref Vector3 aggregateMax)
        {
            for (int i = 0; i < 8; i++)
            {
                Vector3 p = matrix.MultiplyPoint3x4(new Vector3((i & 1) == 0 ? minimum.x : maximum.x,
                    (i & 2) == 0 ? minimum.y : maximum.y, (i & 4) == 0 ? minimum.z : maximum.z));
                aggregateMin = Vector3.Min(aggregateMin, p); aggregateMax = Vector3.Max(aggregateMax, p);
            }
        }
    }
}
