using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using FFOne.Tutorial;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class TutorialNativeTimelineTests
    {
        static IEnumerable<TutorialScene> Scenes => TutorialStages.All
            .Select(step => step.Scene).Where(scene => scene != TutorialScene.None).Distinct();

        [UnityTest]
        public System.Collections.IEnumerator ManualShotKeepsTheSkillPoseThroughThePlayerLoop()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            yield return new EnterPlayMode();
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Cinematics/Tutorial/NanoPowerA2Stage.prefab");
            var stage = Object.Instantiate(prefab).GetComponent<TutorialCinematicStage>();
            try
            {
                var model = stage.Cast.Single().Model.GetComponentInChildren<NativeNpcAnimator>();
                model.Animator.fireEvents = false;
                var controller = model.Animator.runtimeAnimatorController;
                Assert.That(controller, Is.Not.Null);
                var bones = model.GetComponentInChildren<SkinnedMeshRenderer>().bones;
                foreach (var track in stage.Timeline.GetOutputTracks().OfType<AudioTrack>())
                    stage.Director.ClearGenericBinding(track);

                stage.PlayTimeline();
                var initial = bones.Select(bone => bone.localRotation).ToArray();
                yield return null;
                stage.Director.playableGraph.Evaluate(3.35f);
                var skill = bones.Select(bone => bone.localRotation).ToArray();
                Assert.That(skill.Where((rotation, i) => Quaternion.Angle(rotation, initial[i]) > 10).Any(), Is.True);

                // Leave the manual clock fixed while Unity runs the regular animation pass.
                yield return null;
                yield return null;
                for (int i = 0; i < bones.Length; i++)
                    Assert.That(Quaternion.Angle(bones[i].localRotation, skill[i]), Is.LessThan(.1f), bones[i].name);
                stage.StopTimeline();
                Assert.That(model.Animator.runtimeAnimatorController, Is.SameAs(controller));
                Assert.That(model.Play("stand1", true, 0), Is.True);
                yield return null;
                yield return null;
                Assert.That(model.MotionTime, Is.Positive, "Gameplay did not resume after the cut.");
            }
            finally { Object.Destroy(stage.gameObject); }
        }

        [UnityTearDown]
        public System.Collections.IEnumerator LeavePlayMode()
        {
            if (Application.isPlaying) yield return new ExitPlayMode();
        }

        [TestCaseSource(nameof(Scenes))]
        public void DirectorHasBoundNativeTracksAndSupportsReverseScrubbing(TutorialScene scene)
        {
            var content = ContentAssets.Load<TutorialContent>("Tutorial/Content");
            var stage = Object.Instantiate(content.Cinematics.Single(s => s.Scene == scene));
            var director = stage.Director;
            try
            {
                Assert.That(director.playOnAwake, Is.False);
                var tracks = stage.Timeline.GetOutputTracks().ToArray();
                Assert.That(tracks.OfType<AnimationTrack>(), Is.Not.Empty);
                foreach (var track in tracks)
                {
                    Assert.That(track, Is.InstanceOf<AnimationTrack>().Or.InstanceOf<AudioTrack>()
                        .Or.InstanceOf<ActivationTrack>().Or.InstanceOf<ControlTrack>().Or.InstanceOf<SignalTrack>());
                    if (track is ControlTrack) continue;
                    Assert.That(director.GetGenericBinding(track), Is.Not.Null, track.name);
                    if (track is AudioTrack) director.ClearGenericBinding(track);
                    // The activation mixer may be destroyed a frame after the actor
                    // has already been transferred into gameplay by ReleaseCast.
                    if (track is ActivationTrack activation && stage.Cast.Any(member =>
                        member.KeepOnExit && member.Mark.gameObject == director.GetGenericBinding(track)))
                        Assert.That(activation.postPlaybackState, Is.EqualTo(ActivationTrack.PostPlaybackState.LeaveAsIs),
                            track.name);
                    if (track is AnimationTrack)
                        foreach (var clip in track.GetClips()) Assert.That(clip.animationClip, Is.Not.Null, clip.displayName);
                }

                foreach (var animator in stage.GetComponentsInChildren<Animator>(true)) animator.fireEvents = false;
                void Sample(double time)
                {
                    director.time = time;
                    director.Evaluate();
                    Assert.That(float.IsFinite(stage.Shot.transform.position.sqrMagnitude), Is.True);
                    Assert.That(stage.Bars, Is.InRange(0f, 1f));
                    Assert.That(stage.Fade, Is.InRange(0f, 1f));
                }
                Sample(director.duration * .61);
                var camera = stage.Shot.transform;
                var position = camera.position;
                var rotation = camera.rotation;
                var roster = stage.Cast.Select(m => (m.Mark.gameObject.activeSelf, m.Mark.position)).ToArray();
                Sample(0);
                Sample(director.duration * .96);
                Sample(director.duration * .61);
                Assert.That(Vector3.Distance(camera.position, position), Is.LessThan(.001f));
                Assert.That(Quaternion.Angle(camera.rotation, rotation), Is.LessThan(.1f));
                for (int i = 0; i < roster.Length; i++)
                {
                    var mark = stage.Cast[i].Mark;
                    Assert.That(mark.gameObject.activeSelf, Is.EqualTo(roster[i].activeSelf));
                    if (mark.gameObject.activeSelf)
                        Assert.That(Vector3.Distance(mark.position, roster[i].position), Is.LessThan(.001f));
                }
                Assert.That(stage.GetComponentsInChildren<TutorialActor>(true), Is.Empty);
            }
            finally
            {
                director.Stop();
                Object.DestroyImmediate(stage.gameObject);
            }
        }

        [Test]
        public void NanoAppearsAfterBurstAndLeavesBeforeCaveExit()
        {
            var scene = ContentAssets.Load<TutorialContent>("Tutorial/Content").Cinematics
                .Single(c => c.Scene == TutorialScene.InfectionC);
            var tracks = scene.Timeline.GetOutputTracks().ToArray();
            var burst = tracks.OfType<ControlTrack>().SelectMany(t => t.GetClips())
                .Single(c => ((ControlPlayableAsset)c.asset).prefabGameObject.GetComponent<TutorialEffectPlayback>().Id == 705);
            var nano = scene.Cast.Single(c => c.ActorId == -1);
            var arrival = tracks.OfType<ActivationTrack>().Single(t => scene.Director.GetGenericBinding(t) == nano.Mark.gameObject)
                .GetClips().Single();
            Assert.That(arrival.start - burst.start, Is.InRange(.93, 1.4));
            Assert.That(arrival.end, Is.EqualTo(34.4).Within(.001));
            var animation = tracks.OfType<AnimationTrack>().Single(t =>
                scene.Director.GetGenericBinding(t) == nano.Model.GetComponentInChildren<Animator>(true));
            Assert.That(animation.GetClips().First().animationClip.name, Is.EqualTo("call2"));
            Assert.That(animation.GetClips().First().start, Is.EqualTo(arrival.start));
        }

        [Test]
        public void ComicPanHoldsOnThePlanetAndThenCutsBackToTheActors()
        {
            var stage = Object.Instantiate(ContentAssets.Load<TutorialContent>("Tutorial/Content").Cinematics
                .Single(c => c.Scene == TutorialScene.BasicCombatC));
            try
            {
                foreach (var animator in stage.GetComponentsInChildren<Animator>(true)) animator.fireEvents = false;
                foreach (var time in new[] { 17.45, 17.5, 38.95, 39, 20 })
                {
                    stage.Director.time = time;
                    stage.Director.Evaluate();
                    Assert.That(stage.Pan, Is.EqualTo(time >= 17.5 && time < 39), time.ToString());
                }
            }
            finally { Object.DestroyImmediate(stage.gameObject); }
        }
    }
}
