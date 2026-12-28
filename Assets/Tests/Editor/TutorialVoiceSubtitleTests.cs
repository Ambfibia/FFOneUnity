using System.Linq;
using System.Reflection;
using FFOne.Content;
using FFOne.Tutorial;
using FFOne.UI;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class TutorialVoiceSubtitleTests
    {
        [UnityTest]
        public System.Collections.IEnumerator GuidanceWaitsWithinAnInstructionButStopsWhenThePlayerCompletesIt()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var host = new GameObject("Tutorial guidance test");
            var data = ScriptableObject.CreateInstance<TutorialContent>();
            var first = AudioClip.Create("first", 48000, 1, 24000, false);
            var next = AudioClip.Create("next", 48000, 1, 24000, false);
            try
            {
                host.AddComponent<AudioListener>();
                var source = host.AddComponent<AudioSource>();
                var tutorial = host.AddComponent<TutorialController>();
                tutorial.enabled = false;
                data.Audio = new[]
                {
                    new TutorialAudioDefinition { Cue = "first", English = first },
                    new TutorialAudioDefinition { Cue = "next", English = next },
                    new TutorialAudioDefinition { Cue = "Computress_Tut30", English = first },
                    new TutorialAudioDefinition { Cue = "Computress_Tut31", English = next }
                };
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var type = typeof(TutorialController);
                type.GetField("content", flags).SetValue(tutorial, data);
                type.GetField("voice", flags).SetValue(tutorial, source);
                tutorial.PlayVoice("first");
                yield return null;
                Assert.That(source.isPlaying, Is.True);
                type.GetMethod("PlayGuidance", flags).Invoke(tutorial, new object[] { "next", 0 });
                Assert.That(source.clip, Is.SameAs(first));
                source.Stop();
                Assert.That(tutorial.GuidanceVoiceFinished, Is.False, "A waiting line still owns the lesson.");
                type.GetMethod("TickAuxiliary", flags).Invoke(tutorial, new object[] { 0f });
                Assert.That(source.clip, Is.SameAs(next));

                type.GetProperty(nameof(TutorialController.Player)).SetValue(tutorial, host.transform);
                void SetStage(int chapter, int step) =>
                    type.GetMethod("SetStage", flags).Invoke(tutorial, new object[] { chapter, step, false });
                SetStage(3, 6);
                Assert.That(source.clip, Is.SameAs(next), "A different speaker should finish before the instruction.");
                source.Stop();
                type.GetMethod("TickAuxiliary", flags).Invoke(tutorial, new object[] { 0f });
                Assert.That(source.clip, Is.SameAs(first));
                SetStage(3, 7);
                Assert.That(source.isPlaying, Is.True, "The player still needs to select Journal after opening the menu.");
                type.GetField("journal", flags).SetValue(tutorial, true);
                type.GetMethod("Evaluate", flags).Invoke(tutorial, null);
                Assert.That(tutorial.Stage.Step, Is.EqualTo(8));
                Assert.That(source.clip, Is.SameAs(next), "The journal introduction must start immediately.");
                Assert.That(source.isPlaying, Is.True);
                SetStage(1, 0);
                Assert.That(source.isPlaying, Is.False, "A completed instruction continued into a silent step.");
                Assert.That(tutorial.GuidanceVoiceFinished, Is.True);
                Assert.That(tutorial.VoiceSubtitleText, Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(host);
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(next);
                Object.DestroyImmediate(data);
            }
            yield return new ExitPlayMode();
        }

        [TestCase("en")]
        [TestCase("ru")]
        public void EveryAcceptedVoiceIdentityResolvesASpeakerAndLocalizedDialogue(string language)
        {
            var state = new TutorialVoiceSubtitles();
            Assert.That(TutorialVoiceSubtitles.Cues.Count(), Is.EqualTo(87));
            foreach (string cue in TutorialVoiceSubtitles.Cues)
            {
                state.Play(cue.ToUpperInvariant(), language == "ru", key => LocalizationCatalog.Lookup(key, language));
                Assert.That(state.Text, Does.Contain(":"), cue);
                Assert.That(state.Text.StartsWith("content."), Is.False, cue);
                Assert.That(state.Remaining, Is.GreaterThan(0), cue);
                if (language == "ru") Assert.That(state.Text.Any(c => c >= 'А' && c <= 'я'), Is.True, cue);
            }
        }

        [Test]
        public void VoiceSubtitleExpiresReplacesAndRetainsLongLocalizedRecordings()
        {
            var state = new TutorialVoiceSubtitles();
            state.Play("Computress_Tut01", false, _ => "Speaker: first");
            state.Tick(4.9f); Assert.That(state.Text, Does.Contain("first"));
            state.Tick(.11f); Assert.That(state.Text, Is.Empty);
            state.Play("Btrcup_Tut01", true, _ => "ЛЮТИК: вторая", 4);
            state.Tick(2.5f); Assert.That(state.Text, Does.Contain("вторая"));
            state.Tick(1.5f); Assert.That(state.Text, Is.Empty);
            state.Play("Computress_Tut01", false, _ => "Speaker: first");
            state.Play("NumTwo_Tut01", false, _ => "must not resolve");
            Assert.That(state.Text, Is.Empty, "An audio-only VoiceOut clears the previous line.");
        }

        [TestCase("en")]
        [TestCase("ru")]
        public void ComputressGuidanceReachesLocalChatOnceWithNpcMessagesEnabled(string language)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var host = new GameObject("tutorial guidance chat");
            try
            {
                var owner = host.AddComponent<TutorialController>();
                var type = typeof(TutorialController);
                var history = new ScrollView();
                type.GetField("tutorialChatHistory", flags).SetValue(owner, history);
                type.GetField("content", flags).SetValue(owner, ContentAssets.Load<TutorialContent>("Tutorial/Content"));
                type.GetField("voice", flags).SetValue(owner, host.AddComponent<AudioSource>());
                var preferences = SettingsPreferences.Defaults();
                preferences["text_locale"] = language;
                preferences["display"]["npc_messages_in_chat"] = true;
                owner.ApplyPreferences(preferences);

                var eventScene = type.GetField("eventScene", flags);
                eventScene.SetValue(owner, true);
                owner.PlayVoice("Computress_tut01");
                eventScene.SetValue(owner, false);
                owner.PlayVoice("Computress_Tut02");
                Assert.That(owner.VoiceSubtitleText, Is.Not.Empty);
                Assert.That(owner.VoiceSubtitleVisible, Is.False, "Gameplay voice guidance belongs in chat.");
                owner.PlayVoice("computress_tut02");
                owner.PlayVoice("NumTwo_Tut02");
                Assert.That(history.contentContainer.childCount, Is.EqualTo(1));
                Assert.That(history.Q<Label>(className: "ff-chat-message").text, Is.EqualTo(
                    DexterShipTimeline.NormalizeSubtitle(LocalizationCatalog.Lookup("content.tutorial.scene.2.7", language))));

                preferences["display"]["npc_messages_in_chat"] = false;
                owner.ApplyPreferences(preferences);
                owner.PlayVoice("Computress_Tut03");
                Assert.That(history.contentContainer.childCount, Is.EqualTo(1));

                preferences["display"]["npc_messages_in_chat"] = true;
                owner.ApplyPreferences(preferences);
                type.GetProperty(nameof(TutorialController.Stage)).SetValue(owner, TutorialStages.Get(0, 1));
                eventScene.SetValue(owner, true);
                owner.PlayVoice("Computress_Tut01");
                owner.PlayVoice("computress_tut01");
                Assert.That(history.contentContainer.childCount, Is.EqualTo(2));
                Assert.That(history.contentContainer[1].Q<Label>(className: "ff-chat-message").text, Is.EqualTo(
                    DexterShipTimeline.NormalizeSubtitle(LocalizationCatalog.Lookup("content.tutorial.scene.2.1", language))));
            }
            finally { Object.DestroyImmediate(host); }
        }

        [Test]
        public void AuthoredAudioDispatchShowsDialogueWithoutReplacingLocationTitleAndVoiceOffClearsIt()
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var host = new GameObject("subtitle integration");
            TutorialCinematics playback = null;
            try
            {
                var owner = host.AddComponent<TutorialController>();
                var type = typeof(TutorialController);
                type.GetProperty(nameof(TutorialController.ViewCamera)).SetValue(owner, host.AddComponent<Camera>());
                type.GetProperty(nameof(TutorialController.Russian)).SetValue(owner, true);
                type.GetField("content", flags).SetValue(owner, ContentAssets.Load<TutorialContent>("Tutorial/Content"));
                type.GetField("voice", flags).SetValue(owner, host.AddComponent<AudioSource>());
                playback = new TutorialCinematics(owner);
                var dispatch = typeof(TutorialCinematics).GetMethod("Dispatch", flags);
                owner.Subtitle("tutorial.cinematic.tech_square_future");
                string location = (string)type.GetField("subtitle", flags).GetValue(owner);
                dispatch.Invoke(playback, new object[] { JObject.Parse("{\"type\":\"AudioCue\",\"cue\":\"Computress_tut01\",\"kind\":0}") });
                Assert.That(owner.VoiceSubtitleText, Does.Contain(":"));
                Assert.That(type.GetField("subtitle", flags).GetValue(owner), Is.EqualTo(location));
                Assert.That((bool)type.GetField("locationCaption", flags).GetValue(owner), Is.True);
                dispatch.Invoke(playback, new object[] { new JObject { ["type"] = "VoiceOff" } });
                Assert.That(owner.VoiceSubtitleText, Is.Empty);
            }
            finally { playback?.Dispose(); Object.DestroyImmediate(host); }
        }
    }
}
