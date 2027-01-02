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
            Vector3 lastPosition;
            Quaternion lastRotation;
            Vector2 previousLook;
            float stillTime;
            bool singleSideTail;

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
                singleSideTail = false;
                foreach (var strand in strands) strand.bound = false;
                if (!hair) return;
                foreach (var skin in hair.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    foreach (var joint in skin.bones)
                        foreach (var strand in strands)
                            if (joint == strand.joint) strand.bound = true;
                // Side Pony and Cord Tails share the same rig. Only one side
                // of that rig is actually weighted on Side Pony.
                int sideRoots = 0;
                foreach (var strand in strands)
                    if (strand.bound && strand.joint.parent == head && strand.joint.name.StartsWith("Twinhair[", StringComparison.Ordinal))
                        sideRoots++;
                singleSideTail = sideRoots == 1;
            }

            internal void Reset()
            {
                stillTime = 0;
                foreach (var strand in strands) strand.initialized = false;
            }

            internal void Tick(float delta, Transform avatar, bool standing, Vector2 look)
            {
                // Idle breathing and foot stabilization move the head even at rest.
                // Settle into the authored hair shape, but keep inertia on moving platforms.
                bool still = standing && (avatar.position - lastPosition).sqrMagnitude < .000001f &&
                    Quaternion.Angle(avatar.rotation, lastRotation) < .1f &&
                    (look - previousLook).sqrMagnitude <= 9f * delta * delta;
                previousLook = look;
                stillTime = still ? Mathf.Min(.3f, stillTime + delta) : 0;
                lastPosition = avatar.position;
                lastRotation = avatar.rotation;
                float settled = Mathf.SmoothStep(0, 1, stillTime / .3f);
                Vector3 gaze = head.TransformDirection(forward);
                Vector3 wind = standing ? World.WorldWind.Velocity : Vector3.zero;
                foreach (var strand in strands)
                    if (strand.bound) strand.Step(gaze, delta, settled, wind, singleSideTail);
            }

            sealed class Strand
            {
                internal readonly Transform joint;
                internal bool bound, initialized;
                readonly Vector3 bindPosition, localTip;
                readonly Quaternion bindRotation;
                Vector3 lastRoot, tipOffset, velocity;

                internal Strand(Transform joint, Vector3 localTip)
                {
                    this.joint = joint;
                    this.localTip = localTip;
                    bindPosition = joint.localPosition;
                    bindRotation = joint.localRotation;
                }

                internal void Step(Vector3 gaze, float delta, float settled, Vector3 wind, bool singleSideTail)
                {
                    // Discard the clip's canned swing. The head and preceding joint
                    // carry the rest direction, while the tip has world-space inertia.
                    joint.SetLocalPositionAndRotation(bindPosition, bindRotation);
                    Vector3 origin = joint.position;
                    Vector3 rest = joint.TransformVector(localTip);
                    float length = rest.magnitude;
                    if (length < .0001f) return;
                    // Bias the rest pose instead of waking the spring on every
                    // idle frame. Wind transitions and gusts move the tail smoothly.
                    if (wind.sqrMagnitude > .0001f)
                    {
                        var blown = rest + wind * (.09f * length);
                        // Let the side tail follow every wind heading at rest.
                        // Keep the face guard for inertial swing while moving.
                        float guard = singleSideTail ? 1 - settled : 1;
                        blown -= gaze * (Mathf.Max(0, Vector3.Dot(blown, gaze)) * guard);
                        var target = Vector3.RotateTowards(rest, blown, .65f, 0).normalized * length;
                        joint.rotation = Quaternion.FromToRotation(rest, target) * joint.rotation;
                        rest = target;
                    }
                    Vector3 travel = origin - lastRoot;
                    lastRoot = origin;
                    if (!initialized || settled >= 1 || delta > .1f || travel.sqrMagnitude > 1)
                    {
                        initialized = true;
                        tipOffset = rest;
                        velocity = Vector3.zero;
                        return;
                    }

                    // Integrate relative to the joint. Quantizing the tip at world coordinates
                    // several kilometres from zero feeds rounding noise back into the spring.
                    int steps = Mathf.Max(1, Mathf.CeilToInt(delta * 120));
                    float dt = delta / steps;
                    Vector3 motion = travel / steps;
                    for (int i = 0; i < steps && dt > 0; i++)
                    {
                        var previous = tipOffset - motion;
                        var force = (rest - previous) * 340f + Vector3.down * 5;
                        velocity = (velocity + force * dt) * Mathf.Exp(-13f * dt);
                        var offset = previous + velocity * dt;
                        // Keep the lock behind its attachment, away from the face.
                        offset -= gaze * Mathf.Max(0, Vector3.Dot(offset, gaze));
                        var swing = Vector3.RotateTowards(rest, offset, .65f, 0).normalized;
                        tipOffset = swing * length;
                        velocity = Vector3.ClampMagnitude((tipOffset - previous) / dt, 24);
                    }
                    var correction = Quaternion.FromToRotation(rest, tipOffset);
                    joint.rotation = Quaternion.Slerp(correction, Quaternion.identity, settled) * joint.rotation;
                }
            }
        }
    }
}
