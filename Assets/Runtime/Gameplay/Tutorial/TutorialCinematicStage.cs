using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace FFOne.Tutorial
{
    [Serializable]
    public sealed class TutorialCastMember
    {
        public int ActorId, NpcType;
        public Transform Mark;
        public GameObject Model;
        public bool KeepOnExit;
        public string ExitMotion;
        [Tooltip("Leave empty to remove this actor on skip.")]
        public Transform SkipMark;
        public string SkipMotion;

        [NonSerialized] internal TutorialActor Actor;
        [NonSerialized] internal Pose ExitPose;
    }

    [RequireComponent(typeof(PlayableDirector))]
    public sealed partial class TutorialCinematicStage : MonoBehaviour
    {
        public TutorialScene Scene;
        public PlayableDirector Director;
        public Camera Shot;
        public Transform Focus, ExitLookAt;
        [Min(0)] public float CameraCollisionRadius;
        public TutorialCastMember[] Cast = Array.Empty<TutorialCastMember>();
        public Transform PlayerStart, PlayerOnSkip;
        public Animator PreviewPlayer;
        public bool HidePlayer;
        public bool MovePlayer, TurnPlayer, FaceActor;
        public AudioSource Music;
        [Range(0, 1)] public float Bars, Fade;
        public bool ShowHud, Pan, ExitOpaque;
        public float PanSeconds;
        public bool EquipWeapon, EquipNano, DismissNano;
        public bool WeaponOnSkip, NanoOnSkip;
        public string Caption;
        [Range(0, 1)] public float Opacity, Characters;
        public string Pointer;
        public bool ShowPointer;

        public TimelineAsset Timeline => Director ? Director.playableAsset as TimelineAsset : null;
        TutorialController owner;
        NativePlayerAnimator player;
        readonly List<(Animator Target, RuntimeAnimatorController Controller)> gameplayControllers = new();
        TimelineClip[] motions = Array.Empty<TimelineClip>();
        TimelineClip playing;
        Renderer[] hidden;
        float originalFov;
        bool turned, equipped, awarded, dismissed, captionVisible;
        Vector3 lastPosition;
        bool moved;

        internal void Begin(TutorialController controller)
        {
            if (!Timeline || !Shot || !PlayerStart || Cast.Any(c => !c.Mark || !c.Model))
                throw new InvalidOperationException("Incomplete cinematic bindings on " + name);

            owner = controller;
            originalFov = owner.ViewCamera.fieldOfView;
            owner.EnterCinematicStage();
            PrepareAudio(controller);
            PrepareEffects(controller);
            player = owner.Player.GetComponentInChildren<NativePlayerAnimator>(true);
            if (PreviewPlayer)
            {
                // In game the avatar's animation profile resolves each motion for
                // the player's skeleton and retains the selected body proportions.
                motions = Timeline.GetOutputTracks().OfType<AnimationTrack>()
                    .Where(t => !t.mutedInHierarchy && Director.GetGenericBinding(t) == PreviewPlayer)
                    .SelectMany(t => t.GetClips()).OrderBy(c => c.start).ToArray();
                PreviewPlayer.gameObject.SetActive(false);
            }
            if (HidePlayer)
            {
                hidden = owner.Player.GetComponentsInChildren<Renderer>(true).Where(r => r.enabled).ToArray();
                foreach (var renderer in hidden) renderer.enabled = false;
            }
            foreach (var member in Cast) owner.PrepareCast(member);
            PlayTimeline();
            Present(0);
        }

        internal void PlayTimeline()
        {
            // PrepareCast indexes the original controllers and binds clip events first.
            // A controller left on a manually evaluated track can write its idle pose
            // in Unity's animation pass after Update, before the camera sees the shot.
            foreach (var track in Timeline.GetOutputTracks().OfType<AnimationTrack>())
            {
                if (track.mutedInHierarchy || Director.GetGenericBinding(track) is not Animator target ||
                    !target || target == PreviewPlayer || !target.runtimeAnimatorController) continue;
                gameplayControllers.Add((target, target.runtimeAnimatorController));
                target.runtimeAnimatorController = null;
            }
            Director.timeUpdateMode = DirectorUpdateMode.Manual;
            Director.extrapolationMode = DirectorWrapMode.Hold;
            Director.Play();
            Director.playableGraph.Evaluate(0);
        }

        internal void StopTimeline()
        {
            Director.Stop();
            foreach (var (target, controller) in gameplayControllers)
                if (target) target.runtimeAnimatorController = controller;
            gameplayControllers.Clear();
        }

        internal void Present(float delta)
        {
            owner.TickVoiceSubtitles(delta);
            foreach (var member in Cast) owner.UpdateCast(member);

            PresentPlayer(delta);
            var view = owner.ViewCamera;
            var eye = Shot.transform.position;
            if (Focus) eye = owner.ConstrainCinematicCamera(eye, Focus.position, CameraCollisionRadius);
            var rotation = Focus && eye != Shot.transform.position && eye != Focus.position
                ? Quaternion.LookRotation(Focus.position - eye) : Shot.transform.rotation;
            view.transform.SetPositionAndRotation(eye, rotation);
            view.fieldOfView = Shot.fieldOfView;
            owner.PresentCinematicOverlay(this);
            if (Pan) owner.PanPlayer?.Seek(PanSeconds);
            else if (owner.PanPlayer?.Active == true) owner.PanPlayer.Stop();
            if ((Characters > 0) != captionVisible)
            {
                captionVisible = Characters > 0;
                owner.Subtitle(captionVisible ? Caption : "");
            }
            if (captionVisible)
            {
                owner.SetSubtitleOpacity(Opacity);
                owner.SetSubtitleProgress(Characters);
            }
            PresentAudio(Director.time);
            PresentEffects(Director.time);
        }

        void PresentPlayer(float delta)
        {
            if (MovePlayer && (!moved || lastPosition != PlayerStart.position))
            {
                lastPosition = PlayerStart.position;
                owner.WarpPlayer(lastPosition);
                moved = true;
            }
            owner.StepCinematicPlayer(delta);
            if (TurnPlayer) owner.FacePlayer(PlayerStart.rotation);
            if (FaceActor && !turned)
            {
                owner.FacePlayer(TutorialController.Heading(owner.Player.position, Cast[0].Mark.position, owner.Player.rotation));
                turned = true;
            }
            if (player)
            {
                TimelineClip current = null;
                foreach (var motion in motions)
                {
                    if (motion.start > Director.time + .000001) break;
                    if (motion.end > Director.time && motion.animationClip) current = motion;
                }
                if (current != playing)
                {
                    playing = current;
                    player.Play(current == null ? "stand1" : NativePlayerAnimator.MotionName(current.animationClip), true);
                }
            }
            if (EquipNano && !awarded) { owner.EquipCinematicNano(); awarded = true; }
            if (EquipWeapon && !equipped) { owner.EquipCinematicWeapon(); equipped = true; }
            if (DismissNano && !dismissed) { owner.DismissCinematicNano(); dismissed = true; }
        }

        internal void Release(bool skipped, bool resume)
        {
            if (!owner) return;
            // Stop restores the animated transforms. Capture the actual final
            // marks before returning the surviving objects to the streamed world.
            foreach (var member in Cast)
            {
                var mark = skipped && member.SkipMark ? member.SkipMark : member.Mark;
                member.ExitPose = new Pose(mark.position, mark.rotation);
            }
            StopTimeline();
            ReleaseEffects(skipped);
            ReleaseAudio(skipped);
            owner.PanPlayer?.Release();
            if (captionVisible) owner.Subtitle("");
            if (hidden != null)
                foreach (var renderer in hidden)
                    if (renderer) renderer.enabled = true;
            foreach (var member in Cast) owner.ReleaseCast(member, skipped, resume);
            if (resume && skipped)
            {
                if (PlayerOnSkip) owner.WarpPlayer(PlayerOnSkip.position);
                if (WeaponOnSkip && !equipped) owner.EquipCinematicWeapon();
                if (NanoOnSkip && !awarded) owner.EquipCinematicNano();
            }
            if (player)
            {
                player.ResetLocomotion();
                player.Play("stand1");
            }
            var view = owner.ViewCamera;
            if (view)
            {
                view.fieldOfView = originalFov;
                if (resume && !skipped && ExitLookAt) view.transform.LookAt(ExitLookAt);
            }
            owner.LeaveCinematicStage(resume && ExitOpaque);
            owner = null;
        }
    }
}
