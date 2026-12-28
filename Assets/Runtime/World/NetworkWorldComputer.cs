using FFOne.Content;
using FFOne.Tutorial;
using FFOne.UI;
using UnityEngine;

namespace FFOne.World
{
    public sealed partial class NetworkWorldController
    {
        internal bool FullUiRequested { get; set; }
        internal bool InventoryLoopRequested { get; set; }
        AudioSource computerLoop;
        internal bool CanUseComputer => Player && !playerDead && !Riding && !Ziplining && !Sliding &&
            !UsingLauncher && nanoDashTime <= 0 && !Buffs.Has(10) && !Buffs.Has(11) && surface != NativePlayerMotor.Surface.Water;

        void UpdateComputer()
        {
            if (!avatar) return;
            avatar.SetComputerPresentation(FullUiRequested && CanUseComputer, View);
            // SoundUtil.PlayUIModeSound is local and belongs to the window, independently of the pose.
            if (!InventoryLoopRequested || playerDead)
            {
                StopComputerLoop();
                return;
            }
            if (!computerLoop)
            {
                computerLoop = Player.gameObject.AddComponent<AudioSource>();
                computerLoop.playOnAwake = false;
                computerLoop.loop = true;
                computerLoop.spatialBlend = 0;
                computerLoop.clip = ContentAssets.Load<AudioClip>("audio/sfx/ui/invenlooping");
                computerLoop.volume = .7f * FrontendController.AudioGain(Preferences, "effects");
                computerLoop.Play();
            }
            else computerLoop.volume = .7f * FrontendController.AudioGain(Preferences, "effects");
        }

        void StopComputerLoop()
        {
            if (!computerLoop) return;
            computerLoop.Stop();
            Destroy(computerLoop);
            computerLoop = null;
        }

        void ClearComputer()
        {
            FullUiRequested = false;
            InventoryLoopRequested = false;
            StopComputerLoop();
            if (avatar) avatar.ClearComputer();
        }
    }
}

namespace FFOne.Content
{
    public sealed partial class NativeAvatarPreview
    {
        internal int ComputerId { get; private set; }
        internal GameObject ComputerEffect { get; private set; }
        TutorialEffectAssets computerAssets;
        Camera computerCamera;
        string computerPose;

        internal void SetComputerPresentation(bool visible, Camera camera)
        {
            if (!visible || !IsReady)
            {
                if (ComputerId != 0) ClearComputer();
                return;
            }

            string pose = LocomotionClip("inven");
            if (pose != computerPose)
            {
                ClearComputer();
                CancelEmote();
                playerAnimation.CancelUpperMotion();
                computerPose = pose;
                computerCamera = camera;
                ComputerId = pose switch { "board_inven" => 833, "scooter_inven" => 834, _ => 425 };
                SetWeaponVisible(false);
                PlayLocomotion("inven");
            }
        }

        void TickComputer()
        {
            if (ComputerId == 0 || ComputerEffect || !playerAnimation) return;
            // CharacterSelection's particle event is timed from clip entry, including the crossfade.
            var animator = playerAnimation.Animator;
            var state = animator.IsInTransition(0) ? animator.GetNextAnimatorStateInfo(0) : animator.GetCurrentAnimatorStateInfo(0);
            if (state.shortNameHash != Animator.StringToHash(computerPose) ||
                state.normalizedTime * playerAnimation.Duration(computerPose) < (ComputerId == 425 ? .25f : .3f)) return;

            computerAssets = TutorialEffectAssets.Load(ComputerId, null, worldShader: true, defaultModel: true);
            ComputerEffect = new GameObject("NanoCom ES" + ComputerId);
            ComputerEffect.transform.SetParent(transform, false);
            ComputerEffect.AddComponent<TutorialEffectPlayback>().Initialize(computerAssets, 1, computerCamera, true);
        }

        internal void ClearComputer()
        {
            if (ComputerId == 0) return;
            ComputerId = 0;
            computerPose = null;
            computerCamera = null;
            if (ComputerEffect)
            {
                ComputerEffect.SetActive(false);
                Release(ComputerEffect);
                ComputerEffect = null;
            }
            computerAssets?.Dispose();
            computerAssets = null;
            SetWeaponVisible(PersonalVehicleId == 0 && !ziplinePresentation && !launcherPresentation && skywayModel == null && !HasActiveEmote);
        }
    }
}
