using System;
using System.Collections.Generic;
using UnityEngine;

namespace FFOne.World
{
    // The Rust contract groups sibling prefab parts, quantizes one shared
    // center/end, and bypasses every group whose bounds contain its fade band.
    public sealed class WorldObjectRange : MonoBehaviour
    {
        internal const float DefaultHorizon = 340;

        sealed class Group
        {
            internal WorldObjectRange Driver;
            internal readonly List<WorldObjectRange> Members = new();
            internal Vector4 CenterEnd;
            internal float AuthoredEnd;
            internal bool Finalized, Unbounded, Applied, ResidencyPending;
        }
        // Unity may deserialize this component on a loading thread after script reload.
        // Allocate native rendering state only when the main thread updates a renderer.
        static class RangeProperties
        {
            internal static readonly MaterialPropertyBlock Block = new();
            internal static readonly int RangeId = Shader.PropertyToID("_FFObjectRange");
        }
        static int updatedFrame = -1;
        static Vector3 previousCamera, frameCamera;
        static bool hasCamera, moved;
        // Only the tile driver owns a dictionary. Its lifetime follows the streamed scene.
        Dictionary<(string PrefabOwner, EntityId Model), Group> groups;
        bool contractsChanged;
        Group group;
        (string PrefabOwner, EntityId Model) key;
        Renderer[] renderers;
        bool? hidden;
        float presentationEnd;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetCamera() { updatedFrame = -1; hasCamera = false; }

        public static void Attach(GameObject model, float cpuPresentationEnd = 0)
        {
            Attach(model, cpuPresentationEnd, null);
        }

        internal static void Attach(GameObject model, float cpuPresentationEnd, WorldMaterialState.CellTextures textures)
        {
            if (!model) return;
            var renderers = model.GetComponentsInChildren<Renderer>(true);
            bool supportsRange = WorldMaterialState.Prepare(renderers, textures);
            if (model.TryGetComponent<WorldObjectRange>(out _)) return;
            var tile = model.transform.parent;
            if (!tile) return;
            if (!tile.TryGetComponent<WorldObjectRange>(out var driver))
                driver = tile.gameObject.AddComponent<WorldObjectRange>();
            driver.groups ??= new();
            var member = model.AddComponent<WorldObjectRange>();
            member.enabled = false; // One coordinator per tile performs all range work.
            member.renderers = renderers;
            member.presentationEnd = cpuPresentationEnd;
            string owner = PrefabOwner(model.name);
            member.key = (owner, owner == null ? model.GetEntityId() : EntityId.None);
            if (!driver.groups.TryGetValue(member.key, out var group))
                driver.groups.Add(member.key, group = new Group { Driver = driver });
            member.group = group; group.Members.Add(member);
            if (!supportsRange || model.GetComponentInChildren<Animation>(true) || model.GetComponentInChildren<Animator>(true))
                group.Unbounded = true;
        }

        public static void FinalizeTile(GameObject tile)
        {
            if (tile && tile.TryGetComponent<WorldObjectRange>(out var driver)) driver.FinalizeGroups();
        }

        internal void FinalizeGroups()
        {
            var work = FinalizeGroupsAsync(null);
            while (work.MoveNext()) { }
        }

        internal System.Collections.IEnumerator FinalizeGroupsAsync(System.Diagnostics.Stopwatch timer)
        {
            if (groups == null) yield break;
            foreach (var group in groups.Values)
            {
                group.Finalized = true;
                if (!group.Unbounded)
                {
                    bool hasBounds = false; Vector3 minimum = Vector3.positiveInfinity, maximum = Vector3.negativeInfinity;
                    foreach (var member in group.Members)
                    {
                        if (!member) continue;
                        // Match Rust's local aggregation followed by one member-to-world transform.
                        Vector3 localMin = Vector3.positiveInfinity, localMax = Vector3.negativeInfinity;
                        bool hasLocal = false;
                        foreach (var renderer in member.renderers)
                        {
                            var filter = renderer.GetComponent<MeshFilter>();
                            if (!filter || !filter.sharedMesh) { group.Unbounded = true; break; }
                            Bounds local = filter.sharedMesh.bounds;
                            Matrix4x4 matrix = member.transform.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
                            Accumulate(local.min, local.max, matrix, ref localMin, ref localMax); hasLocal = true;
                        }
                        if (group.Unbounded) break;
                        if (hasLocal) { Accumulate(localMin, localMax, member.transform.localToWorldMatrix, ref minimum, ref maximum); hasBounds = true; }
                    }
                    if (!hasBounds || !TryContract(minimum, maximum, out group.CenterEnd)) group.Unbounded = true;
                }
                group.AuthoredEnd = group.CenterEnd.w;
                ApplyRange(group);
                if (timer != null && timer.ElapsedMilliseconds >= 2) { yield return null; timer.Restart(); }
            }
        }

