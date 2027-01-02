using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace FFOne.Content
{
    public sealed partial class NativeAvatarPreview
    {
        // Emote clips hold the skirt helpers at their bind rotations while moving both thighs.
        // Tilt each outward-facing panel only as far as the nearer knee pushes toward it.
        sealed class SkirtPose
        {
            bool usesPanels;
            SkinnedMeshRenderer fabric, legs;
            GeneratedRenderResources resources;
            Mesh fabricBake, legBake;
            const string ProjectionKeyword = "FFONE_SKIRT_PROJECTION";
            Material[] legMaterials;
            GraphicsBuffer clothBuffer;
            int[] clothIndices;
            Vector2[] clothUv;
            Vector4[] clothUpload;
            readonly List<Vector3> fabricPoints = new(), legPoints = new();
            readonly Transform pelvis, leftThigh, rightThigh, leftCalf, rightCalf;
            readonly Vector3 down, leftRest, rightRest;
            readonly (Transform bone, Quaternion rotation, Vector3 position, Vector3 outward, int side)[] panels;
            readonly (Vector3 position, Quaternion rotation)[] precedingPose;

            SkirtPose(Transform pelvis, Transform leftThigh, Transform rightThigh, Transform leftCalf,
                Transform rightCalf, Transform[] helpers)
            {
                this.pelvis = pelvis;
                this.leftThigh = leftThigh;
                this.rightThigh = rightThigh;
                this.leftCalf = leftCalf;
                this.rightCalf = rightCalf;
                leftRest = Direction(leftThigh, leftCalf);
                rightRest = Direction(rightThigh, rightCalf);
                down = (leftRest + rightRest).normalized;
                precedingPose = new (Vector3, Quaternion)[helpers.Length];
                panels = helpers.Select(bone => {
                    var radial = Vector3.ProjectOnPlane(bone.localPosition, down).normalized;
                    int side = bone.name.EndsWith("left", StringComparison.Ordinal) || bone.name.EndsWith("[L]", StringComparison.Ordinal) ? -1 :
                        bone.name.EndsWith("right", StringComparison.Ordinal) || bone.name.EndsWith("[R]", StringComparison.Ordinal) ? 1 : 0;
                    return (bone, bone.localRotation, bone.localPosition, radial, side);
                }).ToArray();
                CapturePose();
            }

            internal static SkirtPose FromRig(IReadOnlyDictionary<string, Transform> rig)
            {
                var pelvis = rig.Values.FirstOrDefault(b => b.name == "Bip01 Pelvis");
                if (!pelvis) return null;
                var helpers = pelvis.Cast<Transform>().Where(b => b.name.StartsWith("Bip01 Skirt ", StringComparison.Ordinal)).ToArray();
                if (helpers.Length == 0) return null;
                var leftThigh = pelvis.Find("Bip01 L Thigh");
                var rightThigh = pelvis.Find("Bip01 R Thigh");
                var leftCalf = leftThigh ? leftThigh.Find("Bip01 L Calf") : null;
                var rightCalf = rightThigh ? rightThigh.Find("Bip01 R Calf") : null;
                return leftCalf && rightCalf ? new SkirtPose(pelvis, leftThigh, rightThigh, leftCalf, rightCalf, helpers) : null;
            }

            internal void BindGarment(IEnumerable<GameObject> parts)
            {
                usesPanels = false;
                SkinnedMeshRenderer nextFabric = null;
                SkinnedMeshRenderer[] legSkins = null;
                bool HasPanels(SkinnedMeshRenderer skin) =>
                    skin.bones.Any(b => b && b.name.StartsWith("Bip01 Skirt ", StringComparison.Ordinal));
                foreach (var part in parts)
                {
                    var skins = part.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                    var panelSkin = skins.FirstOrDefault(HasPanels);
                    if (!panelSkin) continue;
                    // Coats and skirts share these bones. A coat's secondary skin
                    // may contain the hands, and some skirts include their own legs.
                    usesPanels = true;
                    // A second skirt layer can include stockings and calf bones.
                    // Only the separate leg skins can receive a projection.
                    legSkins = skins.Where(r => !HasPanels(r) && r.bones.Any(b => b == leftCalf || b == rightCalf)).ToArray();
                    if (legSkins.Length == 0) continue;
                    nextFabric = panelSkin;
                    break;
                }
                if (ReferenceEquals(fabric, nextFabric)) return;
                ClearProjection();
                fabric = nextFabric;
                legs = fabric ? legSkins[0] : null;
                legMaterials = fabric ? legSkins.Select(s => s.sharedMaterial).ToArray() : null;
                if (fabric && !resources)
                {
                    // Baked meshes are reused across garments. The projection buffer only
                    // lives while this rig is active, including in editor previews.
                    resources = GeneratedRenderResources.For(pelvis.gameObject);
                    resources.Disabled += ClearProjection;
                }
            }

            // Idle motions already pose the hem differently from the bind pose.
            // Capture before the emote samples its first frame, once per sequence.
            internal void CapturePose()
            {
                for (int i = 0; i < panels.Length; ++i)
                    precedingPose[i] = (panels[i].bone.localPosition, panels[i].bone.localRotation);
            }

            internal void Restore()
            {
                for (int i = 0; i < panels.Length; ++i)
                    if (panels[i].bone) panels[i].bone.SetLocalPositionAndRotation(precedingPose[i].position, precedingPose[i].rotation);
            }

            void Sample(SkinnedMeshRenderer source, Mesh bake, List<Vector3> points)
            {
                source.BakeMesh(bake);
                bake.GetVertices(points);
                var worldToPelvis = pelvis.worldToLocalMatrix * source.transform.localToWorldMatrix;
                for (int i = 0; i < points.Count; ++i) points[i] = worldToPelvis.MultiplyPoint3x4(points[i]);
            }

            internal void Dispose()
            {
                if (resources) resources.Disabled -= ClearProjection;
                ClearProjection();
            }

            Vector3 Direction(Transform hip, Transform knee) =>
                pelvis.InverseTransformDirection(knee.position - hip.position).normalized;

            void ClearProjection()
            {
                if (clothBuffer == null) return;
                foreach (var material in legMaterials)
                {
                    if (!material) continue;
                    material.DisableKeyword(ProjectionKeyword);
                    material.SetBuffer("_SkirtPanels", (GraphicsBuffer)null);
                    material.SetTexture("_SkirtTex", null);
                }
                clothBuffer.Dispose();
                clothBuffer = null;
                clothUpload = null;
                clothIndices = null;
                clothUv = null;
            }

            bool PrepareProjection()
            {
                var cloth = fabric.sharedMesh;
                var fabricMaterial = fabric.sharedMaterial;
                if (SystemInfo.graphicsShaderLevel < 45 || !cloth || !cloth.isReadable || !fabricMaterial ||
                    legMaterials.Any(m => !m || !m.HasProperty("_SkirtTint"))) return false;
                if (!cloth.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord0)) return false;

                // The main material also draws briefs and stockings. Only triangles
                // influenced by the skirt helpers are allowed to supply fabric UVs.
                var helpers = fabric.bones.Select(b => b && b.name.StartsWith("Bip01 Skirt ", StringComparison.Ordinal)).ToArray();
                var panel = cloth.boneWeights.Select(w =>
                    w.weight0 > 0 && helpers[w.boneIndex0] || w.weight1 > 0 && helpers[w.boneIndex1] ||
                    w.weight2 > 0 && helpers[w.boneIndex2] || w.weight3 > 0 && helpers[w.boneIndex3]).ToArray();
                if (panel.Length != cloth.vertexCount) return false;
                var indices = cloth.triangles;
                var selected = new List<int>();
                for (int i = 0; i < indices.Length; i += 3)
                {
                    int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                    if (!panel[a] && !panel[b] && !panel[c]) continue;
                    selected.Add(a);
                    selected.Add(b);
                    selected.Add(c);
                }
                if (selected.Count == 0) return false;
                clothIndices = selected.ToArray();
                clothUv = cloth.uv;
                clothUpload = new Vector4[clothIndices.Length / 3 * 4];
                clothBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, clothUpload.Length, 16);
                var source = fabricMaterial.GetColor("_Color");
                foreach (var material in legMaterials)
                {
                    material.SetTexture("_SkirtTex", fabricMaterial.GetTexture("_MainTex"));
                    material.SetBuffer("_SkirtPanels", clothBuffer);
                    var target = material.GetColor("_Color");
                    material.SetVector("_SkirtTint", new Vector4(source.r / Mathf.Max(.01f, target.r),
                        source.g / Mathf.Max(.01f, target.g), source.b / Mathf.Max(.01f, target.b), 1));
                    material.EnableKeyword(ProjectionKeyword);
                }
                return true;
            }

            internal void ProjectSkirt(bool enabled)
            {
                if (!enabled || !fabric || !legs || !resources || !resources.isActiveAndEnabled)
                {
                    ClearProjection();
                    return;
                }
                if (clothBuffer == null ? !PrepareProjection() : !legs.isVisible) return;
                if (!fabricBake) fabricBake = resources.Own(new Mesh());
                Sample(fabric, fabricBake, fabricPoints);
                var axis = (Direction(leftThigh, leftCalf) + Direction(rightThigh, rightCalf)).normalized;
                // In this frame Z runs down the skirt. A radial ray stays at the
                // same Z, so the shader can skip whole rows above or below it.
                var align = Quaternion.FromToRotation(axis, Vector3.forward);
                for (int i = 0; i < fabricPoints.Count; ++i) fabricPoints[i] = align * fabricPoints[i];
                int count = 0;
                float depth = 0;
                float radiusSquared = 0;
                for (int i = 0; i < clothIndices.Length; i += 3)
                {
                    int a = clothIndices[i], b = clothIndices[i + 1], c = clothIndices[i + 2];
                    var p = fabricPoints[a];
                    var q = fabricPoints[b];
                    var r = fabricPoints[c];
                    float bottom = Mathf.Max(p.z, Mathf.Max(q.z, r.z));
                    if (bottom <= 0) continue;
                    depth = Mathf.Max(depth, bottom);
                    radiusSquared = Mathf.Max(radiusSquared, ((Vector2)p).sqrMagnitude);
                    radiusSquared = Mathf.Max(radiusSquared, ((Vector2)q).sqrMagnitude);
                    radiusSquared = Mathf.Max(radiusSquared, ((Vector2)r).sqrMagnitude);
                    clothUpload[count++] = new Vector4(p.x, p.y, p.z, clothUv[a].x);
                    clothUpload[count++] = new Vector4(q.x, q.y, q.z, clothUv[a].y);
                    clothUpload[count++] = r;
                    clothUpload[count++] = new Vector4(clothUv[b].x, clothUv[b].y, clothUv[c].x, clothUv[c].y);
                }
                if (count > 0) clothBuffer.SetData(clothUpload, 0, 0, count);
                var worldToSkirt = Matrix4x4.Rotate(align) * pelvis.worldToLocalMatrix;
                // A bent shin can lie level with the hem but far outside the cloth.
                // Limit the projection to a shallow contact band in pelvis space.
                float contact = Vector3.Distance(leftThigh.localPosition, rightThigh.localPosition) * .3f;
                float radius = Mathf.Sqrt(radiusSquared) + contact;
                var range = new Vector4(count, depth, contact * contact, radius * radius);
                foreach (var material in legMaterials)
                {
                    material.SetMatrix("_WorldToSkirt", worldToSkirt);
                    material.SetVector("_SkirtRange", range);
                }
            }

            internal void FollowThighs()
            {
                if (!usesPanels) return;
                var left = Direction(leftThigh, leftCalf);
                var right = Direction(rightThigh, rightCalf);
                foreach (var panel in panels)
                {
                    float Tilt(Vector3 leg, Vector3 rest) =>
                        Mathf.Atan2(Vector3.Dot(leg, panel.outward), Vector3.Dot(leg, down)) -
                        Mathf.Atan2(Vector3.Dot(rest, panel.outward), Vector3.Dot(rest, down));
                    float leftTilt = Tilt(left, leftRest), rightTilt = Tilt(right, rightRest);
                    bool followLeft = panel.side < 0 || panel.side == 0 && leftTilt >= rightTilt;
                    var thigh = followLeft ? leftThigh : rightThigh;
                    float tilt = followLeft ? leftTilt : rightTilt;
                    var rotation = panel.side != 0
                        ? Quaternion.FromToRotation(followLeft ? leftRest : rightRest, followLeft ? left : right)
                        : Quaternion.AngleAxis(Mathf.Max(0, tilt * Mathf.Rad2Deg), Vector3.Cross(down, panel.outward));
                    // The helpers start at the waistband. Rotate about the anatomical hip.
                    var hip = thigh.localPosition;
                    panel.bone.SetLocalPositionAndRotation(hip + rotation * (panel.position - hip), rotation * panel.rotation);
                }
                if (!fabric || !legs || !resources || !resources.isActiveAndEnabled) return;
                if (!fabricBake) fabricBake = resources.Own(new Mesh());
                if (!legBake) legBake = resources.Own(new Mesh());
                Sample(fabric, fabricBake, fabricPoints);
                Sample(legs, legBake, legPoints);
                // In seated poses the shins cross the upright hem plane. Measuring
                // along the original down axis pulls the skirt all the way to the feet.
                var axis = (left + right).normalized;
                var bend = Quaternion.FromToRotation(down, axis);
                float bottom = 0;
                foreach (var point in fabricPoints)
                    bottom = Mathf.Max(bottom, Vector3.Dot(point, axis));
                float hipWidth = Vector3.Distance(leftThigh.localPosition, rightThigh.localPosition);
                foreach (var panel in panels)
                {
                    var outward = bend * panel.outward;
                    float clothRadius = 0, legRadius = 0;
                    foreach (var p in fabricPoints) clothRadius = Mathf.Max(clothRadius, Vector3.Dot(p, outward));
                    foreach (var p in legPoints)
                    {
                        float depth = Vector3.Dot(p, axis);
                        if (depth >= 0 && depth <= bottom) legRadius = Mathf.Max(legRadius, Vector3.Dot(p, outward));
                    }
                    if (legRadius > clothRadius)
                        panel.bone.localPosition += outward * Mathf.Min(legRadius - clothRadius + .008f, hipWidth * .25f);
                }
            }
        }
    }
}
