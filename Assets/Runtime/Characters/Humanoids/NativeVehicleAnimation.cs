using UnityEngine;

namespace FFOne.Content
{
    /// <summary>Both genders' accepted vehicle clips retain the original `end` and `sound` events.</summary>
    public static class NativeVehicleAnimation
    {
        public static float EndSeconds(string name)
        {
            if (name == null || !(name.StartsWith("board_", System.StringComparison.Ordinal) || name.StartsWith("scooter_", System.StringComparison.Ordinal))) return 0;
            string motion = name.Substring(name.IndexOf('_') + 1);
            return motion switch { "jumpstart" => .683333337f, "jumpend" or "jumplandrun" => .350000083f,
                "run" or "runback" => .816666722f, "stand1" or "jump" => 1.350000024f, _ => 0 };
        }
        public static string Sound(string name) => name switch
        {
            "board_jumpstart" or "scooter_jumpstart" => "Vehicle_JumpStart.wav",
            // LandRun replaces Landing whenever the rider keeps moving.
            "board_jumpend" or "board_jumplandrun" or "scooter_jumpend" or "scooter_jumplandrun" => "Vehicle_JumpLnd.wav",
            _ => null
        };
        public static string NextClip(string name)
        {
            if (EndSeconds(name) <= 0) return null;
            string prefix = name.Substring(0, name.IndexOf('_') + 1);
            return name.Substring(prefix.Length) switch { "jumpstart" => prefix + "jump", "jumpend" => prefix + "stand1",
                "jumplandrun" => prefix + "run", _ => null };
        }
        public const float SoundSeconds = .25f;
        public const float EntryBlendSeconds = .15f;
        public const float ReturnBlendSeconds = .3f;
    }

    // UserMoveController.ConformVehicleToSlope runs after movement on the visual model.
    // FFOne's local and network roots already share a forward axis.
    internal struct NativeVehicleTilt
    {
        readonly float maxLean;
        Vector3 previousDirection;
        float lean;

        internal NativeVehicleTilt(int equipType)
        {
            maxLean = 2.5f * (equipType switch { 1 => .1f, 2 => .35f, 3 => 1f, _ => 0f });
            previousDirection = Vector3.zero;
            lean = 0;
        }

        internal Quaternion Step(Quaternion current, Quaternion heading, Vector3 normal,
            Vector3 velocity, bool jumping, float delta)
        {
            var rotation = heading;
            if (!jumping)
            {
                // This visual root retains the previous frame's additive roll. Blend
                // only the ground alignment or a steady turn banks farther at high FPS.
                if (Mathf.Abs(lean) > .01f) current *= Quaternion.Euler(0, 0, -lean);
                var right = heading * Vector3.right;
                var forward = Vector3.Cross(right, normal).normalized;
                if (forward == Vector3.zero || Vector3.Angle(Vector3.up, forward) < 30f)
                {
                    normal = Vector3.up;
                    forward = Vector3.Cross(right, normal).normalized;
                }
                rotation = Quaternion.Slerp(current, Quaternion.LookRotation(forward, normal), delta * 4f);
            }

            // Turn rate follows horizontal momentum, even while input has been released.
            velocity.y = 0;
            float speed = velocity.magnitude;
            var direction = speed > .0001f ? velocity / speed : Vector3.zero;
            float target = 0;
            if (speed > 2f && previousDirection.sqrMagnitude > .0001f)
            {
                float before = Mathf.Atan2(previousDirection.x, previousDirection.z) * Mathf.Rad2Deg;
                float after = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
                float turn = Mathf.Clamp(Mathf.DeltaAngle(before, after), -45f, 45f);
                target = Mathf.Clamp(-turn / Mathf.Max(delta, .0001f) * .01f, -maxLean, maxLean);
            }
            previousDirection = direction;
            float rate = Mathf.Abs(target) > Mathf.Abs(lean) ? 4f : 10f;
            lean = Mathf.LerpAngle(lean, target, delta * rate);
            return Mathf.Abs(lean) > .01f ? rotation * Quaternion.Euler(0, 0, lean) : rotation;
        }
    }
}
