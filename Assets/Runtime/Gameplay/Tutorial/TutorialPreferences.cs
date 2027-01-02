using FFOne.UI;
using Newtonsoft.Json.Linq;

namespace FFOne.Tutorial
{
    public sealed partial class TutorialController
    {
        Characters.PlayerContactShadow playerShadow;
        bool useContactShadows;
        internal bool UseFootIk { get; private set; }
        internal bool UseNpcFootIk { get; private set; }
        bool fixSkirt;
        bool showComputressHints = true;
        bool tutorialBalloons = true;
        bool tutorialAnimatedNanos = true, tutorialNpcMessagesInChat = true;
        float summonedNanoScale = 1;
        bool tutorialClock = true;
        bool tutorialChatTimestamp;
        bool faceMovement = true, hideIdleWeapon, headTracking, npcHeadTracking;
        float walkSpeed = NativePlayerMotor.WalkSpeed;
        UnityEngine.Vector2? tutorialChatSize;

        public void ApplyPreferences(JObject options, bool musicEnabled = true, float walkSpeed = NativePlayerMotor.WalkSpeed)
        {
            Russian = (string)options["text_locale"] == "ru";
            speedEffects.Configure(options);
            if (worldStream) worldStream.ApplyGraphics(options["graphics"]);
            if (projection) projection.ApplyGraphics(options["graphics"]);
            useContactShadows = (int?)options["graphics"]?["shadow"] == 0;
            UseFootIk = cameraInput.Admin && (bool?)options["display"]?["foot_ik"] == true;
            UseNpcFootIk = cameraInput.Admin && (bool?)options["display"]?["npc_foot_ik"] == true;
            fixSkirt = cameraInput.Admin && (bool?)options["display"]?["skirt_fix"] == true;
            if (avatar)
            {
                avatar.AdaptFeet = UseFootIk;
                avatar.FixSkirt = fixSkirt;
            }
            if (playerShadow) playerShadow.enabled = useContactShadows;
            foreach (var actor in actors.Values)
                if (actor && actor.ContactShadow) actor.ContactShadow.enabled = useContactShadows;
            showComputressHints = (bool?)options["display"]?["game_hint"] ?? true;
            journalNotice.NewTextOnly = (bool?)options["display"]?["journal_new_text_only"] ?? true;
            tutorialBalloons = (bool?)options["display"]?["balloon"] ?? true;
            tutorialAnimatedNanos = (bool?)options["display"]?["animated_nanos"] ?? true;
            summonedNanoScale = SettingsPreferences.NanoScale(options);
            if (companion) companion.SetSummonedScale(summonedNanoScale);
            tutorialClock = (bool?)options["display"]?["nanocom_clock"] ?? true;
            minimapDisk?.SetClockEnabled(tutorialClock);
            tutorialNpcMessagesInChat = (bool?)options["display"]?["npc_messages_in_chat"] ?? true;
            tutorialChatTimestamp = (bool?)options["display"]?["chat_timestamp"] ?? false;
            faceMovement = (bool?)options["display"]?["face_movement"] ?? true;
            headTracking = (bool?)options["display"]?["head_tracking"] == true;
            npcHeadTracking = (bool?)options["display"]?["npc_head_tracking"] == true;
            this.walkSpeed = walkSpeed;
            bool hideWeapon = (bool?)options["display"]?["hide_idle_weapon"] ?? false;
            if (hideIdleWeapon != hideWeapon)
            {
                hideIdleWeapon = hideWeapon;
                if (interacting != 0 && !IsCinematic) StopPlayerAction();
            }
            if (options["chat"] is JObject chat)
            {
                tutorialChatSize = new UnityEngine.Vector2((float)chat["width"], (float)chat["height"]);
                ApplyTutorialChatSize();
            }
            tutorialNanoHud?.SetAnimated(tutorialAnimatedNanos);
            VoiceRussian = (string)options["voice_locale"] == "ru";
            mouseSensitivity = (float?)options["input"]?["sensitivity"] / 5 ?? 1;
            padSensitivity = (float?)options["input"]?["pad_sensitivity"] ?? 5;
            invertPadY = (bool?)options["input"]?["pad_invert_y"] ?? false;
            invertMouseY = (bool?)options["input"]?["invert_y"] ?? false;
            avatarVoiceGain = FrontendController.AudioGain(options, "voice");
            if (voice) voice.volume = avatarVoiceGain;
            float effectsGain = FrontendController.AudioGain(options, "effects");
            if (sound) sound.volume = effectsGain;
            if (avatar) avatar.SetEffectsGain(effectsGain);
            ambientGain = FrontendController.AudioGain(options, "ambient");
            musicGain = musicEnabled ? FrontendController.AudioGain(options, "music") : 0;
            foreach (var loop in loops) if (loop) loop.volume = effectsGain;
            LayoutTutorialHud();
        }
    }
}
