using System.Collections;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using NUnit.Framework;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.TestTools;

namespace FFOne.Tests
{
    public sealed class AvatarAndNpcLifecycleTests
    {
        const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

        [UnityTest]
        public IEnumerator DisablingAvatarStopsOnlyItsAudioAndRejectsLateDanceReplies()
        {
            yield return new EnterPlayMode();
            var host = new GameObject("Avatar audio");
            var clip = AudioClip.Create("Silent loop", 8000, 1, 8000, false);
            try
            {
                var avatar = host.AddComponent<NativeAvatarPreview>();
                void Set(string name, object value) =>
                    typeof(NativeAvatarPreview).GetField(name, PrivateInstance).SetValue(avatar, value);
                AudioSource StartLoop()
                {
                    var source = host.AddComponent<AudioSource>();
                    source.playOnAwake = false;
                    source.clip = clip;
                    source.loop = true;
                    source.Play();
                    Assert.True(source.isPlaying);
                    return source;
                }

                var unrelated = StartLoop();
                var music = StartLoop();
                Set("danceMusic", music);
                Set("emoteCode", 31);
                string[] voices = { "avatarVoice", "reactionVoice", "damageVoice", "emoteVoice", "contactSound" };
                foreach (var voice in voices) Set(voice, StartLoop());
                void Send(bool repeat) =>
                    avatar.SendEmoteAsync(31, repeat, _ => Task.CompletedTask).GetAwaiter().GetResult();
                Send(true);
                Send(false);

                avatar.enabled = false;
                Assert.False(avatar.HasActiveEmote);
                Assert.IsNull(music.clip);
                foreach (var source in host.GetComponents<AudioSource>())
                    Assert.AreEqual(source == unrelated, source.isPlaying);
                avatar.enabled = true;
                Assert.False(music.isPlaying);
                Send(false);
                Assert.False(avatar.AcceptEmoteReply(31, out _));
                Assert.False(avatar.AcceptEmoteReply(31, out _));
                Assert.True(avatar.AcceptEmoteReply(31, out _));

                Set("emoteCode", 31);
                music.clip = clip;
                music.Play();
                Assert.True(music.isPlaying);
                host.SetActive(false);
                host.SetActive(true);
                Assert.False(avatar.HasActiveEmote);
                Assert.False(music.isPlaying);
                Assert.IsNull(music.clip);
                Assert.AreSame(clip, unrelated.clip);
            }
            finally
            {
                Object.DestroyImmediate(host);
                Object.DestroyImmediate(clip);
            }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator NpcEffectLoadsExpireOnMotionRestartChangeAndDisable()
        {
            yield return new EnterPlayMode();
            var host = new GameObject("NPC effects");
            var graph = new AnimatorController();
            var machine = new AnimatorStateMachine();
            var rest = new AnimationClip { name = "Motion.Rest" };
            var ready = new AnimationClip { name = "Motion.ready (Loop)" };
            var idleMotion = new AnimationClip { name = "idle" };
            var readyMotion = new AnimationClip { name = "ready (Loop)" };
            var idleState = new AnimatorState { name = "Rest", motion = rest };
            var readyState = new AnimatorState { name = "ready (Loop)", motion = ready };
            AnimatorOverrideController controller = null;
            try
            {
                machine.states = new[]
                {
                    new ChildAnimatorState { state = idleState },
                    new ChildAnimatorState { state = readyState }
                };
                machine.defaultState = idleState;
                graph.AddLayer(new AnimatorControllerLayer { name = NativeNpcAnimator.Layer, stateMachine = machine });
                graph.AddParameter(NativeNpcAnimator.SpeedParameter, AnimatorControllerParameterType.Float);
                graph.AddParameter("ReturnToReady", AnimatorControllerParameterType.Bool);
                graph.AddParameter("Immediate", AnimatorControllerParameterType.Bool);
                graph.AddParameter("Rest", AnimatorControllerParameterType.Trigger);
                graph.AddParameter("Ready", AnimatorControllerParameterType.Trigger);
                controller = new AnimatorOverrideController(graph) { [rest] = idleMotion, [ready] = readyMotion };
                var npc = host.AddComponent<NativeNpcAnimator>();
                npc.Animator.runtimeAnimatorController = controller;
                var effectToken = typeof(NativeNpcAnimator).GetMethod("EffectToken", PrivateInstance);
                CancellationToken Pending(int layer) =>
                    (CancellationToken)effectToken.Invoke(npc, new object[] { layer });

                Assert.True(npc.Play("idle", false));
                var idle = Pending(0);
                var overlay = Pending(1);
                Assert.True(npc.Play("idle", false));
                Assert.False(idle.IsCancellationRequested);
                Assert.True(npc.Play("idle", false, restart: true));
                Assert.True(idle.IsCancellationRequested);
                var restarted = Pending(0);
                Assert.False(restarted.IsCancellationRequested);
                Assert.True(npc.Play("ready", true));
                Assert.True(restarted.IsCancellationRequested);
                Assert.False(overlay.IsCancellationRequested);

                var readyLoad = Pending(0);
                npc.enabled = false;
                npc.enabled = true;
                Assert.True(readyLoad.IsCancellationRequested);
                Assert.True(overlay.IsCancellationRequested);
                var current = Pending(0);
                Assert.False(current.IsCancellationRequested);
                host.SetActive(false);
                host.SetActive(true);
                Assert.True(current.IsCancellationRequested);
                Assert.False(Pending(0).IsCancellationRequested);
            }
            finally
            {
                Object.DestroyImmediate(host);
                if (controller) Object.DestroyImmediate(controller);
                Object.DestroyImmediate(graph);
                Object.DestroyImmediate(machine);
                Object.DestroyImmediate(idleState);
                Object.DestroyImmediate(readyState);
                Object.DestroyImmediate(rest);
                Object.DestroyImmediate(ready);
                Object.DestroyImmediate(idleMotion);
                Object.DestroyImmediate(readyMotion);
            }
            yield return new ExitPlayMode();
        }
    }
}
