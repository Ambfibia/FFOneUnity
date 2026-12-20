using FFOne.UI;
using Newtonsoft.Json.Linq;

namespace FFOne.Tutorial
{
    public sealed partial class TutorialController
    {
        bool allCharacterShadows;
        bool showComputressHints = true;
        bool tutorialBalloons = true;
        bool tutorialAnimatedNanos = true, tutorialNpcMessagesInChat = true;

        public void ApplyPreferences(JObject options, bool musicEnabled = true)
        {
            Russian = (string)options["text_locale"] == "ru";
            if (worldStream) worldStream.ApplyGraphics(options["graphics"]);
            allCharacterShadows = (int?)options["graphics"]?["shadow"] == 1;
            foreach (var actor in actors.Values)
                if (actor && actor.ContactShadow) actor.ContactShadow.enabled = allCharacterShadows;
            showComputressHints = (bool?)options["display"]?["game_hint"] ?? true;
            tutorialBalloons = (bool?)options["display"]?["balloon"] ?? true;
            tutorialAnimatedNanos = (bool?)options["display"]?["animated_nanos"] ?? true;
            tutorialNpcMessagesInChat = (bool?)options["display"]?["npc_messages_in_chat"] ?? true;
            tutorialNanoHud?.SetAnimated(tutorialAnimatedNanos);
            VoiceRussian = (string)options["voice_locale"] == "ru";
            mouseSensitivity = (float?)options["input"]?["sensitivity"] / 5 ?? 1;
            padSensitivity = (float?)options["input"]?["pad_sensitivity"] ?? 5;
            invertPadY = (bool?)options["input"]?["pad_invert_y"] ?? false;
            invertMouseY = (bool?)options["input"]?["invert_y"] ?? false;
            avatarVoiceGain = FrontendController.AudioGain(options, "voice");
            if (voice) voice.volume = avatarVoiceGain;
            if (sound) sound.volume = FrontendController.AudioGain(options, "effects");
            ambientGain = FrontendController.AudioGain(options, "ambient");
            musicGain = musicEnabled ? FrontendController.AudioGain(options, "music") : 0;
            foreach (var loop in loops) if (loop) loop.volume = FrontendController.AudioGain(options, "effects");
            LayoutTutorialHud();
        }
    }
}
