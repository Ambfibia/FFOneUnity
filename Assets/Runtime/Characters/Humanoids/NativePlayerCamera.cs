using System.Collections.Generic;
using UnityEngine;

namespace FFOne
{
    // Unity physics queries run on the main thread. Consume the returned span
    // before repeating a query on the same buffer. A full buffer may be truncated.
    internal sealed class WorldCastBuffer
    {
        RaycastHit[] hits = new RaycastHit[16];

        public System.ReadOnlySpan<RaycastHit> Sphere(Vector3 origin, float radius, Vector3 direction, float distance)
        {
            int count;
            while ((count = Physics.SphereCastNonAlloc(origin, radius, direction, hits, distance,
                ~(1 << 31), QueryTriggerInteraction.Ignore)) == hits.Length)
                System.Array.Resize(ref hits, hits.Length * 2);
            return new System.ReadOnlySpan<RaycastHit>(hits, 0, count);
        }

        public System.ReadOnlySpan<RaycastHit> Ray(Ray ray, float distance, QueryTriggerInteraction triggers, bool sorted = false)
        {
            int count;
            while ((count = Physics.RaycastNonAlloc(ray, hits, distance, ~(1 << 31), triggers)) == hits.Length)
                System.Array.Resize(ref hits, hits.Length * 2);
            // Preserve the relative order of equal-distance NPC triggers.
            if (sorted)
                for (int i = 1; i < count; i++)
                {
                    var hit = hits[i];
                    int j = i;
                    while (j > 0 && hits[j - 1].distance > hit.distance)
                    {
                        hits[j] = hits[j - 1];
                        j--;
                    }
                    hits[j] = hit;
                }
            return new System.ReadOnlySpan<RaycastHit>(hits, 0, count);
        }
    }

    internal sealed class ConversationCamera
    {
        internal const float ApproachTime = .75f;
        const float ReturnTime = .35f;
        readonly List<Renderer> hidden = new();
        Transform player, subject;
        float subjectHeight, elapsed;
        Vector3 startPosition, approachDirection;
        Quaternion startRotation, initialFacing, facing;
        bool returning;
        bool rewardCloseup;
        GameObject companion;

        internal float HeadTop => subject ? subject.position.y + subjectHeight : float.NegativeInfinity;

        // Only undo overrides installed by this conversation. The avatar, equipment
        // and companion keep animating while the world camera faces the speaker.
        internal void Restore()
        {
            returning = false;
            if (player is null) return;
            foreach (var renderer in hidden)
                if (renderer) renderer.forceRenderingOff = false;
            hidden.Clear();
            player = null;
            subject = null;
            companion = null;
        }

