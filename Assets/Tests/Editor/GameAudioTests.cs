using System.Collections;
using System.Linq;
using FFOne.Content;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.TestTools;

namespace FFOne.Tests
{
    public sealed class GameAudioTests
    {
        [Test]
        public void CenteredNpcAndNanoSourcesKeepTheirMixerRoutingWithoutCameraEffects()
        {
            var owner = new GameObject("Centered actor sound");
            try
            {
                foreach (var bus in new[] { AudioBus.Voice, AudioBus.SFX })
                {
                    var source = GameAudio.AddCenteredSource(owner, bus);
                    Assert.That(source.outputAudioMixerGroup.name, Is.EqualTo(bus.ToString()));
                    Assert.That(source.spatialBlend, Is.Zero);
                    Assert.That(source.dopplerLevel, Is.Zero);
                }
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [Test]
        public void SourcesUseThePublishedMixerAndUiIsASubgroupOfEffects()
        {
            var mixer = Resources.Load<AudioMixer>("FFOneAudio");
            Assert.True(mixer);
            Assert.True(mixer.GetFloat("MasterVolume", out _));
            var owner = new GameObject("Audio routing");
            try
            {
                var effects = GameAudio.AddSource(owner);
                Assert.That(effects.outputAudioMixerGroup.name, Is.EqualTo("SFX"));
                var routes = new[]
                {
                    (AudioBus.SFX, "Master/SFX"),
                    (AudioBus.UI, "Master/SFX/UI"),
                    (AudioBus.Voice, "Master/Voice"),
                    (AudioBus.Ambience, "Master/Ambience"),
                    (AudioBus.Music, "Master/Music")
                };
                foreach (var (bus, path) in routes)
                {
                    var group = mixer.FindMatchingGroups(path).Single(g => g.name == bus.ToString());
                    var source = GameAudio.AddSource(owner, bus);
                    Assert.False(source.playOnAwake, path);
                    Assert.That(source.outputAudioMixerGroup, Is.SameAs(group), path);
                    Assert.That(source.outputAudioMixerGroup.audioMixer, Is.SameAs(mixer), path);
                }
            }
            finally { Object.DestroyImmediate(owner); }
        }
    }

    public sealed class GameAudioPlaybackTests
    {
        [UnityTest]
        public IEnumerator MasterGainIsAppliedOnceAndMuteIsExact()
        {
            yield return new EnterPlayMode();
            yield return null;
            var mixer = Resources.Load<AudioMixer>("FFOneAudio");
            float listener = AudioListener.volume;
            try
            {
                GameAudio.SetMasterGain(.5f);
                yield return null;
                Assert.True(mixer.GetFloat("MasterVolume", out float half));
                Assert.That(half, Is.EqualTo(-6.0206f).Within(.001f));
                Assert.That(AudioListener.volume, Is.EqualTo(1));
                GameAudio.SetMasterGain(0);
                Assert.That(AudioListener.volume, Is.Zero);
                GameAudio.SetMasterGain(1);
                yield return null;
                Assert.That(AudioListener.volume, Is.EqualTo(1));
                Assert.True(mixer.GetFloat("MasterVolume", out float full));
                Assert.That(full, Is.Zero.Within(.001f));
            }
            finally
            {
                mixer.ClearFloat("MasterVolume");
                AudioListener.volume = listener;
            }
            yield return new ExitPlayMode();
        }
    }
}
