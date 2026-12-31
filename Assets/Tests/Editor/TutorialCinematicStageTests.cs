using System.Linq;
using System.Reflection;
using FFOne.Content;
using FFOne.Tutorial;
using FFOne.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class TutorialCinematicStageTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        TutorialContent content;
        TutorialCinematicStage scene;

        [SetUp]
        public void SetUp()
        {
            content = ContentAssets.Load<TutorialContent>("Tutorial/Content");
            scene = content.Cinematics.Single(s => s.Scene == TutorialScene.NanoPowerA2);
        }

        [Test]
        public void BoundPrefabScrubsBackwardsWithoutGameplayOrCommandTracks()
        {
            var stage = Object.Instantiate(scene);
            try
            {
                var director = stage.Director;
                Assert.That(director.playOnAwake, Is.False);
                Assert.That(director.playableAsset, Is.SameAs(scene.Timeline));
                Assert.That(director.duration, Is.EqualTo(5).Within(.00001));
                var tracks = scene.Timeline.GetOutputTracks().ToArray();
                var model = stage.Cast.Single().Model.GetComponentInChildren<NativeNpcAnimator>();
                foreach (var track in tracks) Assert.That(director.GetGenericBinding(track), Is.Not.Null, track.name);
                var poses = tracks.OfType<AnimationTrack>().Single(t => director.GetGenericBinding(t) == model.Animator);
                Assert.That(poses.GetClips().Any(c => c.animationClip == model.GetClip("skill0", false)), Is.True);
                var sound = tracks.OfType<AudioTrack>().Single(t => director.GetGenericBinding(t) == stage.Music);
                Assert.That(((AudioPlayableAsset)sound.GetClips().Single().asset).clip,
                    Is.SameAs(content.Audio.Single(a => a.Cue == "TechWing_Sting").English));

                void Scrub(double time)
                {
                    director.time = time;
                    director.Evaluate();
                }
                var skin = model.GetComponentInChildren<SkinnedMeshRenderer>();
                Scrub(3.35);
                var pose = skin.bones.Select(b => b.localRotation).ToArray();
                Assert.That(stage.Cast.Single().Mark.position.y, Is.EqualTo(11.0895f).Within(.001));
                Assert.That(stage.Shot.transform.forward.y, Is.GreaterThan(.55f));
                Assert.That(stage.Bars, Is.EqualTo(1));
                Assert.That(stage.FaceActor, Is.True);
                Scrub(0);
                Assert.That(stage.Cast.Single().Mark.position, Is.EqualTo(new Vector3(907, 18, 710)));
                Assert.That(stage.Shot.transform.forward.y, Is.Zero.Within(.0001));
                Assert.That(stage.Bars, Is.Zero);
                Assert.That(stage.FaceActor, Is.False);
                Assert.That(skin.bones.Where((bone, i) => Quaternion.Angle(bone.localRotation, pose[i]) > 10).Any(), Is.True);
                Scrub(3.35);
                for (int i = 0; i < skin.bones.Length; i++)
                    Assert.That(Quaternion.Angle(skin.bones[i].localRotation, pose[i]), Is.LessThan(.1f));
                Assert.That(stage.GetComponentInChildren<TutorialActor>(), Is.Null);
            }
            finally { Object.DestroyImmediate(stage.gameObject); }
        }

        [TestCase(0f)]
        [TestCase(1f)]
        [TestCase(3.35f)]
        [TestCase(4.5f)]
        [TestCase(5f)]
        public void BridgeShotReleasesPlayerAndKeepsOneCombatActor(float checkpoint)
        {
            var host = new GameObject("Bridge lesson");
            var owner = host.AddComponent<TutorialController>();
            var world = new GameObject("Bridge world");
            var player = new GameObject("Player");
            player.transform.SetParent(host.transform);
            var visible = player.AddComponent<MeshRenderer>();
            var view = new GameObject("Game camera").AddComponent<Camera>();
            view.transform.SetParent(host.transform);
            var music = new RetrobutionAudioChannel(host.AddComponent<AudioSource>(), false, default);
            var playback = new TutorialCinematics(owner, new[] { scene });
            FieldInfo Field(string name) => typeof(TutorialController).GetField(name, Private);
            try
            {
                Field("worldRoot").SetValue(owner, world);
                Field("content").SetValue(owner, content);
                Field("music").SetValue(owner, music);
                typeof(TutorialController).GetProperty(nameof(owner.Stage)).SetValue(owner, TutorialStages.Get(5, 3));
                typeof(TutorialController).GetProperty(nameof(owner.Player)).SetValue(owner, player.transform);
                typeof(TutorialController).GetProperty(nameof(owner.ViewCamera)).SetValue(owner, view);
                playback.Begin(scene.Scene);
                Assert.That(playback.Director.playableAsset, Is.SameAs(scene.Timeline));
                Assert.That(visible.enabled, Is.False);
                Assert.That(player.transform.position, Is.EqualTo(TutorialController.ToWorld(scene.PlayerStart.position)));
                Assert.That(view.transform.position, Is.EqualTo(TutorialController.ToWorld(scene.Shot.transform.position)));
                Assert.That(Vector3.Dot(view.transform.forward, Vector3.forward), Is.GreaterThan(.999f));
                Assert.That(music.TargetAddress, Is.EqualTo(content.Audio.Single(a => a.Cue == "TechWing_Sting").English.name));
                var actor = owner.Actor(5000).GetComponent<TutorialActor>();
                var model = actor.GetComponentInChildren<NativeNpcAnimator>();
                Assert.That(model, Is.SameAs(playback.Stage.Cast.Single().Model.GetComponentInChildren<NativeNpcAnimator>()));
                var gameplay = scene.Cast.Single().Model.GetComponentInChildren<NativeNpcAnimator>().Animator.runtimeAnimatorController;
                Assert.That(gameplay, Is.Not.Null);
                Assert.That(model.Animator.runtimeAnimatorController, Is.Null);
                Assert.That(model.GetClip("skill0", false), Is.Not.Null, "The cast must retain its indexed cinematic motions.");
                Assert.That(actor.ForceUpdate, Is.True);
                // EditMode has no gameplay SFX bus or delayed object destruction.
                model.Animator.fireEvents = false;
                var bones = model.GetComponentInChildren<SkinnedMeshRenderer>().bones;
                var initialPose = bones.Select(b => b.localRotation).ToArray();
                playback.Director.Pause();
                playback.Tick(.5f);
                Assert.That(playback.Elapsed, Is.Zero);
                playback.Director.Resume();
                playback.Tick(checkpoint);
                bool skip = checkpoint < 5;
                Assert.That(playback.Finished, Is.EqualTo(!skip));
                if (checkpoint == 3.35f)
                {
                    Assert.That(bones.Where((bone, i) => Quaternion.Angle(bone.localRotation, initialPose[i]) > 10).Any(), Is.True);
                    Assert.That(view.transform.forward.y, Is.EqualTo(.59f).Within(.01f));
                    Assert.That(Field("bars").GetValue(owner), Is.EqualTo(1));
                }
                if (checkpoint >= 1)
                    Assert.That(Vector3.Dot(player.transform.forward, Vector3.forward), Is.GreaterThan(.99f));
                if (skip) playback.Skip();
                playback.Skip();
                Assert.That(playback.Finished, Is.True);
                Assert.That(playback.Stage, Is.Null);
                Assert.That(visible.enabled, Is.True);
                Assert.That(Field("eventScene").GetValue(owner), Is.False);
                Assert.That(Field("hiddenHud").GetValue(owner), Is.Zero);
                Assert.That(Field("bars").GetValue(owner), Is.Zero);
                Assert.That(music.TargetAddress == null, Is.EqualTo(skip));
                Assert.That(world.GetComponentsInChildren<TutorialActor>(), Has.Length.EqualTo(1));
                Assert.That(owner.Actor(5000), Is.SameAs(actor.gameObject));
                Assert.That(actor.NpcType, Is.EqualTo(2677));
                Assert.That(actor.Invulnerable, Is.True);
                Assert.That(actor.ForceUpdate, Is.False);
                var landing = new Vector3(5700.3554f, skip ? 13 : 11.0895f, 196.9727f);
                Assert.That(Vector3.Distance(actor.transform.position, landing), Is.LessThan(.001f));
                Assert.That(Mathf.Abs(Mathf.DeltaAngle(actor.transform.eulerAngles.y, 183)), Is.LessThan(.1f));
                Assert.That(model.Animator.runtimeAnimatorController, Is.SameAs(gameplay));
                Assert.That(model.CurrentClip, Does.StartWith("stand"));
                // Tech Wing has no dedicated stun motion. StunEnemy uses stand1.
                Assert.That(actor.Animations.Single().PlayNpc("stand1",
                    TutorialAnimationEffectReceiver.Completion.Loop), Is.True);
                Assert.That(actor.AnimationPose, Is.EqualTo(TutorialNpcPose.Forced));
            }
            finally
            {
                playback.Dispose();
                Field("worldRoot").SetValue(owner, null);
                Object.DestroyImmediate(world);
                Object.DestroyImmediate(host);
            }
        }
    }
}