        void Hide(Transform root)
        {
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer.forceRenderingOff) continue;
                renderer.forceRenderingOff = true;
                hidden.Add(renderer);
            }
        }

        // NPC table height describes the interaction capsule. Sample the posed
        // meshes once so an idle gesture cannot move the camera up and down.
        static float VisibleHeight(Transform speaker, float capsuleHeight)
        {
            // Renderer.bounds includes the full animation envelope on imported rigs.
            // Measure the actual pose once, in the speaker's world scale.
            float top = 0;
            Mesh pose = null;
            try
            {
                foreach (var mesh in speaker.GetComponentsInChildren<SkinnedMeshRenderer>())
                {
                    // Quest markers are skinned meshes too, parented to GameIcon.
                    if (!mesh.enabled || mesh.forceRenderingOff || !mesh.sharedMesh ||
                        mesh.GetComponentInParent<World.NativeCombatEffect>()) continue;
                    pose ??= new Mesh();
                    mesh.BakeMesh(pose);
                    var matrix = mesh.localToWorldMatrix;
                    foreach (var vertex in pose.vertices)
                        top = Mathf.Max(top, matrix.MultiplyPoint3x4(vertex).y - speaker.position.y);
                }
            }
            finally
            {
                if (pose)
                {
                    if (Application.isPlaying) Object.Destroy(pose);
                    else Object.DestroyImmediate(pose);
                }
            }
            return top > 0 ? top : capsuleHeight;
        }

        internal void Frame(Camera view, Transform avatar, Transform speaker, float height,
            GameObject nano = null, bool tutorial = false, float delta = ApproachTime, bool turnSpeaker = true)
        {
            if (player != avatar || companion != nano || subject != speaker)
            {
                Restore();
                player = avatar;
                companion = nano;
                Hide(avatar);
                if (nano) Hide(nano.transform);

                subject = speaker;
                subjectHeight = tutorial ? height : VisibleHeight(speaker, height);
                initialFacing = speaker.rotation;
                Vector3 towardPlayer = Vector3.ProjectOnPlane(avatar.position - speaker.position, Vector3.up);
                facing = !tutorial && turnSpeaker && towardPlayer.sqrMagnitude > .0001f
                    ? Quaternion.LookRotation(towardPlayer) : initialFacing;
                BeginMove(view);
                // A machine keeps its authored rotation. The camera approaches
                // from the viewing side for both fixed and turning speakers.
                var fromCamera = Vector3.ProjectOnPlane(startPosition - speaker.position, Vector3.up);
                approachDirection = fromCamera.sqrMagnitude > .0001f ? fromCamera.normalized : facing * Vector3.forward;
            }
            height = Mathf.Max(tutorial ? 1f : .3f, subjectHeight);
            float slope = Mathf.Tan(view.fieldOfView * Mathf.Deg2Rad * .5f);
            // Preserve tutorial pointer placement. In the conversation shot the
            // head is 39% from the top and the bottom band covers the feet.
            var focus = speaker.position + Vector3.up * (height * (tutorial ? .48f : .78f));
            var offset = (tutorial ? speaker.forward : approachDirection) * (height * (tutorial ? .79f : 1.02f) / slope);
            float pan = tutorial ? Mathf.Atan(.2f * view.aspect * slope) * Mathf.Rad2Deg : 0;
            elapsed += delta;
            if (!tutorial && turnSpeaker) speaker.rotation = Quaternion.Slerp(initialFacing, facing, elapsed / .3f);
            Move(view, avatar, focus, offset, Quaternion.LookRotation(-offset) * Quaternion.Euler(0, pan, 0),
                elapsed / ApproachTime);
        }

        internal void FrameWarp(Camera view, Transform avatar, float yaw)
        {
            // The departure freezes the motor, so no following frame will finish a conversation pan.
            Restore();
            var focus = avatar.position + Vector3.up * 1.25f;
            var offset = Vector3.zero;
            // A lair exit can be against a wall. Keep the avatar inside the letterbox
            // by trying the other sides only when there is too little room behind it.
            for (int side = 0; side < 4 && offset.sqrMagnitude < 4 * 4; side++)
            {
                var rotation = Quaternion.Euler(World.LegacyGameplayCameraInput.DefaultPitch, yaw + 90 * side, 0);
                var candidate = NativePlayerCamera.ResolveOffset(view, avatar, focus,
                    rotation * (Vector3.back * World.LegacyGameplayCameraInput.InitialDistance));
                if (candidate.sqrMagnitude > offset.sqrMagnitude) offset = candidate;
            }
            view.transform.SetPositionAndRotation(focus + offset, Quaternion.LookRotation(-offset));
        }

        internal void FrameReward(Camera view, Transform avatar, Transform reward, GameObject nano, float intro,
            IEnumerable<World.NetworkEntityView> actors = null)
        {
            bool closeup = intro >= 2.5f;
            if (player != avatar || subject != reward || companion != nano || rewardCloseup != closeup)
            {
                Restore();
                player = avatar;
                subject = reward;
                companion = nano;
                rewardCloseup = closeup;
                if (closeup) Hide(avatar);
                if (nano) Hide(nano.transform);
                if (actors != null) HideRewardObstructions(actors, avatar, reward);
            }

            // NanoFreeTuningMode starts behind the player at distance 5. Its
            // SetCameraAngle passes (2, .6) to SubTargetCamera, which scales
            // the height by .6 again. Keep the close-up clear of the power list.
            float approach = Mathf.SmoothStep(0, 1, (intro - 1.7f) / 2.5f);
            var origin = avatar.position + Vector3.up * 1.25f;
            var target = reward.position + Vector3.up * (.6f * .6f);
            var focus = Vector3.Lerp(origin, target, approach);
            var initial = origin + reward.forward * 5;
            float shift = 2 * Mathf.Tan(view.fieldOfView * Mathf.Deg2Rad * .5f) * view.aspect * .34f;
            var final = target + reward.forward * 2 - reward.right * shift;
            var offset = Vector3.Lerp(initial, final, approach) - focus;
            offset = NativePlayerCamera.ResolveOffset(view, avatar, focus, offset);
            view.transform.SetPositionAndRotation(focus + offset, Quaternion.LookRotation(-reward.forward, Vector3.up));
        }

        void HideRewardObstructions(IEnumerable<World.NetworkEntityView> actors, Transform avatar, Transform reward)
        {
            // Actors use trigger capsules, so the scenery sweep does not see a
            // crowd between the opening camera and the newly created Nano.
            var from = avatar.position + reward.forward * 5;
            var to = reward.position;
            var direction = -reward.forward;
            float length = Vector3.Dot(to - from, direction);
            foreach (var actor in actors)
            {
                if (!actor || actor.Entity.Hidden || actor.Entity.Kind == Network.WorldEntityKind.Transportation) continue;
                var position = actor.transform.position;
                float height = actor.TargetHeight;
                if (position.y > to.y + 1 || position.y + height < from.y) continue;
                float along = Mathf.Clamp(Vector3.Dot(position - from, direction), 0, length);
                var distance = Vector3.ProjectOnPlane(position - (from + direction * along), Vector3.up);
                float clearance = (actor.Definition?.Radius ?? .5f) + 1;
                if (distance.sqrMagnitude > clearance * clearance) continue;
                Hide(actor.transform);
                if (actor.Nano && actor.Nano.Model) Hide(actor.Nano.Model.transform);
            }
        }

        void BeginMove(Camera view)
        {
            startPosition = view.transform.position;
            startRotation = view.transform.rotation;
            elapsed = 0;
        }

        void Move(Camera view, Transform avatar, Vector3 focus, Vector3 offset, Quaternion rotation, float progress)
        {
            if (progress < 1)
            {
                float t = Mathf.SmoothStep(0, 1, progress);
                offset = Vector3.Lerp(startPosition - focus, offset, t);
                rotation = Quaternion.Slerp(startRotation, rotation, t);
            }
            offset = NativePlayerCamera.ResolveOffset(view, avatar, focus, offset);
            view.transform.SetPositionAndRotation(focus + offset, rotation);
        }

        internal void FollowPlayer(Camera view, Transform avatar, Vector3 focus, Vector3 offset, Quaternion rotation, float delta)
        {
            if (player is not null)
            {
                bool canReturn = subject && avatar == player && (avatar.position - subject.position).sqrMagnitude < 100;
                Restore();
                returning = canReturn;
                if (returning) BeginMove(view);
            }
            if (returning)
            {
                elapsed += delta;
                returning = elapsed < ReturnTime;
            }
            Move(view, avatar, focus, offset, rotation, returning ? elapsed / ReturnTime : 1);
        }
    }

    public static class NativePlayerCamera
    {
        static readonly WorldCastBuffer cameraHits = new();

        public static Vector3 ResolveOffset(Camera camera, Transform player, Vector3 focus, Vector3 offset)
        {
            // Sweep the near plane as well as the camera centre. A centre ray
            // leaves the corners of the image inside rocks at grazing angles.
            float radius = Mathf.Max(.2f, camera.nearClipPlane * Mathf.Tan(camera.fieldOfView * Mathf.Deg2Rad * .5f) * camera.aspect);
            float length = offset.magnitude;
            if (length < .001f) return offset;
            foreach (var hit in cameraHits.Sphere(focus, radius, offset / length, length))
            {
                if (hit.collider.transform.IsChildOf(player)) continue;
                length = Mathf.Min(length, Mathf.Max(.05f, hit.distance - .05f));
            }
            return offset.normalized * length;
        }
    }
}
