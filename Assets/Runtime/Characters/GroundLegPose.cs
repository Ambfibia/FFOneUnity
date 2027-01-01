using System;
using System.Collections.Generic;
using UnityEngine;

namespace FFOne.Content
{
    // Both player and NPC rigs are Generic Mecanim rigs. Keep the two-bone
    // solution in world space so mirrored joint axes and unit conversions work.
    internal sealed class GroundLegPose
    {
        readonly Transform root, pelvis;
        readonly Leg left, right;
        WorldCastBuffer hits;
        Vector3 originalPelvis;
        bool applied;
        float shift;

        GroundLegPose(Transform root, Transform pelvis, Leg left, Leg right)
        {
            this.root = root;
            this.pelvis = pelvis;
            this.left = left;
            this.right = right;
        }

        internal static GroundLegPose Bind(Transform root, IEnumerable<Transform> bones)
        {
            foreach (var bone in bones)
            {
                if (bone.name is not ("Bip01 Pelvis" or "Bip01_Pelvis")) continue;
                var left = Leg.Bind(bone, "L");
                var right = Leg.Bind(bone, "R");
                if (left != null && right != null) return new GroundLegPose(root, bone, left, right);
            }
            return null;
        }

        internal void Restore()
        {
            if (!applied || !pelvis) return;
            pelvis.localPosition = originalPelvis;
            left.Restore();
            right.Restore();
            applied = false;
        }

        internal void Apply(bool adapt, float heel, float delta)
        {
            if (!pelvis || applied) return;
            if (!adapt && heel <= 0)
            {
                shift = 0;
                return;
            }
            originalPelvis = pelvis.localPosition;
            left.Capture();
            right.Capture();
            applied = true;
            float height = Mathf.Max(.2f, (pelvis.position.y - root.position.y) * 2);
            // Only the rendered skeleton moves. Preserve authored lift during
            // strides instead of pinning the swing foot to the ground.
            float limit = height * .25f;
            float blend = 1 - Mathf.Exp(-18 * delta);
            if (adapt) hits ??= new WorldCastBuffer();
            left.Probe(root, hits, limit, adapt, blend);
            right.Probe(root, hits, limit, adapt, blend);
            float desired = Mathf.Lerp(Mathf.Min(left.Offset, right.Offset), Mathf.Max(left.Offset, right.Offset), .2f);
            shift = adapt ? Mathf.Lerp(shift, desired, blend) : 0;
            pelvis.position += Vector3.up * Mathf.Clamp(shift + heel, -limit, limit);
            left.Solve(root.forward, heel);
            right.Solve(root.forward, heel);
        }

        sealed class Leg
        {
            readonly Transform thigh, calf, ankle;
            Quaternion hipRotation, calfRotation, ankleRotation, footWorld;
            Vector3 footPosition, footWorldPosition, normal = Vector3.up;
            internal float Offset { get; private set; }

            Leg(Transform thigh, Transform calf, Transform ankle)
            {
                this.thigh = thigh;
                this.calf = calf;
                this.ankle = ankle;
            }

            internal static Leg Bind(Transform pelvis, string side)
            {
                string prefix = pelvis.name.Contains('_') ? $"Bip01_{side}_" : $"Bip01 {side} ";
                var thigh = pelvis.Find(prefix + "Thigh");
                var calf = thigh ? thigh.Find(prefix + "Calf") : null;
                var ankle = calf ? calf.Find(prefix + "Foot") : null;
                return ankle ? new Leg(thigh, calf, ankle) : null;
            }

            internal void Capture()
            {
                hipRotation = thigh.localRotation;
                calfRotation = calf.localRotation;
                ankleRotation = ankle.localRotation;
                footPosition = ankle.localPosition;
                footWorldPosition = ankle.position;
                footWorld = ankle.rotation;
            }

            internal void Restore()
            {
                thigh.localRotation = hipRotation;
                calf.localRotation = calfRotation;
                ankle.SetLocalPositionAndRotation(footPosition, ankleRotation);
            }

            internal void Probe(Transform root, WorldCastBuffer hits, float limit, bool adapt, float blend)
            {
                if (!adapt)
                {
                    normal = Vector3.up;
                    Offset = 0;
                    return;
                }
                float height = root.position.y;
                var origin = new Vector3(ankle.position.x, height + limit, ankle.position.z);
                var floor = Vector3.up;
                float target = 0;
                foreach (var hit in hits.Ray(new Ray(origin, Vector3.down), limit * 2, QueryTriggerInteraction.Ignore, sorted: true))
                {
                    if (hit.normal.y < .65f || hit.collider is CharacterController || hit.collider.transform.IsChildOf(root)) continue;
                    target = hit.point.y - height;
                    floor = hit.normal;
                    break;
                }
                Offset = Mathf.Lerp(Offset, target, blend);
                normal = Vector3.Slerp(normal, floor, blend);
            }

