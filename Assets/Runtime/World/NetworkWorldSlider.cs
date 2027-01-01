using System;
using System.Collections;
using System.Collections.Generic;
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
        readonly List<Collider> carrierColliders = new();
        readonly List<Collider> ignoredForCarry = new();
        Matrix4x4 supportMatrix;
        Vector3? passengerLocal;
        public int SliderId => carrier && carrier.gameObject.activeInHierarchy &&
            carrier.Entity.Kind == WorldEntityKind.Transportation ? carrier.Entity.Id : 0;
        public Vector3 SliderLocalPosition => SliderId != 0 ? carrier.transform.InverseTransformPoint(Player.position) : Vector3.zero;

        void CarrySlider()
        {
            if (ReferenceEquals(support, null)) return;
            if (!support || !supportSurface || !supportSurface.enabled || !supportSurface.gameObject.activeInHierarchy ||
                carrier && carrier.Entity.Hidden || Riding || Jumping || Ziplining)
            {
                LeaveSlider();
                Moved?.Invoke(Player.position, Player.eulerAngles.y);
                return;
            }
            var currentMatrix = support.localToWorldMatrix;
            if (currentMatrix == supportMatrix) return;
            // OnControllerColliderHit runs before Move commits the landing pose.
            // Use the previous deck transform and the settled feet just once.
            passengerLocal ??= supportMatrix.inverse.MultiplyPoint3x4(Player.position);
            var destination = currentMatrix.MultiplyPoint3x4(passengerLocal.Value);
            var delta = destination - Player.position;
            supportMatrix = currentMatrix;
            if (delta.sqrMagnitude == 0) return;

            var before = Player.position;
            // A server correction can move the vehicle across a cell in one
            // frame. Don't follow it into a scene without collision geometry.
            if (WorldTileReference.Grid(before) != WorldTileReference.Grid(destination) && !Stream.CanMoveTo(destination))
            {
                LeaveSlider();
                Moved?.Invoke(before, Player.eulerAngles.y);
                return;
            }
            var flags = MovePassenger(delta);
            if (RevertUncoveredStep(before))
                LeaveSlider();
            else if ((flags & CollisionFlags.Above) != 0 && destination.y - Player.position.y > motor.skinWidth)
                LeaveSlider();
            else if ((Player.position - destination).sqrMagnitude > motor.skinWidth * motor.skinWidth)
                UpdatePassengerFooting();

            Stream.Anchor = Player.position;
            Moved?.Invoke(Player.position, Player.eulerAngles.y);
        }

        CollisionFlags MovePassenger(Vector3 delta)
        {
            // An animated chassis or world platform can move independently of
            // the actor transforms synchronized by NetworkWorldEntities.
            if (!carrier || carrier.IsNpc) Physics.SyncTransforms();
            if (!carrier) return motor.Move(delta);

            // NetworkWorldEntities has already placed the vehicle at the end of
            // the step. Sweep through its own geometry, then restore the deck
            // before probing the footing or applying the player's walking input.
            try
            {
                foreach (var part in carrierColliders)
                {
                    if (!part || !part.enabled || part.isTrigger || !part.gameObject.activeInHierarchy ||
                        Physics.GetIgnoreCollision(motor, part)) continue;
                    Physics.IgnoreCollision(motor, part);
                    ignoredForCarry.Add(part);
                }
                return motor.Move(delta);
            }
            finally
            {
                foreach (var part in ignoredForCarry)
                    if (part && motor) Physics.IgnoreCollision(motor, part, false);
                ignoredForCarry.Clear();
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
                carrierColliders.Clear();
                if (carrier) carrier.GetComponentsInChildren(true, carrierColliders);
                support = next;
                passengerLocal = null;
                supportMatrix = next.localToWorldMatrix;
            }
        }
        void LeaveSlider()
        {
            carrierColliders.Clear();
            carrier = null;
            support = null;
            supportSurface = null;
        }
    }
}
