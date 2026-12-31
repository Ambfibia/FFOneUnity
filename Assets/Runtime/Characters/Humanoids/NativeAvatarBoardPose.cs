using UnityEngine;

namespace FFOne.Content
{
    public sealed partial class NativeAvatarPreview
    {
        // The board socket is under the right ankle. Work from both animated feet
        // before rotating either leg, otherwise tilting the deck also moves its target.
        sealed class BoardPose
        {
            sealed class Leg
            {
                readonly Transform thigh, calf, foot, toe;
                Quaternion hipRotation, kneeRotation, ankleRotation, targetRotation;
                Vector3 target, pole;
                float upper, lower;

                internal Leg(Transform toe)
                {
                    this.toe = toe;
                    foot = toe.parent;
                    calf = foot.parent;
                    thigh = calf.parent;
                }

                internal float Prepare(Vector3 center, Quaternion tilt)
                {
                    hipRotation = thigh.localRotation;
                    kneeRotation = calf.localRotation;
                    ankleRotation = foot.localRotation;
                    target = center + tilt * (foot.position - center);
                    targetRotation = tilt * foot.rotation;

                    var hip = thigh.position;
                    var knee = calf.position;
                    upper = Vector3.Distance(hip, knee);
                    lower = Vector3.Distance(knee, foot.position);
                    pole = Vector3.ProjectOnPlane(knee - hip, foot.position - hip);
                    // Retain a little flex as the downhill leg approaches full extension.
                    float reach = (upper + lower) * .998f;
                    var offset = hip - target;
                    float horizontal = offset.x * offset.x + offset.z * offset.z;
                    return offset.y - Mathf.Sqrt(Mathf.Max(0, reach * reach - horizontal));
                }

                internal void Solve()
                {
                    var hip = thigh.position;
                    var axis = target - hip;
                    if (axis.sqrMagnitude < .000001f || upper < .001f || lower < .001f) return;
                    float distance = Mathf.Clamp(axis.magnitude, Mathf.Abs(upper - lower) + .0001f, upper + lower);
                    axis.Normalize();
                    var bend = Vector3.ProjectOnPlane(pole, axis);
                    if (bend.sqrMagnitude < .000001f) bend = Vector3.ProjectOnPlane(toe.position - foot.position, axis);
                    float along = (upper * upper - lower * lower + distance * distance) / (2 * distance);
                    float across = Mathf.Sqrt(Mathf.Max(0, upper * upper - along * along));
                    var knee = hip + axis * along + bend.normalized * across;
                    thigh.rotation = Quaternion.FromToRotation(calf.position - hip, knee - hip) * thigh.rotation;
                    calf.rotation = Quaternion.FromToRotation(foot.position - calf.position, target - calf.position) * calf.rotation;
                    foot.rotation = targetRotation;
                }

                internal void Restore()
                {
                    thigh.localRotation = hipRotation;
                    calf.localRotation = kneeRotation;
                    foot.localRotation = ankleRotation;
                }
            }

            readonly Transform pelvis, leftAnkle, rightAnkle;
            readonly Leg left, right;
            Vector3 hips;
            bool applied;

            internal BoardPose(Transform leftToe, Transform rightToe)
            {
                leftAnkle = leftToe.parent;
                rightAnkle = rightToe.parent;
                pelvis = leftAnkle.parent.parent.parent;
                left = new Leg(leftToe);
                right = new Leg(rightToe);
            }

            internal void Fit(float deckHeight, Quaternion tilt)
            {
                if (!pelvis || tilt == Quaternion.identity) return;
                var center = (leftAnkle.position + rightAnkle.position) * .5f;
                center.y = deckHeight;
                hips = pelvis.localPosition;
                float drop = Mathf.Max(left.Prepare(center, tilt), right.Prepare(center, tilt));
                pelvis.position += Vector3.down * Mathf.Clamp(drop, 0, .25f);
                left.Solve();
                right.Solve();
                applied = true;
            }

            internal void Restore()
            {
                if (!applied || !pelvis) return;
                pelvis.localPosition = hips;
                left.Restore();
                right.Restore();
                applied = false;
            }
        }
    }
}
