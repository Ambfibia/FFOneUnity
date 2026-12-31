using System;
using System.Collections.Generic;
using UnityEngine;

namespace FFOne.Content
{
    public sealed partial class NativeAvatarPreview
    {
        sealed class HairPose
        {
            readonly List<Strand> strands = new();
            readonly Transform head;
            readonly Vector3 forward;

            internal HairPose(Transform head, Vector3 forward)
            {
                this.head = head;
                this.forward = forward;
                foreach (Transform root in head)
                {
                    if (!IsHair(root)) continue;
                    AddChain(root);
                }
            }

            static bool IsHair(Transform joint) =>
                joint.name.StartsWith("Bip01 Ponytail", StringComparison.Ordinal) ||
                joint.name.StartsWith("Twinhair[", StringComparison.Ordinal);

            void AddChain(Transform joint)
            {
                foreach (Transform child in joint)
                {
                    if (!IsHair(child)) continue;
                    strands.Add(new Strand(joint, child.localPosition));
                    AddChain(child);
                    return;
                }
                // Twin tails end on opposite local Z axes. Continue the previous link
                // instead of assuming a fixed bone axis or using the mesh helper.
                Vector3 end = joint.InverseTransformVector(joint.position - joint.parent.position);
                strands.Add(new Strand(joint, end));
            }

            internal void Bind(GameObject hair)
            {
                foreach (var strand in strands) strand.bound = false;
                if (!hair) return;
                foreach (var skin in hair.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    foreach (var joint in skin.bones)
                        foreach (var strand in strands)
                            if (joint == strand.joint) strand.bound = true;
            }

            internal void Reset()
            {
                foreach (var strand in strands) strand.initialized = false;
            }

            internal void Tick(float delta)
            {
                Vector3 gaze = head.TransformDirection(forward);
                foreach (var strand in strands)
                    if (strand.bound) strand.Step(gaze, delta);
            }

            sealed class Strand
            {
                internal readonly Transform joint;
                internal bool bound, initialized;
                readonly Vector3 bindPosition, localTip;
                readonly Quaternion bindRotation;
                Vector3 lastRoot, tip, velocity;

                internal Strand(Transform joint, Vector3 localTip)
                {
                    this.joint = joint;
                    this.localTip = localTip;
                    bindPosition = joint.localPosition;
                    bindRotation = joint.localRotation;
                }

                internal void Step(Vector3 gaze, float delta)
                {
                    // Discard the clip's canned swing. The head and preceding joint
                    // carry the rest direction, while the tip has world-space inertia.
                    joint.SetLocalPositionAndRotation(bindPosition, bindRotation);
                    Vector3 origin = joint.position;
                    Vector3 rest = joint.TransformVector(localTip);
                    float length = rest.magnitude;
                    if (length < .0001f) return;
                    if (!initialized || delta > .1f || (origin - lastRoot).sqrMagnitude > 1)
                    {
                        initialized = true;
                        tip = origin + rest;
                        lastRoot = origin;
                        velocity = Vector3.zero;
                        return;
                    }

                    int steps = Mathf.CeilToInt(delta * 120);
                    float dt = steps > 0 ? delta / steps : 0;
                    for (int i = 1; i <= steps; i++)
                    {
                        var anchor = Vector3.Lerp(lastRoot, origin, (float)i / steps);
                        var force = (anchor + rest - tip) * 340f + Vector3.down * 5;
                        velocity = (velocity + force * dt) * Mathf.Exp(-13f * dt);
                        var offset = tip + velocity * dt - anchor;
                        // Keep the lock behind its attachment, away from the face.
                        offset -= gaze * Mathf.Max(0, Vector3.Dot(offset, gaze));
                        var swing = Vector3.RotateTowards(rest, offset, .65f, 0).normalized;
                        var next = anchor + swing * length;
                        velocity = Vector3.ClampMagnitude((next - tip) / dt, 24);
                        tip = next;
                    }
                    lastRoot = origin;
                    joint.rotation = Quaternion.FromToRotation(rest, tip - origin) * joint.rotation;
                }
            }
        }
    }
}
