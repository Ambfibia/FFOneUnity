using UnityEngine;

namespace FFOne
{
    public static class NativePlayerMotor
    {
        static readonly WorldCastBuffer groundHits = new();
        public const float Gravity = 10;
        public const float JumpMultiplier = 1.45f;
        const float JumpHoldTime = .5f;
        const float ApexSpeed = .75f;
        const float ApexGravityScale = .3f;

        // Water is an authored walkable mesh. Only the supporting surface counts,
        // so a platform or bridge above it cannot put the player in the water.
        internal enum Surface { Other, Terrain, Water }

        internal static Surface Contact(Vector3 point, World.WorldStreamer stream, RaycastHit[] hits)
        {
            if (!stream) return Surface.Other;
            int count = Physics.RaycastNonAlloc(point + Vector3.up * 2.5f, Vector3.down, hits, 3,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            Surface result = Surface.Other;
            float highest = float.NegativeInfinity;
            for (int i = 0; i < count; i++)
            {
                var hit = hits[i];
                if (hit.point.y <= highest || hit.collider is not MeshCollider mesh || !stream.Owns(mesh)) continue;
                string name = mesh.name;
                bool water = name.StartsWith("ffWater ", System.StringComparison.Ordinal) ||
                    name.StartsWith("ffPoison ", System.StringComparison.Ordinal);
                if (!water && hit.point.y > point.y + .15f) continue;
                highest = hit.point.y;
                result = water ? Surface.Water : mesh.sharedMesh && mesh.sharedMesh.name.EndsWith("WorldSurface", System.StringComparison.Ordinal)
                    ? Surface.Terrain : Surface.Other;
            }
            return result;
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

        // cnAvatarThirdPersonMove.ExecuteJump / UpdateAirControl: holding Jump
        // keeps normal gravity for the first half-second; releasing cuts ascent.
        public static float AdvanceJump(float velocity, bool held, float age, float delta, bool variable = true)
        {
            if (!variable) return Mathf.Max(-Gravity, velocity - Gravity * delta);
            if (!held && velocity > 3) velocity *= .25f;
            // Age is measured at the start of the sweep. Apply each gravity
            // only to its share of a sweep that straddles the hold limit.
            float normalTime = held ? Mathf.Clamp(JumpHoldTime - age, 0, delta) : 0;
            velocity = ApplyJumpGravity(velocity, Gravity, normalTime);
            return Mathf.Max(-Gravity, ApplyJumpGravity(velocity, Gravity * 2, delta - normalTime));
        }

        static float ApplyJumpGravity(float velocity, float gravity, float time)
        {
            // Split the sweep where gravity changes to keep the apex behavior
            // stable across frame rates.
            float regular = Mathf.Clamp((velocity - ApexSpeed) / gravity, 0, time);
            velocity -= regular * gravity;
            time -= regular;
            float apexGravity = gravity * ApexGravityScale;
            float apex = Mathf.Clamp((velocity + ApexSpeed) / apexGravity, 0, time);
            return velocity - apex * apexGravity - (time - apex) * gravity;
        }

        public static bool IsGrounded(CharacterController motor, float vertical)
            // PhysX can support the capsule on a narrow rock edge which a
            // smaller downward probe misses. Preserve its actual Below contact.
            => motor && motor.enabled && vertical <= 0 &&
                (motor.isGrounded || ProbeGround(motor, motor.skinWidth + .08f, out _));

        public static CollisionFlags Step(CharacterController motor, Vector3 horizontal, ref float vertical,
            ref float jumpAge, float delta, bool jumpHeld, bool launched, bool variable = true)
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
                    if (!launchSweep) vertical = AdvanceJump(vertical, jumpHeld, jumpAge, dt, variable);
                    jumpAge += dt;
                }
                flags |= Move(motor, horizontal, ref vertical, dt, grounded);
            }
            return flags;
        }

        static bool ProbeGround(CharacterController motor, float distance, out RaycastHit support)
        {
            support = default;
            if (!motor || !motor.enabled) return false;
            float radius = Mathf.Max(.01f, motor.radius - motor.skinWidth);
            Vector3 foot = motor.transform.TransformPoint(motor.center) - Vector3.up * (motor.height * .5f);
            const float lift = .1f;
            float nearest = float.PositiveInfinity;
            foreach (var hit in groundHits.Sphere(foot + Vector3.up * (radius + lift), radius,
                Vector3.down, distance + lift))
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
                var collision = motor.Move((horizontal + Vector3.up * (wasGrounded && vertical <= 0 ? -2 : vertical)) * step);
                // PhysX can climb a lip under a low ceiling even when there is
                // no room for both skin margins. Once wedged it rejects even
                // reverse motion. Reject only the sweep entering that contact.
                if ((collision & squeezed) == squeezed && horizontal.sqrMagnitude > 0 &&
                    WedgedAboveLedge(motor, motor.transform.position) && !WedgedAboveLedge(motor, before))
                    Teleport(motor, before);
                flags |= collision;
                if ((collision & CollisionFlags.Above) != 0 && vertical > 0) vertical = 0;
                if ((collision & CollisionFlags.Below) != 0 && vertical < 0) vertical = 0;
            }
            if (wasGrounded && vertical <= 0 && ProbeGround(motor, motor.stepOffset + motor.skinWidth, out var support))
                flags |= motor.Move(Vector3.down * Mathf.Max(0, support.distance - .1f));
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
