using FFOne.World;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace FFOne
{
    public static class NativePlayerMotor
    {
        static readonly WorldCastBuffer groundHits = new();
        // Retrobution 3.0 AvatarElement, converted from centimetres.
        public const float RunSpeed = 8;
        public const float JumpSpeed = 5.68f;
        public const float Gravity = 10;
        const float SlideSpeed = 2;
        const float GroundProbeLift = .1f;
        const float ContactTolerance = .005f;
        // The settings and item tables use centimetres. Physics uses metres.
        public const int MinWalkSpeed = 100, MaxWalkSpeed = 400, DefaultWalkSpeed = 200;
        public const int MinUphillPenalty = 0, MaxUphillPenalty = 2400, DefaultUphillPenalty = 720;
        public const int MinRollbackAcceleration = 10, MaxRollbackAcceleration = 2000, DefaultRollbackAcceleration = 500;
        internal const float WalkSpeed = DefaultWalkSpeed * .01f;

        internal static float ConfiguredWalkSpeed(JToken preferences) =>
            Mathf.Clamp((int?)preferences?["movement"]?["walk_speed"] ?? DefaultWalkSpeed, MinWalkSpeed, MaxWalkSpeed) * .01f;

        internal static float ConfiguredUphillPenalty(JToken preferences) =>
            Mathf.Clamp((int?)preferences?["movement"]?["uphill_penalty"] ?? DefaultUphillPenalty, MinUphillPenalty, MaxUphillPenalty) * .01f;

        internal static float ConfiguredRollbackAcceleration(JToken preferences) =>
            Mathf.Clamp((int?)preferences?["movement"]?["rollback_acceleration"] ?? DefaultRollbackAcceleration,
                MinRollbackAcceleration, MaxRollbackAcceleration) * .01f;

        public static float GroundSpeed(float forward, float runBlend = 1, float walkSpeed = WalkSpeed) =>
            Mathf.Lerp(walkSpeed, forward < 0 ? RunSpeed * .5f : RunSpeed, runBlend);

        // Sample before FaceMovement normalizes the direction. The speed ramp
        // straddles the point where the animator crossfades between the two gaits.
        internal static (bool walking, float runBlend) Gait(float side, float forward, bool alt)
        {
            float strength = Mathf.Sqrt(side * side + forward * forward);
            if (strength == 0) return (false, 1);
            if (alt) return (true, 0);
            return (strength < .6f, Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.42f, .78f, strength)));
        }

        // Network direction and the animator use avatar-local axes. Once the
        // avatar faces the input, even a camera-relative strafe is a forward run.
        internal static float FaceMovement(float yaw, ref float side, ref float forward)
        {
            if (side == 0 && forward == 0) return yaw;
            yaw += Mathf.Atan2(side, forward) * Mathf.Rad2Deg;
            side = 0;
            forward = 1;
            return yaw;
        }
        internal const float JumpCooldown = .5f;
        const float FallThreshold = -Gravity * .5f;

        internal struct JumpInput
        {
            const float PressBuffer = .12f;
            float readyAt, pressedUntil;
            bool hadSupport;

            internal void CancelPress() => pressedUntil = 0;

            internal bool TryLaunch(bool enabled, bool pressed, bool grounded, float vertical, float now)
            {
                // UpdateCollisionAndPlatforms only enters the jump state below
                // -g/2 when walking off a ledge. A launch consumes that support.
                hadSupport = grounded || hadSupport && vertical <= 0 && vertical >= FallThreshold;
                if (!enabled)
                {
                    CancelPress();
                    return false;
                }
                // Keep a single down edge across the landing sweep or the end
                // of the cooldown. Holding the button never queues a new jump.
                if (pressed) pressedUntil = now + PressBuffer;
                if (!hadSupport || now < readyAt || now >= pressedUntil) return false;
                this = default;
                readyAt = now + JumpCooldown;
                return true;
            }
        }

        // Water is an authored walkable mesh. Only the supporting surface counts,
        // so a platform or bridge above it cannot put the player in the water.
        internal enum Surface { Other, Terrain, Water, FusionMatter }

        internal static bool IsWater(Surface surface) => surface is Surface.Water or Surface.FusionMatter;

        internal static Surface Contact(CharacterController motor, World.WorldStreamer stream)
        {
            // Use the same footprint as grounding. At a bank or a bridge edge
            // the capsule can stand on a different surface than its centre ray.
            if (!stream || !ProbeGround(motor, .5f, out var support) || !stream.Owns(support.collider))
                return Surface.Other;
            if (support.collider is TerrainCollider) return Surface.Terrain;
            if (support.collider is not MeshCollider mesh) return Surface.Other;
            return mesh.gameObject.layer switch
            {
                SurfaceInfection.WaterLayer => Surface.Water,
                SurfaceInfection.FusionMatterLayer => Surface.FusionMatter,
                _ => Surface.Other
            };
        }

        internal static bool IsPoisoned(Surface surface, Vector3 point, WorldStreamer stream)
        {
            if (IsWater(surface)) return surface == Surface.FusionMatter;
            return stream && stream.SurfaceAt(point)?.TouchesInfectedGround(point) == true;
        }

        public static void Teleport(CharacterController motor, Vector3 position)
        {
            bool enabled = motor.enabled;
            motor.enabled = false; motor.transform.position = position; motor.enabled = enabled;
            // Disabling/re-enabling the capsule retains isGrounded from the old
            // location in current PhysX. Clear that contact before probing anew.
            if (enabled) motor.Move(Vector3.zero);
        }

        // Retro ForceUpdate applies the same gravity through the apex and caps the fall at -g.
        public static float AdvanceJump(float velocity, float delta) => Mathf.Max(-Gravity, velocity - Gravity * delta);

        public static bool IsGrounded(CharacterController motor, float vertical)
        {
            if (!motor || !motor.enabled || vertical > 0) return false;
            // Below on a steep ramp must not borrow support from a nearby
            // flat floor until that floor actually touches the capsule skin.
            if (ProbeGround(motor, motor.skinWidth + .08f, out var support) &&
                (!motor.isGrounded || (support.distance - GroundProbeLift) * support.normal.y
                    <= motor.skinWidth + ContactTolerance)) return true;
            if (!motor.isGrounded) return false;

            // Below includes contacts on steep faces. When a sphere cast starts
            // overlapped, require an actual walkable surface under the capsule.
            Vector3 foot = motor.transform.TransformPoint(motor.center) - Vector3.up * (motor.height * .5f);
            return Physics.Raycast(foot + Vector3.up * motor.radius, Vector3.down, out var hit,
                motor.radius * 2 + motor.skinWidth, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                hit.normal.y >= Mathf.Cos(motor.slopeLimit * Mathf.Deg2Rad) &&
                hit.distance * hit.normal.y <= motor.radius + motor.skinWidth + ContactTolerance;
        }

        public static CollisionFlags Step(CharacterController motor, Vector3 horizontal, ref float vertical,
            ref float jumpAge, float delta, bool jumpHeld, bool launched, bool jumpPadFlight = false)
        {
            var flags = CollisionFlags.None;
            int count = Mathf.Max(1, Mathf.CeilToInt(delta / (1f / 60)));
            float dt = delta / count;
            for (int i = 0; i < count; i++)
            {
                bool grounded = IsGrounded(motor, vertical);
                bool launchSweep = launched && i == 0;
                if (grounded && !launchSweep) vertical = 0;
                else
                {
                    if (!launchSweep)
                        vertical = jumpPadFlight
                            ? World.WorldJumpPad.Advance(vertical, jumpAge, jumpHeld, dt)
                            : AdvanceJump(vertical, dt);
                    jumpAge += dt;
                }
                flags = (flags & ~CollisionFlags.Below) | Move(motor, horizontal, ref vertical, dt, grounded);
            }
            return flags;
        }

        internal static bool ProbeGround(CharacterController motor, float distance, out RaycastHit support)
        {
            support = default;
            if (!motor || !motor.enabled) return false;
            // On a lip a smaller sphere can see a steep edge where the full
            // controller hemisphere still has a walkable contact.
            float radius = motor.radius;
            Vector3 foot = motor.transform.TransformPoint(motor.center) - Vector3.up * (motor.height * .5f);
            float nearest = float.PositiveInfinity;
            foreach (var hit in groundHits.Sphere(foot + Vector3.up * (radius + GroundProbeLift), radius,
                Vector3.down, distance + GroundProbeLift))
            {
                // Sphere casts starting inside a wall report distance zero and
                // a synthetic up normal. That overlap is not floor support.
                if (hit.distance <= .0001f || hit.collider.transform.IsChildOf(motor.transform) ||
                    hit.normal.y < Mathf.Cos(motor.slopeLimit * Mathf.Deg2Rad)) continue;
                if (hit.distance >= nearest) continue;
                support = hit; nearest = hit.distance;
            }
            return float.IsFinite(nearest);
        }

        static bool WedgedAboveLedge(CharacterController motor, Vector3 position)
        {
            var center = position + motor.center;
            // Tight overhead clearance alone is fine on level ground. Only a
            // ledge intruding past the actual foot of the capsule can wedge it.
            float clearance = motor.height + 2 * motor.skinWidth;
            return Physics.Raycast(center, Vector3.down, out var floor, motor.height * .5f, ~(1 << 31), QueryTriggerInteraction.Ignore) &&
                Physics.Raycast(center, Vector3.up, clearance - floor.distance, ~(1 << 31), QueryTriggerInteraction.Ignore);
        }

        static bool TrySlide(CharacterController motor, out Vector3 downhill)
        {
            downhill = Vector3.zero;
            if ((motor.collisionFlags & (CollisionFlags.Below | CollisionFlags.Sides)) == 0) return false;
            // A steep contact can be beyond the short downward floor sweep.
            // Start above the contact and cover the whole lower hemisphere.
            float radius = motor.radius;
            Vector3 center = motor.transform.TransformPoint(motor.center) - Vector3.up * (motor.height * .5f - radius);
            float minUp = Mathf.Cos(motor.slopeLimit * Mathf.Deg2Rad);
            float nearest = float.PositiveInfinity;
            foreach (var hit in groundHits.Sphere(center + Vector3.up * radius, radius, Vector3.down, radius + motor.height))
            {
                if (hit.distance <= .0001f || hit.distance >= nearest || hit.normal.y <= 0 || hit.normal.y >= minUp ||
                    hit.collider.transform.IsChildOf(motor.transform)) continue;
                // On near-vertical slopes a long downward sweep can represent
                // only millimetres of separation along the contact normal.
                if ((hit.distance - radius) * hit.normal.y > motor.skinWidth + ContactTolerance) continue;
                nearest = hit.distance;
                downhill = new Vector3(hit.normal.x, 0, hit.normal.z);
            }
            return float.IsFinite(nearest);
        }

        public static CollisionFlags Move(CharacterController motor, Vector3 horizontal, ref float vertical, float delta, bool wasGrounded)
        {
            // Keep contact on descending slopes and split hitch-sized movement
            // into capsule sweeps. A micron bias loses Below on modern PhysX.
            CollisionFlags flags = CollisionFlags.None;
            int steps = Mathf.Max(1, Mathf.CeilToInt(delta / (1f / 60)));
            float step = delta / steps;
            for (int i = 0; i < steps; i++)
            {
                var before = motor.transform.position;
                const CollisionFlags squeezed = CollisionFlags.Above | CollisionFlags.Below;
                Vector3 velocity = horizontal + Vector3.up * (wasGrounded && vertical <= 0 ? -2 : vertical);
                // EnvironmentCollision.HandleSurfaceSliding replaces directional
                // input and doubles only the displacement, not accumulated gravity.
                if (!wasGrounded && vertical <= 0 && TrySlide(motor, out var downhill))
                    velocity = downhill.normalized * SlideSpeed + Vector3.up * (vertical * 2);
                var collision = motor.Move(velocity * step);
                // PhysX can climb a lip under a low ceiling even when there is
                // no room for both skin margins. Once wedged it rejects even
                // reverse motion. Reject only the sweep entering that contact.
                if ((collision & squeezed) == squeezed && horizontal.sqrMagnitude > 0 &&
                    WedgedAboveLedge(motor, motor.transform.position) && !WedgedAboveLedge(motor, before))
                    Teleport(motor, before);
                // PhysX also reports Below against steep faces. Do not turn
                // those into landings in either the tutorial or the overworld.
                if ((collision & CollisionFlags.Below) != 0 && vertical <= 0 && !IsGrounded(motor, vertical))
                    collision &= ~CollisionFlags.Below;
                flags = (flags & ~CollisionFlags.Below) | collision;
                if ((collision & CollisionFlags.Above) != 0 && vertical > 0) vertical = 0;
                if ((collision & CollisionFlags.Below) != 0 && vertical < 0) vertical = 0;
            }
            if (wasGrounded && vertical <= 0 && ProbeGround(motor, motor.stepOffset + motor.skinWidth, out var support))
                flags |= motor.Move(Vector3.down * Mathf.Max(0, support.distance - GroundProbeLift));
            return flags;
        }

        // Retrobution main.unity3d / sharedassets0.assets: OwnUser #1330,
        // CharacterController #1443. Keep the gameplay capsule independent of
        // visual avatar size so the original narrow routes remain passable.
        public static void Configure(CharacterController motor)
        {
            motor.height = 1.6f;
            motor.radius = .3f;
            motor.center = Vector3.up * .8f;
            motor.skinWidth = .03f;
            motor.slopeLimit = 50;
            motor.stepOffset = .3f;
            motor.minMoveDistance = 0;
        }
    }
}
