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
        // Retain the original high pivot for normal play. At the closest stop
        // it clears the head of short avatars, leaving only their hair on screen.
        internal static float FocusAtDistance(float distance) =>
            Mathf.SmoothStep(1, FocusHeight, Mathf.InverseLerp(1, InitialDistance, distance));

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
