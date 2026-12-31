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
        NetworkEntityView carrier;
        Transform support;
        Collider supportSurface;
        Matrix4x4 supportMatrix;
        Vector3 passengerLocal;
        public int SliderId => carrier && carrier.gameObject.activeInHierarchy &&
            carrier.Entity.Kind == WorldEntityKind.Transportation ? carrier.Entity.Id : 0;
        public Vector3 SliderLocalPosition => SliderId != 0 ? carrier.transform.InverseTransformPoint(Player.position) : Vector3.zero;

        void CarrySlider()
        {
            if (!support)
            {
                if (carrier) LeaveSlider();
                return;
            }
            if (!supportSurface || !supportSurface.enabled || !supportSurface.gameObject.activeInHierarchy ||
                carrier && carrier.Entity.Hidden || Riding || Jumping || Ziplining)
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
                if (carrier)
                    NativePlayerMotor.Teleport(motor, destination);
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
                Moved?.Invoke(Player.position, Player.eulerAngles.y);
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
            if (PersonalVehicleMounted)
                vehicleMotion.ConsiderWall(motor, hit.collider, hit.point, hit.normal, vehicleProfile.Get(MotionField.CanJump, 1) > 0);
            if (jumpPadPower == 0) jumpPadPower = jumpPadContact.Consume(hit.collider);
            if (vertical > 0 || hit.normal.y < Mathf.Cos(motor.slopeLimit * Mathf.Deg2Rad)) return;
            AttachSupport(hit.collider);
        }

        internal void AttachSupport(Collider surface)
        {
            if (!surface || surface.isTrigger || surface == supportSurface) return;
            var platform = surface.GetComponentInParent<NetworkEntityView>();
            // Cars and trucks are NPCs with a solid mesh under the animated
            // chassis. Keep that local anchor without sending a bus ID for an NPC.
            bool chassis = platform && platform.IsNpc && !platform.Entity.Hidden && surface is MeshCollider;
            if (!chassis && platform?.Entity?.Kind != WorldEntityKind.Transportation) platform = null;
            var next = chassis ? surface.transform : platform ? platform.transform :
                surface.GetComponentInParent<MovingWorldPlatform>()?.transform;
            if (!next) return;
            supportSurface = surface;
            if (next != support)
            {
                carrier = platform;
                support = next;
                passengerLocal = next.InverseTransformPoint(Player.position);
                supportMatrix = next.localToWorldMatrix;
            }
        }
        void LeaveSlider() { carrier = null; support = null; supportSurface = null; }
    }
}
