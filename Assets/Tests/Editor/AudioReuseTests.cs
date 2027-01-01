using System.Collections.Generic;
using FFOne.Content;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class AudioReuseTests
    {
        GameObject owner;
        AudioClip first, second;

        [SetUp]
        public void SetUp()
        {
            owner = new GameObject("Audio owner");
            first = AudioClip.Create("First", 8000, 1, 8000, false);
            second = AudioClip.Create("Second", 8000, 1, 8000, false);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(owner);
            Object.DestroyImmediate(first);
            Object.DestroyImmediate(second);
        }

        [Test]
        public void OverlappingShotsUseDistinctEmittersAndReleaseTheirClips()
        {
            NativeCombatEffect.PlayWorldSound(owner.transform, first, Vector3.up, .7f, false, .9f);
            NativeCombatEffect.PlayWorldSound(owner.transform, second, Vector3.left, .2f, true, 1.1f);
            var audio = owner.GetComponent<OneShotAudio>();
            var sources = owner.GetComponentsInChildren<AudioSource>();
            Assert.AreEqual(2, sources.Length);
            Assert.AreEqual(2, audio.ActiveCount);
            Assert.AreEqual(1, sources[0].spatialBlend);
            Assert.AreEqual(0, sources[1].spatialBlend);
            Assert.AreEqual(Vector3.up, sources[0].transform.position);
            Assert.AreEqual(Vector3.left, sources[1].transform.position);
            Assert.AreEqual("SFX", sources[1].outputAudioMixerGroup.name);
            foreach (var source in sources) source.Stop();
            LifecycleTest.Invoke(audio, "LateUpdate");
            Assert.AreEqual(0, audio.ActiveCount);
            foreach (var source in sources)
            {
                Assert.IsNull(source.clip);
                Assert.False(source.enabled);
            }

            for (int i = 0; i < 10; i++)
            {
                NativeCombatEffect.PlayWorldSound(owner.transform, second, Vector3.forward, .4f, true, 1);
                var reused = System.Array.Find(sources, s => s.enabled);
                Assert.True(reused);
                Assert.AreSame(second, reused.clip);
                Assert.AreEqual(Vector3.forward, reused.transform.position);
                Assert.AreEqual(.4f, reused.volume, .001f);
                Assert.AreEqual(1, reused.pitch, .001f);
                Assert.AreEqual(0, reused.spatialBlend);
                LifecycleTest.Invoke(audio, "OnDisable");
                Assert.AreEqual(0, audio.ActiveCount);
                Assert.IsNull(reused.clip);
            }
            Assert.AreEqual(2, owner.transform.childCount);
        }

        [Test]
        public void CenteredVoiceRetainsItsBusAcrossReleases()
        {
            using var pool = GameAudio.CreatePool(owner.transform, AudioBus.Voice, centered: true);
            var source = pool.Get();
            source.clip = first;
            pool.Release(source);
            var next = pool.Get();
            Assert.AreSame(source, next);
            Assert.IsNull(next.clip);
            Assert.AreEqual("Voice", next.outputAudioMixerGroup.name);
            Assert.AreEqual(0, next.spatialBlend);
            Assert.AreEqual(0, next.dopplerLevel);
            pool.Release(next);
        }

        [Test]
        public void InventoryAndEngineKeepIndependentLoopsAndResetPitchOnRemount()
        {
            var menu = GameAudio.PlayLoop(owner, null, first, .7f, AudioBus.UI);
            var engine = GameAudio.PlayLoop(owner, null, second, .3f);
            engine.pitch = 1.3f;
            GameAudio.StopLoop(menu);
            Assert.False(menu.loop);
            Assert.IsNull(menu.clip);
            Assert.AreSame(second, engine.clip);
            GameAudio.StopLoop(engine);
            Assert.AreSame(menu, GameAudio.PlayLoop(owner, menu, first, .2f, AudioBus.UI));
            Assert.AreSame(engine, GameAudio.PlayLoop(owner, engine, first, .6f));
            Assert.AreEqual("UI", menu.outputAudioMixerGroup.name);
            Assert.AreEqual("SFX", engine.outputAudioMixerGroup.name);
            Assert.AreEqual(1, engine.pitch, .001f);
            Assert.AreEqual(2, owner.GetComponents<AudioSource>().Length);
        }

        [Test]
        public void TutorialDeduplicatesLoopCuesAndReusesStoppedSlots()
        {
            var loops = new List<AudioSource>();
            GameAudio.PlayLoop(owner, loops, first, 1, unique: true);
            GameAudio.PlayLoop(owner, loops, first, 1, unique: true);
            Assert.AreEqual(1, loops.Count);
            GameAudio.PlayLoop(owner, loops, second, 1, unique: true);
            Assert.AreEqual(2, loops.Count);
            foreach (var loop in loops) GameAudio.StopLoop(loop);
            GameAudio.PlayLoop(owner, loops, second, .2f, unique: false);
            GameAudio.PlayLoop(owner, loops, second, .3f, unique: false);
            Assert.AreEqual(2, owner.GetComponents<AudioSource>().Length);
            Assert.True(loops.TrueForAll(loop => loop.loop && loop.clip == second));
        }
    }
}
