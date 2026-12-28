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
        public static float GroundSpeed(float forward) => forward < 0 ? RunSpeed * .5f : RunSpeed;
        public const float JumpMultiplier = 1.45f;
        internal const float JumpCooldown = .5f;
        const float FallThreshold = -Gravity * .5f;
        const float ApexSpeed = .75f;
        const float ApexGravityScale = .3f;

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
        internal enum Surface { Other, Terrain, Water }

        internal static Surface Contact(CharacterController motor, World.WorldStreamer stream)
        {
            // Use the same footprint as grounding. At a bank or a bridge edge
            // the capsule can stand on a different surface than its centre ray.
            if (!stream || !ProbeGround(motor, .5f, out var support) ||
                support.collider is not MeshCollider mesh || !stream.Owns(mesh))
                return Surface.Other;
            string name = mesh.name;
            if (name.StartsWith("ffWater ", System.StringComparison.Ordinal) ||
                name.StartsWith("ffPoison ", System.StringComparison.Ordinal))
                return Surface.Water;
            return mesh.sharedMesh && mesh.sharedMesh.name.EndsWith("WorldSurface", System.StringComparison.Ordinal)
                ? Surface.Terrain : Surface.Other;
        }

        internal static bool IsPoisoned(Surface surface, byte[] attributes, Vector3 point, Vector2Int tile)
        {
            if (surface == Surface.Other || attributes?.Length != 129 * 129) return false;
            int x = Mathf.FloorToInt((point.x - tile.x * 512) / 4);
            int z = Mathf.FloorToInt((point.z - tile.y * 512) / 4);
            if (x < 0 || z < 0 || x >= 128 || z >= 128) return false;
            byte flags = attributes[z * 129 + x];
            return flags < 64 && (flags & 8) != 0;
        }

        public static void Teleport(CharacterController motor, Vector3 position)
        {
            bool enabled = motor.enabled;
            motor.enabled = false; motor.transform.position = position; motor.enabled = enabled;
            // Disabling/re-enabling the capsule retains isGrounded from the old
            // location in current PhysX. Clear that contact before probing anew.
            if (enabled) motor.Move(Vector3.zero);
        }

        public static float AdvanceJump(float velocity, bool held, float age, float delta, bool variable = true)
        {
            if (!variable) return Mathf.Max(-Gravity, velocity - Gravity * delta);
            // Spread the release cut over time. At 60 Hz the initial upward
            // speed drops to one quarter over two sweeps instead of one.
            if (!held && velocity > 0) velocity *= Mathf.Pow(.5f, 60 * delta);
            // Keep the full jump's launch curve. A released jump descends at
            // normal gravity until it gains the speed of a long fall.
            float extraTime = held ? Mathf.Clamp(JumpCooldown - age, 0, delta)
                : velocity > 0 ? delta : delta * Mathf.InverseLerp(FallThreshold, -Gravity, velocity);
            float change = Gravity * (delta + extraTime);
            // ApplyMovementPhysics samples the speed before the sweep and
            // caps the fall at the active gravity, independent of apex easing.
            if (Mathf.Abs(velocity) < ApexSpeed) change *= ApexGravityScale;
            float limit = held && age + delta >= JumpCooldown ? Gravity : Gravity * 2;
            return Mathf.Max(-limit, velocity - change);
        }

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
            ref float jumpAge, float delta, bool jumpHeld, bool launched, bool variable = true, bool jumping = true)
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
                        vertical = AdvanceJump(vertical, jumpHeld, jumpAge, dt,
                            variable && (jumping || vertical < FallThreshold));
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
