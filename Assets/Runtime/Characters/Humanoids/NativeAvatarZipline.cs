using System.Collections;
using UnityEngine;

namespace FFOne.Content
{
    public sealed partial class NativeAvatarPreview
    {
        const string ZiplineModel = "characters/player/traversal/pistol_trolley/pistol_trolley";
        const string Spine = "/Bip01/Bip01 NonAccum/Bip01 Pelvis/Bip01 Spine/Bip01 Spine1/Bip01 Neck";
        const string LeftArm = "/Bip01 L Clavicle/Bip01 L UpperArm/Bip01 L Forearm/Bip01 L Hand";
        const string RightArm = "/Bip01 R Clavicle/Bip01 R UpperArm/Bip01 R Forearm/Bip01 R Hand";
        const string RightWeaponSocket = Spine + RightArm + "/Bip01 Rweapon01";
        const string LeftToe = "/Bip01/Bip01 NonAccum/Bip01 Pelvis/Bip01 L Thigh/Bip01 L Calf/Bip01 L Foot/Bip01 L Toe0";
        GameObject ziplineTrolley;
        NativeModelAssets.Request ziplineModel;
        Transform ziplineSocket;
        GameObject skywayMount;
        NativeModelAssets.Request skywayModel;
        bool skywayPresentation, ziplinePresentation, launcherPresentation;
        string RigRoot => actorGender == "male" ? "m" : "w";

        void StartTraversalPose(string clip)
        {
            CancelEmote();
            if (playerAnimation) playerAnimation.CancelUpperMotion();
            PlayLocomotion(clip, true);
        }

        // A ride can outlive a disabled avatar or its current rig. The requests and
        // their socket attachments belong only to the active rig.
        void ResumeTraversal()
        {
            if (!isActiveAndEnabled || !actor) return;
            if (skywayPresentation && skywayModel == null)
            {
                StartTraversalPose("mount1");
                skywayModel = NativeModelAssets.LoadAsync("characters/player/traversal/item_broom_01/item_broom_01");
                StartCoroutine(LoadSkywayMount(skywayModel));
            }
            if (ziplinePresentation && ziplineModel == null)
            {
                StartTraversalPose("ropedown");
                ziplineModel = NativeModelAssets.LoadAsync(ZiplineModel);
                StartCoroutine(LoadZiplineTrolley(ziplineModel));
            }
        }

        void ClearSkywayMount()
        {
            if (skywayMount) { skywayMount.SetActive(false); Release(skywayMount); }
            skywayMount = null;
            skywayModel?.Dispose();
            skywayModel = null;
        }

        internal void SetSkywayPresentation(bool active)
        {
            if (active == skywayPresentation) return;
            skywayPresentation = active;
            RefreshWeaponVisibility();
            if (active) ResumeTraversal();
            else
            {
                ClearSkywayMount();
                if (playerAnimation) playerAnimation.ResetLocomotion();
            }
        }

        IEnumerator LoadSkywayMount(NativeModelAssets.Request request)
        {
            yield return request;
            if (!this || !isActiveAndEnabled || request != skywayModel) yield break;
            const string path = "/Bip01/Bip01 NonAccum/Bip01 Pelvis/Bip01 Broomstick";
            if (request.asset is not GameObject prefab || !prefab || actorBones == null ||
                !actorBones.TryGetValue(RigRoot + path, out var socket) || !socket)
            {
                ClearSkywayMount();
                Debug.LogWarning("Missing Monkey Skyway mount or Broomstick socket.", this);
                yield break;
            }
            // The mount enters at unit world scale before inheriting the animated socket.
            skywayMount = Instantiate(prefab, socket.position, socket.rotation * Quaternion.Euler(90, 0, 0));
            skywayMount.name = "Monkey Skyway";
            skywayMount.transform.SetParent(socket, true);
            foreach (var node in skywayMount.GetComponentsInChildren<Transform>(true)) node.gameObject.layer = gameObject.layer;
            foreach (var animation in skywayMount.GetComponentsInChildren<Animation>(true))
                if (animation["nif-default"] != null)
                {
                    animation["nif-default"].wrapMode = WrapMode.Loop;
                    animation.Play("nif-default");
                }
        }

        internal void SetLauncherPresentation(bool active)
        {
            if (launcherPresentation == active) return;
            launcherPresentation = active;
            RefreshWeaponVisibility();
            if (active) StartTraversalPose("luncher");
            else if (playerAnimation) playerAnimation.ResetLocomotion();
        }

        internal void SetZiplinePresentation(bool active)
        {
            if (active == ziplinePresentation) return;
            ziplinePresentation = active;
            RefreshWeaponVisibility();
            if (active) ResumeTraversal();
            else
            {
                ClearZiplineTrolley();
                if (playerAnimation) playerAnimation.ResetLocomotion();
            }
        }

        IEnumerator LoadZiplineTrolley(NativeModelAssets.Request request)
        {
            yield return request;
            if (!this || !isActiveAndEnabled || request != ziplineModel) yield break;
            if (request.asset is not GameObject prefab || !prefab || actorBones == null ||
                !actorBones.TryGetValue(RigRoot + RightWeaponSocket, out ziplineSocket) || !ziplineSocket)
            {
                ClearZiplineTrolley();
                Debug.LogWarning("Missing published zipline trolley or attachment socket.", this);
                yield break;
            }
            ziplineTrolley = Instantiate(prefab, ziplineSocket, false);
            ziplineTrolley.name = "Zipline trolley";
            ziplineTrolley.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.Euler(90, 0, 0));
            ziplineTrolley.transform.localScale = Vector3.one;
            foreach (var node in ziplineTrolley.GetComponentsInChildren<Transform>(true)) node.gameObject.layer = gameObject.layer;
            FinishZiplinePose();
        }

        internal float ZiplineHangHeight(float fallback)
        {
            if (actorBones != null && actorBones.TryGetValue(RigRoot + Spine + LeftArm, out var hand) &&
                actorBones.TryGetValue(RigRoot + LeftToe, out var toe))
            {
                float height = hand.position.y - toe.position.y;
                if (float.IsFinite(height) && height > 0) return height;
            }
            return fallback;
        }

        void FinishZiplinePose()
        {
            if (ziplineSocket) ziplineSocket.localScale = Vector3.one;
        }

        void ClearZiplineTrolley()
        {
            if (ziplineTrolley) { ziplineTrolley.SetActive(false); Release(ziplineTrolley); }
            ziplineTrolley = null;
            ziplineSocket = null;
            ziplineModel?.Dispose();
            ziplineModel = null;
        }
    }
}
