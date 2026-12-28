using UnityEngine;

namespace FFOne.World
{
    // cnMainGame.Update locks the gameplay cursor; cnPlayerCamera.Update reads
    // Mouse X/Y without a mouse-button gate. mainData's axis sensitivity is .03,
    // camera sensitivity 5 and fMouseSensivity 6: .36/.18 degrees per pixel.
    public sealed class LegacyGameplayCameraInput
    {
        // cnPlayerCamera starts at Distance 5. DefaultDistance 7 is the recenter target.
        internal const float InitialDistance = 5, FocusHeight = 2, DefaultPitch = 11.5f;

        // Keep the 1..15 input range, easing out the last part of the dolly.
        static float ShoulderBlend(float distance) => Mathf.SmoothStep(0, 1, Mathf.InverseLerp(2.5f, 1, distance));

        internal static float FocusAtDistance(float distance) =>
            Mathf.SmoothStep(1.18f, FocusHeight, Mathf.InverseLerp(2.5f, InitialDistance, distance)) - .16f * ShoulderBlend(distance);

        internal static Vector3 OffsetAtDistance(Camera view, float distance)
        {
            if (distance >= InitialDistance || !view) return Vector3.back * distance;
            // Shift the boom, keeping the centre ray parallel to the aim direction.
            // Pull back from tall hair and helmets without moving the avatar
            // back into the line of fire. Keep the 3 m and distant views intact.
            float close = ShoulderBlend(distance);
            float widthAtOneMetre = 2 * Mathf.Tan(view.fieldOfView * Mathf.Deg2Rad * .5f) * view.aspect;
            float shift = Mathf.SmoothStep(0, .215f, Mathf.InverseLerp(InitialDistance, 3, distance)) + .065f * close;
            return new Vector3(shift * widthAtOneMetre, 0, -distance - .4f * close);
        }

        internal static float ClampPitch(float angle) => Mathf.Clamp(angle, -60, 75);

        internal static float Zoom(float distance, float steps, int held, float delta)
        {
            // One wheel detent is 0.1 on the old scroll axis. Held controls
            // advanced by 0.06 per frame at 60 Hz.
            float change = steps != 0 ? steps * .6f : held * 3.6f * delta;
            return Mathf.Clamp(distance + change, 1, 15);
        }

        float targetDistance = InitialDistance;
        internal float UpdateDistance(float distance, float delta)
        {
            targetDistance = UI.GameplayInput.CameraDistance(targetDistance, delta);
            return ApproachDistance(distance, targetDistance, delta);
        }

        internal static float ApproachDistance(float distance, float target, float delta)
        {
            // Accumulate detents on the target even when the previous step is still settling.
            if (Mathf.Abs(target - distance) < .001f) return target;
            return Mathf.Lerp(distance, target, 1 - Mathf.Exp(-18 * delta));
        }

        bool captured;
        public bool Capture(bool gameplay)
        {
            bool next = gameplay && Application.isFocused;
            bool continuous = next && captured && Cursor.lockState == CursorLockMode.Locked;
            if (next || captured)
            {
                Cursor.lockState = next ? CursorLockMode.Locked : CursorLockMode.None;
                Cursor.visible = !next;
            }
            captured = next;
            // Locking/focus recovery can contain the cursor-warp delta.
            return continuous;
        }
        public void Release() => Capture(false);
        public static Vector2 Look(Vector2 pixels, float sensitivity = 1, bool invertY = false)
            => new(pixels.x * .36f * sensitivity, pixels.y * .18f * sensitivity * (invertY ? 1 : -1));
    }
}
