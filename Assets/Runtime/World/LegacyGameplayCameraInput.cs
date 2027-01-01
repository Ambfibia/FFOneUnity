using System.Collections.Generic;
using FFOne.UI;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.InputSystem;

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

        internal struct Profile
        {
            public float Distance;
            readonly Vector2 near, mid, far;

            internal Profile(JToken settings)
            {
                Distance = (float?)settings?["distance"] ?? InitialDistance;
                Vector2 Offset(string key) => settings == null ? Vector2.zero :
                    new Vector2((float)settings[key + "_x"], (float)settings[key + "_y"]) * .01f;
                near = Offset("near");
                mid = Offset("mid");
                far = Offset("far");
            }

            // Preserve the original shoulder compensation and add the player's
            // screen-space offsets. The last preset holds out to maximum zoom.
            internal Vector2 Shift(float distance) => distance <= InitialDistance
                ? Vector2.Lerp(near, mid, Mathf.InverseLerp(1, InitialDistance, distance))
                : Vector2.Lerp(mid, far, Mathf.InverseLerp(InitialDistance, 9, distance));
        }

        Profile foot = new(null), vehicle = new(null);
        SettingsPreferences preferences;
        float flushAt = float.PositiveInfinity;
        float mountBlend;
        float stickLookTime;
        int stickDirection;
        bool followMovement, followVehicle, manualLook, admin;
        readonly Queue<(double due, float heading)> vehicleHeadings = new();
        float? vehicleTarget;
        bool runAwaitNeutral;
        internal float RunYaw { get; private set; }
        internal float Fov { get; private set; } = 45;
        internal bool CombatFocus { get; private set; }
        internal DialogueCameraMode Dialogue { get; private set; }
        internal Vector3 Shoulder { get; private set; } = new(.45f, .15f, 1.2f);
        internal bool Secret { get; private set; }
        internal bool NpcDialogueLook => Dialogue == DialogueCameraMode.Shoulder;
        internal bool Admin => admin;
        internal bool AdminCursor => admin && Keyboard.current?.shiftKey.isPressed == true;

        internal float Configure(SettingsPreferences source, int? userLevel = null)
        {
            preferences = source;
            var options = source.Committed["camera"];
            admin = ChatCommandCatalog.HasAdminAccess(userLevel);
            Secret = admin && (bool)options["secret"];
            Dialogue = Secret ? DialogueCameraMode.Stationary : (DialogueCameraMode)(int)options["dialogue"];
            Shoulder = admin ? new Vector3((float)options["shoulder_x"], (float)options["shoulder_y"],
                (float)options["shoulder_distance"]) * .01f : new Vector3(.45f, .15f, 1.2f);
            Fov = Secret ? 45 : (float)options["fov"];
            followMovement = !Secret && (bool)options["follow"];
            followVehicle = !Secret && (bool)options["vehicle_follow"];
            ResetVehicleFollow();
            CombatFocus = !Secret && (bool)options["combat_focus"];
            foot = new Profile(options["foot"]);
            vehicle = new Profile(options["vehicle"]);
            return foot.Distance;
        }

        internal Vector3 Shift(float distance) => Vector2.Lerp(foot.Shift(distance), vehicle.Shift(distance), mountBlend);

        internal float UpdateDistance(float distance, float delta, bool mounted = false, bool acceptInput = true,
            bool focusLocked = false)
        {
            ref Profile profile = ref (mounted ? ref vehicle : ref foot);
            float next = acceptInput
                ? GameplayInput.CameraDistance(profile.Distance, delta, !AdminCursor, focusLocked)
                : profile.Distance;
            if (next != profile.Distance)
            {
                profile.Distance = next;
                preferences?.RememberCameraDistance(mounted, next);
                flushAt = Time.unscaledTime + .45f;
            }
            if (Time.unscaledTime >= flushAt) Flush();
            mountBlend = ApproachDistance(mountBlend, mounted ? 1 : 0, delta);
            return ApproachDistance(distance, profile.Distance, delta);
        }

        internal void Flush()
        {
            preferences?.FlushCameraDistance();
            flushAt = float.PositiveInfinity;
        }

        internal void ResetStickTimer()
        {
            stickLookTime = 0;
            stickDirection = 0;
        }

        // One neighbour per flick, independent of camera sensitivity and frame time.
        internal int FocusStep(float horizontal)
        {
            if (Mathf.Abs(horizontal) < .25f) stickDirection = 0;
            if (Mathf.Abs(horizontal) < .55f || horizontal * stickDirection > 0) return 0;
            stickDirection = horizontal > 0 ? 1 : -1;
            return stickDirection;
        }

        // Measure 2,000 server units from the player, independent of camera zoom.
        internal static bool InFocusRange(Vector3 player, Vector3 target) => (target - player).sqrMagnitude <= 20f * 20f;

        // A new lock searches from the reticle. Switches start from the selected
        // mob, which may still be off-centre while the camera is turning.
        internal struct FocusSearch
        {
            readonly Camera view;
            readonly Transform player;
            readonly WorldCastBuffer hits;
            readonly WeaponTargetCone sight;
            readonly Vector3 origin;
            readonly int direction;
            readonly bool cycle;
            (bool wrapped, float primary, float secondary, float depth) best;

            internal FocusSearch(Camera view, Transform player, WorldCastBuffer hits, int direction, Vector3 current,
                bool cycle = false)
            {
                this.view = view;
                this.player = player;
                this.hits = hits;
                this.direction = direction;
                this.cycle = cycle;
                sight = new WeaponTargetCone(player.position, view.transform.forward, null);
                origin = direction == 0 ? new Vector3(.5f, .5f) : view.WorldToViewportPoint(current);
                best = (true, float.PositiveInfinity, 0, 0);
            }

            internal bool Consider(Transform enemy, float height, float radius)
            {
                if (!InFocusRange(player.position, enemy.position)) return false;
                var center = enemy.position + Vector3.up * (.5f * height);
                var point = view.WorldToViewportPoint(center);
                if (point.z <= 0 || point.x < 0 || point.x > 1 || point.y < 0 || point.y > 1) return false;
                var offset = point - origin;
                (bool, float, float, float) score;
                if (cycle)
                {
                    // The wheel follows screen order and wraps at either end.
                    // Height and depth break ties for enemies in the same column.
                    var order = direction * offset;
                    int side = (order.x, order.y, order.z).CompareTo(default);
                    if (side == 0) return false;
                    score = (side < 0, order.x, order.y, order.z);
                }
                else
                {
                    if (direction != 0 && offset.x * direction <= 0) return false;
                    score = (false, new Vector2(offset.x * view.aspect, offset.y).sqrMagnitude, 0, 0);
                }
                if (score.CompareTo(best) >= 0) return false;
                // In the isometric view the player can aim in any direction.
                var visibility = view.orthographic
                    ? new WeaponTargetCone(player.position, enemy.position - player.position, null) : sight;
                if (!visibility.CanSee(enemy.position, height, radius)) return false;
                var ray = view.orthographic ? view.ViewportPointToRay(point)
                    : new Ray(view.transform.position, center - view.transform.position);
                foreach (var hit in hits.Ray(ray, Vector3.Distance(center, ray.origin), QueryTriggerInteraction.Ignore))
                    if (!hit.transform.IsChildOf(player) && !hit.transform.IsChildOf(enemy)) return false;
                best = score;
                return true;
            }
        }

        // Both worlds supply the vector from the actual camera, including any
        // collision or shoulder offset. Return whether the same lock should persist.
        internal bool UpdateAngles(ref float yaw, ref float pitch, Vector3? toEnemy, bool locked,
            Vector2 mouse, Vector2 pad, float turn, float delta, float elapsed)
        {
            manualLook = mouse != Vector2.zero || pad != Vector2.zero || turn != 0;
            stickLookTime = locked && pad != Vector2.zero ? stickLookTime + elapsed : 0;
            if (toEnemy is Vector3 direction && (locked ? stickLookTime < 2 : CombatFocus && !manualLook))
            {
                if (direction.sqrMagnitude > .0001f)
                {
                    var angles = Quaternion.LookRotation(direction).eulerAngles;
                    float blend = 1 - Mathf.Exp(-12 * delta);
                    yaw = Mathf.LerpAngle(yaw, angles.y, blend);
                    pitch = Mathf.Lerp(pitch, ClampPitch(Mathf.DeltaAngle(0, angles.x)), blend);
                }
                return true;
            }
            yaw += mouse.x + pad.x + turn;
            pitch = ClampPitch(pitch + mouse.y + pad.y);
            return false;
        }

        internal bool UpdateAutoRun(bool running, bool pressed, bool steering, float facing)
        {
            // L3 may still be held off-centre when toggled. The next movement
            // after release cancels autorun, even if the camera has turned.
            if (!steering) runAwaitNeutral = false;
            if (!pressed) return running && (!steering || runAwaitNeutral);
            runAwaitNeutral = !running && steering;
            if (!running) RunYaw = facing;
            return !running;
        }

        internal void Follow(ref float yaw, float side, float forward, float delta, bool running, bool stick, bool mounted = false)
        {
            if (!stick || mounted || !followMovement || !running || manualLook ||
                Mathf.Abs(side) < .01f && forward >= 0) return;
            float heading = yaw + Mathf.Atan2(side, forward) * Mathf.Rad2Deg;
            float turn = Mathf.DeltaAngle(yaw, heading) * (1 - Mathf.Exp(-1.6f * delta));
            yaw += Mathf.Clamp(turn, -75 * delta, 75 * delta);
        }

        internal void ResetVehicleFollow()
        {
            vehicleHeadings.Clear();
            vehicleTarget = null;
        }

        internal void FollowVehicle(ref float yaw, float heading, float delta, double now, bool allowed, bool moving)
        {
            if (!followVehicle || !allowed || manualLook)
            {
                ResetVehicleFollow();
                return;
            }
            // Delay the actual turns, including the end of the last turn after
            // stopping. Manual camera input discards all outstanding turns.
            if (moving && delta > 0) vehicleHeadings.Enqueue((now + 1, heading));
            while (vehicleHeadings.Count > 0 && vehicleHeadings.Peek().due <= now)
                vehicleTarget = vehicleHeadings.Dequeue().heading;
            if (vehicleTarget is not float target) return;
            yaw = Mathf.MoveTowardsAngle(yaw, target, 180 * delta);
            if (Mathf.Abs(Mathf.DeltaAngle(yaw, target)) < .001f) vehicleTarget = null;
        }

        internal static float ApproachDistance(float distance, float target, float delta)
        {
            // Accumulate detents on the target even when the previous step is still settling.
            if (Mathf.Abs(target - distance) < .001f) return target;
            return Mathf.Lerp(distance, target, 1 - Mathf.Exp(-18 * delta));
        }

        bool captured;
        public bool Capture(bool gameplay, bool flyingCamera = false)
        {
            // Shift is the descent control while the camera is flying.
            bool freeCursor = !flyingCamera && AdminCursor;
            bool next = gameplay && Application.isFocused && !freeCursor;
            bool continuous = next && captured && Cursor.lockState == CursorLockMode.Locked;
            if (next || captured || freeCursor || Secret && (Cursor.lockState != CursorLockMode.None || !Cursor.visible))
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