            internal void Solve(Vector3 forward, float heel)
            {
                if (heel > 0) ankle.position -= Vector3.up * heel;
                var target = footWorldPosition + Vector3.up * Offset;
                var hip = thigh.position;
                Vector3 upper = calf.position - hip, lower = ankle.position - calf.position;
                float a = upper.magnitude, b = lower.magnitude;
                if (a < .01f || b < .01f) return;
                if ((ankle.position - target).sqrMagnitude > .000001f)
                {
                    Vector3 axis = (target - hip).normalized;
                    var bend = Vector3.ProjectOnPlane(calf.position - hip, ankle.position - hip);
                    if (bend.sqrMagnitude < a * a * .0004f) bend = forward;
                    bend = Vector3.ProjectOnPlane(bend, axis).normalized;
                    // Bound flexion to 115 degrees and do not hyperextend.
                    float minReach = Mathf.Sqrt(a * a + b * b + 2 * a * b * Mathf.Cos(115 * Mathf.Deg2Rad));
                    float reach = Mathf.Clamp(Vector3.Distance(hip, target), minReach, a + b);
                    float along = (a * a + reach * reach - b * b) / (2 * reach);
                    var knee = axis * along + bend * Mathf.Sqrt(Mathf.Max(0, a * a - along * along));
                    thigh.rotation = Quaternion.RotateTowards(thigh.rotation,
                        Quaternion.FromToRotation(upper, knee) * thigh.rotation, 32);
                    calf.rotation = Quaternion.RotateTowards(calf.rotation,
                        Quaternion.FromToRotation(ankle.position - calf.position, target - calf.position) * calf.rotation, 52);
                }
                ankle.rotation = Quaternion.RotateTowards(footWorld,
                    Quaternion.FromToRotation(Vector3.up, normal) * footWorld, 25);
            }
        }

        // Measure the actual gap under the arch before remapping the shoe onto
        // a moving avatar. A flat sole, including a thick platform, has no gap.
        internal static float HeelHeight(GameObject shoes)
        {
            var skins = shoes.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (skins.Length == 0) return 0;
            var baked = new Mesh();
            var points = new List<Vector3>();
            var triangles = new List<int>();
            try
            {
                float best = 0;
                foreach (var skin in skins)
                {
                    skin.BakeMesh(baked);
                    baked.GetVertices(points);
                    var matrix = shoes.transform.worldToLocalMatrix * skin.transform.localToWorldMatrix;
                    for (int i = 0; i < points.Count; ++i) points[i] = matrix.MultiplyPoint3x4(points[i]);
                    for (int sub = 0; sub < baked.subMeshCount; ++sub)
                    {
                        baked.GetTriangles(triangles, sub);
                        best = Mathf.Max(best, ArchHeight(points, triangles));
                    }
                }
                return best;
            }
            finally
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(baked);
                else UnityEngine.Object.DestroyImmediate(baked);
            }
        }

        internal static float ArchHeight(List<Vector3> points, List<int> triangles)
        {
            float back = float.PositiveInfinity, front = float.NegativeInfinity;
            foreach (var v in points)
            {
                back = Mathf.Min(back, v.z);
                front = Mathf.Max(front, v.z);
            }
            if (front - back < .08f) return 0;
            Span<float> sole = stackalloc float[40];
            sole.Fill(float.PositiveInfinity);
            for (int index = 0; index < triangles.Count; ++index)
            {
                var a = points[triangles[index]];
                var b = points[triangles[index % 3 == 2 ? index - 2 : index + 1]];
                if (a.z > b.z) (a, b) = (b, a);
                if (b.z - a.z < .00001f) continue;
                for (int i = 0; i < sole.Length; i++)
                {
                    float z = Mathf.Lerp(back, front, (i + .5f) / sole.Length);
                    if (z < a.z || z > b.z) continue;
                    sole[i] = Mathf.Min(sole[i], Mathf.Lerp(a.y, b.y, (z - a.z) / (b.z - a.z)));
                }
            }
            int heel = 0, toe = 24;
            for (int i = 1; i < 16; ++i) if (sole[i] < sole[heel]) heel = i;
            for (int i = 25; i < 40; ++i) if (sole[i] < sole[toe]) toe = i;
            float surface = Mathf.Max(sole[heel], sole[toe]);
            if (surface > .015f) return 0;
            float gap = 0;
            for (int i = heel + 1; i < toe; ++i)
                if (float.IsFinite(sole[i])) gap = Mathf.Max(gap, sole[i] - surface);
            return gap is >= .015f and <= .11f ? gap : 0;
        }
    }
}
