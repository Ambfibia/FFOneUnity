using System.Linq;
using System.Reflection;
using FFOne.Content;
using FFOne.Tutorial;
using FFOne.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.Timeline;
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

        [TestCase(true)]
        [TestCase(false)]
        public void TimelineDialogueRespectsVoiceLocaleAndKeepsLocationTitleUntilSkip(bool dubbed)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var host = new GameObject("subtitle integration");
            var content = ContentAssets.Load<TutorialContent>("Tutorial/Content");
            var prefab = content.Cinematics.Single(stage => stage.Scene == TutorialScene.BasicMove);
            var stage = Object.Instantiate(prefab);
            var data = ScriptableObject.CreateInstance<TutorialContent>();
            var recording = AudioClip.Create("Alternate voice", 144000, 1, 24000, false);
            try
            {
                var owner = host.AddComponent<TutorialController>();
                var type = typeof(TutorialController);
                var original = content.Audio.Single(row => row.Cue == "Computress_Tut01");
                data.Audio = new[] { new TutorialAudioDefinition { Cue = original.Cue, English = original.English, Russian = recording } };
                var voice = host.AddComponent<AudioSource>();
                type.GetProperty(nameof(TutorialController.Russian)).SetValue(owner, true);
                type.GetProperty(nameof(TutorialController.VoiceRussian)).SetValue(owner, dubbed);
                type.GetField("content", flags).SetValue(owner, data);
                type.GetField("voice", flags).SetValue(owner, voice);
                var timeline = (TimelineAsset)stage.Director.playableAsset;
                var dialogue = timeline.GetOutputTracks().OfType<AudioTrack>()
                    .Single(track => stage.Director.GetGenericBinding(track) == stage.Dialogue);
                stage.PrepareAudio(owner);
                Assert.That(stage.HasVoice, Is.True);
                Assert.That(stage.Director.GetGenericBinding(dialogue), Is.Null);
                Assert.That(prefab.Director.GetGenericBinding(dialogue), Is.SameAs(prefab.Dialogue));
                Assert.That(stage.NextVoiceBoundary(timeline.duration), Is.EqualTo(1));
                owner.Subtitle("tutorial.cinematic.tech_square_future");
                string location = (string)type.GetField("subtitle", flags).GetValue(owner);
                stage.PresentAudio(.9);
                Assert.That(voice.clip, Is.Null);
                stage.PresentAudio(1);
                Assert.That(voice.clip, Is.SameAs(dubbed ? recording : original.English));
                Assert.That(stage.NextVoiceBoundary(timeline.duration), Is.EqualTo(8.15).Within(.0001));
                Assert.That(owner.VoiceSubtitleText, Does.Contain(":"));
                Assert.That(owner.VoiceSubtitleRemaining, Is.EqualTo(dubbed ? 6 : 5));
                owner.TickVoiceSubtitles(1);
                stage.PresentAudio(1);
                Assert.That(owner.VoiceSubtitleRemaining, Is.EqualTo(dubbed ? 5 : 4), "A repeated sample must not restart dialogue.");
                Assert.That(type.GetField("subtitle", flags).GetValue(owner), Is.EqualTo(location));
                Assert.That((bool)type.GetField("locationCaption", flags).GetValue(owner), Is.True);
                stage.ReleaseAudio(true);
                Assert.That(owner.VoiceSubtitleText, Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(stage.gameObject);
                Object.DestroyImmediate(host);
                Object.DestroyImmediate(data);
                Object.DestroyImmediate(recording);
            }
        }

        [TestCase(TutorialScene.InfectionC, "Nano_Creation", 1.5, false)]
        [TestCase(TutorialScene.NanoPowerA, "Explosion_01", 4, false)]
        [TestCase(TutorialScene.NanoPowerA, "Collapse_Tower", 4, false)]
        [TestCase(TutorialScene.NanoPowerA, "RumbleQuake_LOOP", 0, true)]
        public void ManualTimelineSchedulesEffectsOnTheirBoundSources(TutorialScene scene, string name, double start, bool loop)
        {
            var host = new GameObject("Cinematic sound");
            try
            {
                var owner = host.AddComponent<TutorialController>();
                var sound = host.AddComponent<AudioSource>();
                sound.volume = .4f;
                typeof(TutorialController).GetField("sound", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(owner, sound);
                var prefab = ContentAssets.Load<TutorialContent>("Tutorial/Content").Cinematics.Single(s => s.Scene == scene);
                var stage = Object.Instantiate(prefab, host.transform);
                var cue = stage.Timeline.GetOutputTracks().OfType<AudioTrack>().SelectMany(t => t.GetClips())
                    .Single(c => c.displayName == name && System.Math.Abs(c.start - start) < .001);
                var track = cue.GetParentTrack();
                var source = (AudioSource)stage.Director.GetGenericBinding(track);
                stage.PrepareAudio(owner);
                Assert.That(stage.Director.GetGenericBinding(track), Is.Null);
                Assert.That(prefab.Director.GetGenericBinding(track), Is.Not.Null);
                if (start > 0) stage.PresentAudio(start - .01);
                Assert.That(source.clip, Is.Null);
                stage.PresentAudio(start);
                Assert.That(source.clip, Is.SameAs(((AudioPlayableAsset)cue.asset).clip));
                Assert.That(source.loop, Is.EqualTo(loop));
                Assert.That(source.volume, Is.EqualTo(.4f).Within(.0001f));
                sound.volume = .2f;
                stage.PresentAudio(start + .1);
                Assert.That(source.volume, Is.EqualTo(.2f).Within(.0001f));
                stage.ReleaseAudio(true);
                Assert.False(source.isPlaying);
            }
            finally { Object.DestroyImmediate(host); }
        }

        [TestCase(TutorialScene.InfectionC, 33.4, 47.9, true)]
        [TestCase(TutorialScene.NanoPowerA, 0, 13.5, false)]
        [TestCase(TutorialScene.NanoPowerB, 16.65, 40.65, false)]
        public void TimelineLoopExtentAndOwnershipMatchTheFollowingLesson(TutorialScene scene, double start, double end, bool persistent)
        {
            var stage = ContentAssets.Load<TutorialContent>("Tutorial/Content").Cinematics.Single(s => s.Scene == scene);
            var timeline = (TimelineAsset)stage.Director.playableAsset;
            var loop = timeline.GetOutputTracks().OfType<AudioTrack>().SelectMany(t => t.GetClips())
                .Single(c => ((AudioPlayableAsset)c.asset).loop);
            Assert.That(loop.start, Is.EqualTo(start).Within(.0001));
            Assert.That(loop.end, Is.EqualTo(end).Within(.0001));
            var source = stage.Director.GetGenericBinding(loop.GetParentTrack());
            Assert.That(source, Is.InstanceOf<AudioSource>());
            Assert.That(source == stage.PersistentLoop, Is.EqualTo(persistent));
        }
    }
}