        // Only scenery already in the outermost distance band moves with the horizon.
        // Small props keep their authored fade distance during camera flyovers.
        internal void SetHorizon(float distance, float visibility)
        {
            if (groups == null) return;
            foreach (var group in groups.Values)
            {
                if (!group.Finalized || group.Unbounded) continue;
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

        static void ApplyRange(Group group)
        {
            foreach (var member in group.Members)
            {
                if (!member) continue;
                foreach (var renderer in member.renderers)
                {
                    if (!renderer || group.Unbounded && !group.Applied) continue;
                    SetRange(renderer, group.Unbounded ? Vector4.zero : group.CenterEnd);
                }
            }
            group.ResidencyPending = true;
            group.Applied = !group.Unbounded;
            group.Driver.contractsChanged = true;
        }

        public static void MarkDynamic(Transform target)
        {
            if (!target) return;
            foreach (var member in target.GetComponentsInChildren<WorldObjectRange>(true))
                if (member.group != null) MakeUnbounded(member.group);
        }
        static void MakeUnbounded(Group group)
        {
            if (group.Unbounded) return;
            group.Unbounded = true;
            foreach (var member in group.Members)
            {
                if (!member) continue;
                foreach (var renderer in member.renderers)
                {
                    if (!renderer) continue;
                    renderer.forceRenderingOff = false;
                    if (!group.Applied) continue;
                    SetRange(renderer, Vector4.zero);
                }
            }
            group.Applied = false;
        }

        void LateUpdate()
        {
            if (groups == null) return;
            // All tiles, including newly loaded ones, share the same four-metre steps.
            if (updatedFrame != Time.frameCount)
            {
                var camera = Camera.main;
                if (!camera) return;
                updatedFrame = Time.frameCount;
                frameCamera = camera.transform.position;
                moved = !hasCamera || (frameCamera - previousCamera).sqrMagnitude >= 16;
                if (moved) { hasCamera = true; previousCamera = frameCamera; }
            }
            if (!moved && !contractsChanged) return;
            contractsChanged = false;
            UpdateResidency(frameCamera, moved);
        }

        internal void UpdateResidency(Vector3 position, bool cameraMoved)
        {
            foreach (var group in groups.Values)
            {
                if (!group.Finalized || group.Unbounded || !cameraMoved && !group.ResidencyPending) continue;
                group.ResidencyPending = false;
                var center = new Vector3(group.CenterEnd.x, group.CenterEnd.y, group.CenterEnd.z);
                float distanceSquared = (position - center).sqrMagnitude;
                foreach (var member in group.Members)
                {
                    float end = member.presentationEnd > 0 ? member.presentationEnd : group.CenterEnd.w;
                    bool hidden = distanceSquared >= end * end;
                    // Range owns forceRenderingOff. Race visibility uses Renderer.enabled independently.
                    if (member.hidden == hidden || !member) continue;
                    member.hidden = hidden;
                    foreach (var renderer in member.renderers)
                        if (renderer && renderer.forceRenderingOff != hidden) renderer.forceRenderingOff = hidden;
                }
            }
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
        static string PrefabOwner(string name)
        {
            int start = name.IndexOf("[prefab:", StringComparison.Ordinal);
            if (start < 0) return null;
            start += 8; int end = name.IndexOf(':', start);
            return end > start ? name.Substring(start, end - start) : null;
        }
        void OnDestroy()
        {
            if (group == null) return;
            group.Members.Remove(this);
            if (group.Members.Count == 0) group.Driver.groups.Remove(key);
        }
    }
}
