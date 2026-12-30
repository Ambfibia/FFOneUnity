using System;
using System.Collections;
using System.Linq;
using FFOne.Content;
using FFOne.Network;
using UnityEngine;

namespace FFOne.World
{
    public sealed partial class NetworkWorldEntities
    {
        IEnumerator LoadSlider((WorldEntityKind, int) key, NetworkEntityView view)
        {
            view.LoadingModel = true;
            var request = NativeModelAssets.LoadAsync(ProtocolSlider.Model); requests[key] = request;
            yield return request;
            if (!views.TryGetValue(key, out var current) || current != view) yield break;
            view.LoadingModel = false;
            if (!(request.asset is GameObject prefab)) { ContentFailure("Slider model cannot load."); yield break; }
            var model = Instantiate(prefab, view.transform, false);
            view.LegacyAnimation = model.GetComponentInChildren<Animation>(); view.Animate("stand1");
            var node = model.GetComponentsInChildren<Transform>(true).SingleOrDefault(t => t.name == "collision");
            if (!node) { ContentFailure("Slider source collision node is missing."); yield break; }
            // The editable vehicle prefab owns its standard Unity colliders,
            // including their embedded mesh. No separate collision GLB is loaded.
            var colliders = node.GetComponentsInChildren<MeshCollider>(true);
            if (colliders.Length == 0 || colliders.Any(c => !c.sharedMesh || !c.enabled || c.isTrigger || c.convex))
            { ContentFailure("Slider native Unity collision is missing or invalid."); yield break; }
            // Network interest begins at a cell boundary. Fade only the visuals so the deck
            // can support a passenger immediately, even when loading into a moving bus.
            view.FadeModel(true);
        }
    }

    public sealed partial class NetworkWorldController
    {
        NetworkEntityView slider;
        Transform support;
        Collider supportSurface;
        Matrix4x4 supportMatrix;
        Vector3 passengerLocal;
        public int SliderId => slider && slider.gameObject.activeInHierarchy ? slider.Entity.Id : 0;
        public Vector3 SliderLocalPosition => SliderId != 0 ? slider.transform.InverseTransformPoint(Player.position) : Vector3.zero;

        void CarrySlider()
        {
            if (!support) return;
            if (!supportSurface || !supportSurface.enabled || !supportSurface.gameObject.activeInHierarchy ||
                Riding || Jumping || Ziplining)
            { LeaveSlider(); return; }
            var currentMatrix = support.localToWorldMatrix;
            if (currentMatrix == supportMatrix) return;
            // Rebuilding this anchor after every physics sweep accumulates drift.
            var destination = currentMatrix.MultiplyPoint3x4(passengerLocal);
            var delta = destination - Player.position;
            supportMatrix = currentMatrix;
            if (delta.sqrMagnitude > 0)
            {
                var before = Player.position;
                // NetworkWorldEntities syncs vehicle colliders. Animated world
                // platforms also move in Update, before the next physics step.
                if (slider) NativePlayerMotor.Teleport(motor, destination);
                else
                {
                    Physics.SyncTransforms();
                    motor.Move(delta);
                    // A wall may push the rider off a passing platform.
                    if ((Player.position - destination).sqrMagnitude > motor.skinWidth * motor.skinWidth)
                        UpdatePassengerFooting();
                }
                if (RevertUncoveredStep(before)) { LeaveSlider(); return; }
                Stream.Anchor = Player.position;
                Moved?.Invoke(Player.position, yaw);
            }
        }
        void UpdatePassengerFooting()
        {
            // The centre ray misses a lip that still supports the capsule.
            if (NativePlayerMotor.ProbeGround(motor, motor.skinWidth + .08f, out var hit))
            {
                if (!hit.collider.transform.IsChildOf(support))
                {
                    LeaveSlider();
                    return;
                }
                supportSurface = hit.collider;
            }
            else
            {
                var ray = new Ray(Player.position + Vector3.up * .4f, Vector3.down);
                if (!supportSurface || !supportSurface.Raycast(ray, out hit, .9f) || hit.normal.y < .5f)
                {
                    LeaveSlider();
                    return;
                }
            }
            passengerLocal = support.InverseTransformPoint(Player.position);
        }

        internal void SliderContact(ControllerColliderHit hit)
        {
            if (jumpPadPower == 0) jumpPadPower = jumpPadContact.Consume(hit.collider);
            if (hit.normal.y < .5f) return;
            AttachSupport(hit.collider);
        }

        internal void AttachSupport(Collider surface)
        {
            var platform = surface.GetComponentInParent<NetworkEntityView>();
            if (platform?.Entity?.Kind != WorldEntityKind.Transportation) platform = null;
            var next = platform ? platform.transform : surface.GetComponentInParent<MovingWorldPlatform>()?.transform;
            if (!next) return;
            supportSurface = surface;
            if (next != support)
            {
                slider = platform;
                support = next;
                passengerLocal = next.InverseTransformPoint(Player.position);
                supportMatrix = next.localToWorldMatrix;
            }
        }
        void LeaveSlider() { slider = null; support = null; supportSurface = null; }
    }
}
