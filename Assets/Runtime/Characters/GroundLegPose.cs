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

        internal static (Transform left, Transform right) FindFeet(IEnumerable<Transform> bones)
        {
            Transform leftFoot = null, rightFoot = null;
            foreach (var bone in bones)
            {
                if (!bone) continue;
                string name = bone.name;
                if (name is "Bip01 L Foot" or "Bip01_L_Foot" or "Bip02 L Foot" or "Bip01 Foot.L" or "Foot.L" or "L_Foot" ||
                    name.StartsWith("Foot.L_", StringComparison.Ordinal)) leftFoot = bone;
                if (name is "Bip01 R Foot" or "Bip01_R_Foot" or "Bip02 R Foot" or "Bip01 Foot.R" or "Foot.R" or "R_Foot" ||
                    name.StartsWith("Foot.R_", StringComparison.Ordinal)) rightFoot = bone;
                if (leftFoot && rightFoot) break;
            }
            return (leftFoot, rightFoot);
        }

        internal static Transform FindToe(Transform ankle)
        {
            if (!ankle) return null;
            foreach (Transform child in ankle)
                if (child.name.Contains("Toe", StringComparison.Ordinal)) return child;
            return null;
        }

        internal static GroundLegPose Bind(Transform root, IEnumerable<Transform> bones)
        {
            var (leftFoot, rightFoot) = FindFeet(bones);
            // Some NPC rigs parent both thighs under Spine instead of Pelvis.
            // Walk up from the ankles and require a shared two-bone chain.
            var left = Leg.Bind(leftFoot, out var hips);
            var right = Leg.Bind(rightFoot, out var otherHips);
            if (!root || left == null || right == null || !hips || hips != otherHips) return null;
            var pelvis = hips.name is "Bip01 Spine" or "Bip02 Spine" ? hips.parent : hips;
            return pelvis && pelvis != root && pelvis.IsChildOf(root) ? new GroundLegPose(root, pelvis, left, right) : null;
        }

        // A hovering idle may use a walking rig with a ground-level Footsteps
        // helper. Check the actual animated toes before applying any correction.
        internal bool HasGroundSupport
        {
            get
            {
                if (!root || !pelvis || !left.IsBound || !right.IsBound) return false;
                float origin = root.position.y;
                float height = pelvis.position.y - origin;
                return height > 0 && (left.AtGround(origin, height) || right.AtGround(origin, height));
            }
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
            if (applied || !root || !pelvis || !left.IsBound || !right.IsBound) return;
            if (!adapt)
            {
                // The next uphill or downhill stride may start on a different surface.
                left.ResetSupport();
                right.ResetSupport();
                shift = 0;
                if (heel <= 0) return;
            }
            originalPelvis = pelvis.localPosition;
            left.Capture();
            right.Capture();
            applied = true;
            float height = Mathf.Max(.2f, (pelvis.position.y - root.position.y) * 2);
            // Only the rendered skeleton moves. Preserve authored lift during
            // strides instead of pinning the swing foot to the ground.
            float limit = height * .25f;
            if (adapt)
            {
                float blend = 1 - Mathf.Exp(-18 * delta);
                hits ??= new WorldCastBuffer();
                left.Probe(root, hits, limit, blend);
                right.Probe(root, hits, limit, blend);
                float desired = Mathf.Lerp(Mathf.Min(left.Offset, right.Offset), Mathf.Max(left.Offset, right.Offset), .2f);
                shift = Mathf.Lerp(shift, desired, blend);
            }
            pelvis.position += Vector3.up * Mathf.Clamp(shift + heel, -limit, limit);
            left.Solve(root.forward, -root.right, heel);
            right.Solve(root.forward, root.right, heel);
        }

        sealed class Leg
        {
            readonly Transform thigh, calf, ankle, toe;
            Quaternion hipRotation, calfRotation, ankleRotation, footWorld;
            Vector3 footPosition, footWorldPosition, normal = Vector3.up;
            internal float Offset { get; private set; }
            internal bool IsBound => thigh && calf && ankle;

            Leg(Transform thigh, Transform calf, Transform ankle)
            {
                this.thigh = thigh;
                this.calf = calf;
                this.ankle = ankle;
                toe = FindToe(ankle);
            }

            internal static Leg Bind(Transform ankle, out Transform hips)
            {
                var calf = ankle ? ankle.parent : null;
                var thigh = calf ? calf.parent : null;
                hips = thigh ? thigh.parent : null;
                if (!hips) return null;
                string lower = calf.name;
                if (!lower.Contains("Calf", StringComparison.Ordinal) && !lower.EndsWith("LegLower", StringComparison.Ordinal)) return null;
                return new Leg(thigh, calf, ankle);
            }

            // Rigs without toe joints include Numbuh Two (up to 27.1% of
            // hip height at idle) and Big Chill (hovering above 28%).
            internal bool AtGround(float origin, float height) => toe
                ? toe.position.y - origin <= height * .1f
                : ankle.position.y - origin <= height * .28f;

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
                if (!IsBound) return;
                thigh.localRotation = hipRotation;
                calf.localRotation = calfRotation;
                ankle.SetLocalPositionAndRotation(footPosition, ankleRotation);
            }

            internal void ResetSupport()
            {
                normal = Vector3.up;
                Offset = 0;
            }

            internal void Probe(Transform root, WorldCastBuffer hits, float limit, float blend)
            {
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

            internal void Solve(Vector3 forward, Vector3 outward, float heel)
            {
                if (heel > 0) ankle.position -= Vector3.up * heel;
                var target = footWorldPosition + Vector3.up * Offset;
                var hip = thigh.position;
                Vector3 upper = calf.position - hip, lower = ankle.position - calf.position;
                float a = upper.magnitude, b = lower.magnitude;
                if (a < .01f || b < .01f) return;
                // Keep the outside edge of each foot from rolling away from the
                // stance. Let the knee bend towards that side of the slope instead.
                float roll = Mathf.Max(0, Vector3.Dot(normal, outward));
                var sole = (normal - outward * roll).normalized;
                if ((ankle.position - target).sqrMagnitude > .000001f || roll > .001f)
                {
                    Vector3 axis = (target - hip).normalized;
                    var bend = Vector3.ProjectOnPlane(calf.position - hip, ankle.position - hip);
                    if (bend.sqrMagnitude < a * a * .0004f) bend = forward;
                    bend = Vector3.ProjectOnPlane(bend.normalized + outward * roll, axis).normalized;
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
                    Quaternion.FromToRotation(Vector3.up, sole) * footWorld, 25);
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
