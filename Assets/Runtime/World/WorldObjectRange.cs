using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using Unity.Profiling;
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
        const float FadeDistance = 32; // NativeWorld's fade interval
        static readonly ProfilerMarker prepareScenery = new("FFOne.World.PrepareScenery");

        sealed class Group
        {
            internal Renderer[] Renderers;
            internal Vector3 Minimum = Vector3.positiveInfinity;
            internal Vector3 Maximum = Vector3.negativeInfinity;
            internal Vector4 CenterEnd;
            internal float AuthoredEnd;
            internal bool Unbounded, Applied, ResidencyPending, HasNearParts;
            internal bool? Hidden;

            internal void Measure(Transform model)
            {
                Vector3 localMin = Vector3.positiveInfinity, localMax = Vector3.negativeInfinity;
                var toModel = model.worldToLocalMatrix;
                foreach (var renderer in Renderers)
                {
                    if (!renderer || !renderer.TryGetComponent<MeshFilter>(out var filter) || !filter.sharedMesh)
                    {
                        Unbounded = true;
                        return;
                    }
                    var bounds = filter.sharedMesh.bounds;
                    Accumulate(bounds.min, bounds.max, toModel * renderer.transform.localToWorldMatrix,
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
        WorldMaterialState.CellMaterials materials;
        Renderer[] pending = Array.Empty<Renderer>();
        int nextRenderer;
        internal bool Preparing => nextRenderer < pending.Length;
        internal Exception PreparationError { get; private set; }
        WorldStreamer.CellPreparation preparation;
        WorldStreamer stream;
        Camera view;
        Vector3 previousCamera;
        bool contractsChanged, hasCamera, started, suspended;
        float horizon, visibility;

        void Awake()
        {
            preparation = WorldStreamer.PreparationFor(gameObject.scene);
            stream = preparation?.Stream;
            view = stream ? stream.View : Camera.main;
            CaptureModels();
            if (!Preparing) preparation = null;
            if (!stream) PrepareBatch();
        }

        // A single native query keeps unprepared scenery out of the first frame.
        // Models that leave this branch call MarkDynamic before changing parent.
        void CaptureModels()
        {
            pending = GetComponentsInChildren<Renderer>(true);
            suspended = !isActiveAndEnabled;
            if (suspended) return;
            foreach (var renderer in pending) renderer.forceRenderingOff = true;
        }

        Transform ModelOf(Transform target)
        {
            var root = transform;
            while (target)
            {
                var parent = target.parent;
                if (parent == root) return target;
                target = parent;
            }
            return null;
        }

        Group Prepare(Transform model, bool moving = false)
        {
            if (models.TryGetValue(model, out var existing))
            {
                if (moving)
                {
                    existing.Unbounded = true;
                    if (existing.Applied) ClearRange(existing);
                }
                return existing;
            }

            var renderers = model.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0) return null;
            var group = new Group { Renderers = renderers, HasNearParts = model.CompareTag("NearScenery") };
            models.Add(model, group);
            groups.Add(group);
            if (group.HasNearParts) near.UnionWith(renderers);
            // The cell's renderers keep their filtered variants when the range policy is removed.
            materials ??= new WorldMaterialState.CellMaterials(GeneratedRenderResources.For(gameObject));
            bool supported = WorldMaterialState.Prepare(group.Renderers, materials, stream);
            group.Unbounded = moving || !supported || (!group.HasNearParts && ReachesHorizon(model)) ||
                model.GetComponentInChildren<Animation>(true) || model.GetComponentInChildren<Animator>(true);
            if (!group.Unbounded) group.Measure(model);
            foreach (var renderer in renderers) renderer.forceRenderingOff = false;
            if (started) BindRange(group);
            return group;
        }

        // A barrier's own references define which renderers must fade together.
        internal void ShareBounds(Transform anchor, Transform part)
        {
            if (started || !anchor || !part || anchor.parent != transform || part.parent != transform) return;
            // WorldBarrierPanel fits its planes in Start. Measure the original geometry now.
            var group = Prepare(anchor);
            var other = Prepare(part);
            if (group == null || other == null || other == group) return;
            group.Minimum = Vector3.Min(group.Minimum, other.Minimum);
            group.Maximum = Vector3.Max(group.Maximum, other.Maximum);
            group.Unbounded |= other.Unbounded;
            group.HasNearParts |= other.HasNearParts;
            group.Renderers = group.Renderers.Concat(other.Renderers).ToArray();
            groups.Remove(other);
            models[part] = group;
        }

        void Start()
        {
            started = true;
            horizon = view ? view.farClipPlane : DefaultHorizon;
            visibility = stream ? stream.Visibility : 5;
            foreach (var group in groups) BindRange(group);
        }

        void BindRange(Group group)
        {
            if (group.Unbounded || !TryContract(group.Minimum, group.Maximum, out group.CenterEnd))
            {
                group.Unbounded = true;
                return;
            }
            group.AuthoredEnd = group.CenterEnd.w;
            group.CenterEnd.w = RangeEnd(group);
            ApplyRange(group);
        }

        void PrepareBatch()
        {
            using var marker = prepareScenery.Auto();
            try
            {
                while (Preparing && (preparation == null || preparation.TryBegin()))
                {
                    var renderer = pending[nextRenderer++];
                    if (!renderer) continue;
                    var model = ModelOf(renderer.transform);
                    if (model) Prepare(model);
                    else if (renderer.transform == transform) renderer.forceRenderingOff = false;
                }
            }
            catch (Exception error)
            {
                if (!stream) throw;
                PreparationError = error;
            }
            if (Preparing && PreparationError == null) return;
            pending = Array.Empty<Renderer>();
            preparation?.Unregister(PreparationError);
            preparation = null;
        }

        void OnEnable()
        {
            preparation?.Register();
            if (!suspended) return;
            suspended = false;
            for (int i = nextRenderer; i < pending.Length; i++)
                if (pending[i]) pending[i].forceRenderingOff = true;
            foreach (var group in groups)
            {
                foreach (var renderer in group.Renderers)
                    if (renderer) renderer.forceRenderingOff = false;
                if (started && !group.Unbounded) ApplyRange(group);
            }
        }

        void OnDisable()
        {
            preparation?.Unregister();
            hasCamera = false;
            // Retiring a whole root preserves its renderer state. Only removing
            // the policy from a live hierarchy needs to undo the overrides.
            if (!gameObject.activeInHierarchy) return;
            suspended = true;
            for (int i = nextRenderer; i < pending.Length; i++)
                if (pending[i]) pending[i].forceRenderingOff = false;
            foreach (var group in groups)
                if (group.Applied) ClearRange(group);
        }

        public static void MarkDynamic(Transform target) => PrepareModel(target, moving: true);

        internal static void PrepareModel(Transform target, bool moving = false)
        {
            if (!target) return;
            var range = target.GetComponentInParent<WorldObjectRange>(true);
            if (!range) return;
            var model = range.ModelOf(target);
            if (model) range.Prepare(model, moving);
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
            if (Preparing) PrepareBatch();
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

        static bool ReachesHorizon(Transform model)
        {
            if (model.CompareTag("HorizonScenery")) return true;
            // Assemblies share one fade group but keep their source prefabs as parts.
            if (!model.TryGetComponent<EnvironmentCompound>(out var compound)) return false;
            foreach (var part in compound.Parts)
                if (part != null && part.Target && part.Target.CompareTag("HorizonScenery")) return true;
            return false;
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
                float end = RangeEnd(group);
                if (group.CenterEnd.w == end) continue;
                group.CenterEnd.w = end;
                ApplyRange(group);
            }
        }

        float RangeEnd(Group group)
        {
            if (group.AuthoredEnd < DefaultHorizon)
                return Mathf.Min(horizon, group.AuthoredEnd * (.5f + visibility * .1f));
            if (horizon >= DefaultHorizon) return horizon;
            // Limit the adjustment to horizontal spans whose height and width
            // fit inside one fade interval. Broad scenery keeps the selected range.
            Vector3 size = group.Maximum - group.Minimum;
            if (size.y > FadeDistance || Mathf.Min(size.x, size.z) > FadeDistance) return horizon;
            // A 512 m slider track can extend beyond the reduced camera horizon on
            // both sides. Start the centre-based fade outside its geometry.
            return Mathf.Max(horizon, MinimumRangeEnd(group.Minimum, group.Maximum, group.CenterEnd));
        }

        static float MinimumRangeEnd(Vector3 minimum, Vector3 maximum, Vector3 center)
        {
            var farthest = Vector3.Max(Abs(minimum - center), Abs(maximum - center));
            return farthest.magnitude + FadeDistance;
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
            if (MinimumRangeEnd(minimum, maximum, decoded) >= end) return false;
            centerEnd = new Vector4(decoded.x, decoded.y, decoded.z, end); return true;
        }
        static bool Quantize(float value, float minimum, float step, int levels, out int code)
        {
            code = 0;
            if (float.IsNaN(value) || float.IsInfinity(value) || value < minimum || value >= minimum + step * levels) return false;
            code = (int)Mathf.Floor((value - minimum) / step); return true;
        }
        static Vector3 Abs(Vector3 value) => new(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z));
        internal static void Accumulate(Vector3 minimum, Vector3 maximum, Matrix4x4 matrix, ref Vector3 aggregateMin, ref Vector3 aggregateMax)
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
