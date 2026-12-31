using System.Collections.Generic;
using FFOne.Content;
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

    internal enum DialogueCameraMode { Normal, Shoulder, Stationary }

    internal sealed class ConversationCamera
    {
        readonly List<Renderer> hidden = new();
        Transform player, subject;
        float subjectHeight;
        Quaternion facing;
        bool rewardCloseup;
        GameObject companion;
        DialogueCameraMode mode;
        Transform pose, stagedModel;
        NpcDialogueLook speakerLook;

        internal float HeadTop => subject ? subject.position.y + subjectHeight : float.NegativeInfinity;

        // NpcIconMode requests GameFrame fade type 1 after the cut. The first
        // frame is black, then the whole screen is revealed in half a second.
        internal static float FadeOpacity(float elapsed) => Mathf.Clamp01(1 - 2 * elapsed);

        // NpcIconMode.EndMode skips the second fade for gates and transport.
        internal static bool FadeOnExit(int category) => category is not (5 or 101 or 15 or 16);

        // Only undo overrides installed by this conversation. The avatar, equipment
        // and companion keep animating while the world camera faces the speaker.
        internal void Restore()
        {
            StopSpeakerLook();
            if (player is null) return;
            foreach (var renderer in hidden)
                if (renderer) renderer.forceRenderingOff = false;
            hidden.Clear();
            if (pose)
            {
                if (stagedModel && stagedModel.parent == pose) stagedModel.SetParent(player, false);
                if (Application.isPlaying) Object.Destroy(pose.gameObject);
                else Object.DestroyImmediate(pose.gameObject);
            }
            pose = stagedModel = null;
            player = null;
            subject = null;
            companion = null;
        }

        internal void TrackSpeaker(NativeAvatarPreview avatar, Transform speaker, Transform head,
            float eyeHeight, bool lookBack, bool fusionPortal = false)
        {
            avatar.SetLookTarget(speaker, eyeHeight, fusionPortal);
            if (!lookBack || !head || fusionPortal)
            {
                StopSpeakerLook();
                return;
            }
            if (speakerLook && speakerLook.transform == head && speakerLook.enabled) return;
            StopSpeakerLook();
            if (!head.TryGetComponent(out speakerLook)) speakerLook = head.gameObject.AddComponent<NpcDialogueLook>();
            speakerLook.Track(speaker, avatar);
        }

        internal void StopSpeakerLook()
        {
            if (speakerLook) speakerLook.enabled = false;
            speakerLook = null;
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

        // Anchor the speech bubble above the visible pose, independently of
        // the table dimensions used to frame the conversation.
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
                    // Keep vertices in mesh space. The world matrix already includes
                    // the rig's unit conversion and the NPC's scale.
                    mesh.BakeMesh(pose, useScale: true);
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

        internal void Frame(Camera view, Transform avatar, Transform speaker, float height, float radius,
            GameObject nano = null, bool turnSpeaker = true, DialogueCameraMode shot = DialogueCameraMode.Normal,
            Transform model = null, Vector3 shoulder = default, float distanceScale = 1, bool fusionPortal = false)
        {
            if (player != avatar || companion != nano || subject != speaker || mode != shot ||
                shot == DialogueCameraMode.Shoulder && stagedModel != model)
            {
                Restore();
                player = avatar;
                companion = nano;
                mode = shot;
                if (mode == DialogueCameraMode.Normal) Hide(avatar);
                if (mode != DialogueCameraMode.Stationary && nano) Hide(nano.transform);
                if (mode == DialogueCameraMode.Shoulder && model)
                {
                    // Offset the visual rig only. The collision capsule and the position
                    // reported to the shard stay at the original interaction point.
                    pose = new GameObject("Dialogue pose").transform;
                    pose.SetParent(player, false);
                    stagedModel = model;
                    stagedModel.SetParent(pose, false);
                }

                subject = speaker;
                subjectHeight = VisibleHeight(speaker, height);
                // NpcIconMode sets the heading before it captures the camera angle.
                // Use the same angle for installations without turning their models.
                Vector3 towardPlayer = Vector3.ProjectOnPlane(avatar.position - speaker.position, Vector3.up);
                facing = towardPlayer.sqrMagnitude > .0001f ? Quaternion.LookRotation(towardPlayer) : speaker.rotation;
            }
            if (mode == DialogueCameraMode.Stationary) return;
            if (mode == DialogueCameraMode.Shoulder && !fusionPortal)
            {
                FrameShoulder(view, shoulder, turnSpeaker, distanceScale);
                return;
            }
            if (turnSpeaker && !fusionPortal) speaker.rotation = facing;
            // NpcIconMode.SetCameraAngle and cnPlayerCamera.SubTargetCamera cut
            // directly to a level shot using the unscaled NPC table dimensions.
            var focus = speaker.position + Vector3.up * (.6f * (height > 0 ? height : 2));
            var offset = facing * Vector3.forward * (radius > 0 ? radius * 3 : 2);
            bool portalShoulder = fusionPortal && mode == DialogueCameraMode.Shoulder;
            if (portalShoulder) offset *= 1.2f;
            var boom = NativePlayerCamera.ResolveOffset(view, avatar, focus, offset);
            var rotation = Quaternion.LookRotation(-offset);
            view.transform.SetPositionAndRotation(focus + boom, rotation);
            if (portalShoulder && pose)
            {
                // Keep the normal gate framing level. Stage the hero in the left
                // foreground, using the actual space left after the camera sweep.
                float depth = Mathf.Min(3.6f, boom.magnitude * .55f);
                var feet = speaker.position + boom + rotation * new Vector3(-.25f * depth, 0, depth);
                pose.SetPositionAndRotation(feet, Quaternion.LookRotation(speaker.position - feet));
            }
        }

        void FrameShoulder(Camera view, Vector3 offset, bool turnSpeaker, float distanceScale)
        {
            float height = subjectHeight > 0 ? subjectHeight : 1.8f;
            var forward = facing * Vector3.back;
            var right = Vector3.Cross(Vector3.up, forward);
            var feet = subject.position - (forward + .14f * right).normalized * (height * distanceScale);
            if (pose) pose.SetPositionAndRotation(feet, Quaternion.LookRotation(subject.position - feet));
            if (turnSpeaker) subject.rotation = Quaternion.LookRotation(feet - subject.position);
            var eye = feet + Vector3.up * 1.35f;
            var boom = right * offset.x + Vector3.up * offset.y - forward * offset.z;
            var lens = eye + NativePlayerCamera.ResolveOffset(view, player, eye, boom);
            var target = subject.position + Vector3.up * (.73f * height);
            view.transform.SetPositionAndRotation(lens, Quaternion.LookRotation(target - lens));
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
            // the height by .6 again.
            float approach = Mathf.SmoothStep(0, 1, (intro - 1.7f) / 2.5f);
            var origin = avatar.position + Vector3.up * 1.25f;
            var target = reward.position + Vector3.up * (.6f * .6f);
            var focus = Vector3.Lerp(origin, target, approach);
            var initial = origin + reward.forward * 5;
            // Reveal the Nano head-on. Only as the power list opens, split the
            // framing adjustment between a short slide and a pan. Limit both
            // angles to about 7 degrees even on ultrawide displays.
            float halfWidth = Mathf.Tan(view.fieldOfView * Mathf.Deg2Rad * .5f) * view.aspect;
            float pan = Mathf.SmoothStep(0, Mathf.Min(.12f, halfWidth * .15f), intro - 3.5f);
            var final = target + (reward.forward - reward.right * pan) * 2;
            var offset = Vector3.Lerp(initial, final, approach) - focus;
            offset = NativePlayerCamera.ResolveOffset(view, avatar, focus, offset);
            var direction = -reward.forward - reward.right * pan;
            view.transform.SetPositionAndRotation(focus + offset, Quaternion.LookRotation(direction, Vector3.up));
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

        internal void FollowPlayer(Camera view, Transform avatar, Vector3 focus, Vector3 offset, Quaternion rotation)
        {
            Restore();
            view.transform.SetPositionAndRotation(focus + NativePlayerCamera.ResolveOffset(view, avatar, focus, offset), rotation);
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
                // Liquid supports the player, but the lens can cross its surface.
                if (hit.collider is MeshCollider && hit.collider.gameObject.layer is
                    World.SurfaceInfection.WaterLayer or World.SurfaceInfection.FusionMatterLayer) continue;
                if (hit.collider.transform.IsChildOf(player)) continue;
                length = Mathf.Min(length, Mathf.Max(.05f, hit.distance - .05f));
            }
            return offset.normalized * length;
        }
    }
}
