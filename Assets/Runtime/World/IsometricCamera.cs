using FFOne.Network;
using FFOne.UI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace FFOne.World
{
    internal sealed class IsometricCamera
    {
        const float MaximumDistance = 15;
        const float Pitch = 35.26439f;
        const float FocusHeight = .85f;
        internal const float TalkDistance = 1;
        float distance = MaximumDistance;
        float zoom = MaximumDistance;
        int previousTurn;
        bool stickAim;
        internal float Yaw { get; private set; } = 45;
        internal bool UsesCursor => !stickAim && Mouse.current != null;

        internal void Reset()
        {
            Yaw = 45;
            zoom = distance = MaximumDistance;
            previousTurn = 0;
            stickAim = false;
        }

        internal static void SetProjection(Camera view, bool orthographic)
        {
            if (view.orthographic == orthographic) return;
            view.orthographic = orthographic;
            // WorldCameraProjection installs a custom perspective culling matrix.
            view.ResetProjectionMatrix();
            view.ResetCullingMatrix();
        }

        internal void Turn(int key, float stick)
        {
            int movement = Mathf.Abs(stick) >= .55f ? (stick < 0 ? -1 : 1) : 0;
            if (Mathf.Abs(stick) < .25f) previousTurn = 0;
            if (movement != 0 && movement != previousTurn)
            {
                previousTurn = movement;
                if (key == 0) key = movement;
            }
            Yaw = Mathf.Repeat(Yaw + 30 * key, 360);
        }

        internal void ReadInput(Camera view, Transform player, float delta, bool rotate, bool allowWheel, bool focusLocked)
        {
            var pad = GameplayInput.ActivePad;
            bool turning = pad?.leftShoulder.isPressed == true;
            var right = pad?.rightStick.ReadValue() ?? Vector2.zero;
            float axis = turning ? pad.leftStick.ReadValue().x : 0;
            if (turning && Mathf.Abs(right.x) > Mathf.Abs(axis)) axis = right.x;
            Turn((GameplayInput.Pressed(GameplayAction.RightTurn) ? 1 : 0) -
                (GameplayInput.Pressed(GameplayAction.LeftTurn) ? 1 : 0), axis);
            zoom = Mathf.Max(LegacyGameplayCameraInput.InitialDistance,
                GameplayInput.CameraDistance(zoom, delta, allowWheel, focusLocked));
            if (!rotate) return;
            var mouse = Mouse.current;
            if (!turning && right.sqrMagnitude > .04f)
            {
                stickAim = true;
                player.rotation = Quaternion.Euler(0, Yaw + Mathf.Atan2(right.x, right.y) * Mathf.Rad2Deg, 0);
                return;
            }
            if (mouse == null) return;
            if (mouse.delta.ReadValue() != Vector2.zero || mouse.leftButton.wasPressedThisFrame ||
                mouse.middleButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame) stickAim = false;
            if (stickAim) return;

            // The orthographic view shortens the forward axis by sin(pitch).
            // Use this frame's angle even on entry, before LateUpdate replaces
            // the previous perspective or cinematic camera pose.
            Vector2 offset = mouse.position.ReadValue() - view.pixelRect.center;
            if (offset.sqrMagnitude < .25f) return;
            float angle = Mathf.Atan2(offset.x * Mathf.Sin(Pitch * Mathf.Deg2Rad), offset.y) * Mathf.Rad2Deg;
            player.rotation = Quaternion.Euler(0, Yaw + angle, 0);
        }

        internal void Frame(Camera view, Transform player, bool talking, float delta)
        {
            // One metre is 100 game coordinates. Match the size of the default
            // 45-degree lens at the same distance, even with custom FOV disabled.
            distance = LegacyGameplayCameraInput.ApproachDistance(distance, zoom - (talking ? 2 : 0), delta);
            view.orthographicSize = distance * Mathf.Tan(22.5f * Mathf.Deg2Rad);
            var rotation = Quaternion.Euler(Pitch, Yaw, 0);
            var focus = player.position + Vector3.up * FocusHeight;
            view.transform.SetPositionAndRotation(focus + rotation * (Vector3.back * distance), rotation);
        }

        internal struct TargetSearch
        {
            readonly Camera view;
            readonly Transform player;
            readonly Vector2? cursor;
            readonly WeaponTargetCone reach;
            readonly float limit;
            float best;

            internal TargetSearch(Camera view, Transform player, Vector2? cursor, WorldWeaponDefinition weapon, float range)
            {
                this.view = view;
                this.player = player;
                this.cursor = cursor;
                reach = new WeaponTargetCone(player.position, player.forward, weapon, range);
                limit = range * range;
                best = float.PositiveInfinity;
            }

            internal bool Consider(Vector3 feet, float height, float radius, float visualHeight, bool locked)
            {
                var offset = feet - player.position;
                if (offset.sqrMagnitude > limit) return false;
                var screen = view.WorldToScreenPoint(feet + Vector3.up * (.5f * visualHeight));
                if (!locked && (screen.z <= 0 || !view.pixelRect.Contains(screen))) return false;
                // More distant actors remain available for Nano powers.
                float score = cursor is Vector2 point ? ((Vector2)screen - point).sqrMagnitude /
                    Mathf.Max(1f, view.pixelWidth * view.pixelWidth + view.pixelHeight * view.pixelHeight) :
                    (1 - Vector3.Dot(player.forward, Vector3.ProjectOnPlane(offset, Vector3.up).normalized)) * .5f;
                score += offset.sqrMagnitude * .00001f;
                if (!reach.InRange(feet, height, radius)) score += 2;
                if (score >= best) return false;
                var sight = new WeaponTargetCone(player.position, offset, null);
                if (!sight.CanSee(feet, height, radius)) return false;
                best = score;
                return true;
            }
        }
    }

    public sealed partial class NetworkWorldController
    {
        internal Vector3 AimDirection(NetworkEntityView actor)
        {
            if (SecretCamera)
                return actor ? WeaponTargetCone.NearestOffset(Player.position, actor.transform.position,
                    actor.Definition?.Height ?? actor.TargetHeight) : Player.forward;
            return View.transform.forward;
        }

        internal Vector3 NanoDirection(NetworkEntityView actor) =>
            SecretCamera && actor ? AimDirection(actor) : Vector3.ProjectOnPlane(Player.forward, Vector3.up);

        NetworkEntityView IsometricTarget(float range, WorldWeaponDefinition weapon, out Vector3? contact)
        {
            contact = null;
            var origin = Player.position;
            bool locked = forcedFocus && ValidFocus(focusedEnemy);
            NetworkEntityView nearest = null, enemy = null;
            float nearestSquared = Mathf.Min(IsometricCamera.TalkDistance * IsometricCamera.TalkDistance, range * range);
            bool cursor = isometric.UsesCursor;
            Vector2 point = cursor ? Mouse.current.position.ReadValue() : default;
            var search = new IsometricCamera.TargetSearch(View, Player, cursor ? point : null, weapon, range);
            foreach (var actor in Replicas.Actors)
            {
                if (!actor || !actor.isActiveAndEnabled || !actor.IsNpc ||
                    actor.Entity is not { Hidden: false, Hp: > 0 } || actor.Definition == null ||
                    actor.Definition.AmbientOnly) continue;
                var feet = actor.transform.position;
                var offset = feet - origin;
                float squared = offset.sqrMagnitude;
                if (!actor.Hostile)
                {
                    if (locked || squared > nearestSquared || !actor.CanInteract || actor.Definition.Team != 1 ||
                        actor.Definition.HiddenMarker && !actor.Definition.HasLocationService &&
                        CanInteractWithMissionMarker?.Invoke(actor.Entity.NpcType) != true) continue;
                    nearest = actor;
                    nearestSquared = squared;
                    continue;
                }
                if (nearest || locked && focusedEnemy != actor ||
                    !search.Consider(feet, actor.Definition.Height, actor.Definition.Radius, actor.TargetHeight, locked)) continue;
                enemy = actor;
                contact = feet + Vector3.up * (.5f * actor.TargetHeight);
            }
            if (nearest) { contact = nearest.transform.position; return nearest; }
            if (!locked && cursor)
            {
                var direct = RayTarget(View.ScreenPointToRay(point), range, out var hit);
                if (direct && direct.Entity.Kind == WorldEntityKind.Player)
                {
                    contact = hit;
                    return direct;
                }
            }
            return enemy;
        }
    }
}
