using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FFOne.Content;
using FFOne.Tutorial;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class TutorialCinematicTests
    {
        static IEnumerable<TestCaseData> CastCases()
        {
            yield return Cast(TutorialScene.BasicMove, 100, 2669, 101, 2670);
            yield return Cast(TutorialScene.BasicCombatA, 100, 2669, 101, 2670, 1001, 2674, 1002, 2674, 1003, 2674, 1004, 2897);
            yield return Cast(TutorialScene.BasicCombatB, 100, 2669, 101, 2670, 1005, 2675);
            yield return Cast(TutorialScene.BasicCombatC);
            yield return Cast(TutorialScene.InfectionA);
            yield return Cast(TutorialScene.InfectionB, 3000, 2902, 4000, 2678);
            yield return Cast(TutorialScene.InfectionC, 4001, 2696);
            yield return Cast(TutorialScene.NanoPowerA, 5100, 2671, 5101, 2800);
            yield return Cast(TutorialScene.NanoPowerA2, 5000, 2677);
            yield return Cast(TutorialScene.NanoPowerB, 5101, 2800, 6000, 2665, 6001, 2669, 6002, 2666, 6003, 2903);
        }

        static TestCaseData Cast(TutorialScene scene, params int[] expected) => new TestCaseData(scene, expected)
            .SetName("Cinematic_cast_and_exit_" + scene);

        [TestCaseSource(nameof(CastCases))]
        public void NaturalAndSkippedEndingsReleaseTheExpectedActors(TutorialScene scene, int[] expected)
        {
            var content = ContentAssets.Load<TutorialContent>("Tutorial/Content");
            var prefab = content.Cinematics.Single(s => s.Scene == scene);
            var step = TutorialStages.All.Single(s => s.Scene == scene);
            var host = new GameObject("Cinematic fixture");
            var world = new GameObject("World");
            var player = new GameObject("Player");
            player.transform.SetParent(host.transform);
            var controller = host.AddComponent<TutorialController>();
            var type = typeof(TutorialController);
            FieldInfo Field(string name) => type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            var playback = new TutorialCinematics(controller, new[] { prefab });
            var pan = new TutorialPanPlayer();
            try
            {
                Field("worldRoot").SetValue(controller, world);
                Field("content").SetValue(controller, content);
                // These tests advance the director in large steps without waiting
                // for real-time speech. Keep localized voice pacing out of the clock.
                var voice = host.AddComponent<AudioSource>();
                voice.volume = 0;
                Field("voice").SetValue(controller, voice);
                type.GetProperty(nameof(controller.Player)).SetValue(controller, player.transform);
                // The controller hosts the stage. Moving that same transform to a camera
                // shot would also translate and rotate every landing mark in the scene.
                var cameraRoot = new GameObject("Tutorial camera");
                cameraRoot.transform.SetParent(host.transform, false);
                type.GetProperty(nameof(controller.ViewCamera)).SetValue(controller, cameraRoot.AddComponent<Camera>());
                type.GetProperty(nameof(controller.Stage)).SetValue(controller, step);
                type.GetProperty(nameof(controller.PanPlayer)).SetValue(controller, pan);
                if (prefab.WeaponOnSkip)
                {
                    var model = Object.Instantiate(prefab.PreviewPlayer.gameObject, player.transform);
                    model.AddComponent<NativePlayerAnimator>().Configure("male", 2, 1);
                }

                foreach (float at in new[] { 0f, .52f, .975f, 1f })
                {
                    Field("nanoEquipped").SetValue(controller, false);
                    playback.Begin(scene);
                    Assert.That(playback.Director, Is.SameAs(playback.Stage.Director));
                    foreach (var animation in playback.Stage.GetComponentsInChildren<Animator>(true))
                        animation.fireEvents = false;
                    playback.Director.Pause();
                    playback.Tick(1);
                    Assert.That(playback.Elapsed, Is.Zero);
                    playback.Director.Resume();
                    if (scene == TutorialScene.NanoPowerB && at == 1)
                    {
                        // Tech Wing came from the preceding encounter, outside the stage cast.
                        controller.SpawnActor(5000, 2677, TutorialController.ToWorld(907, 11.0895f, 710));
                        playback.Tick(13.24f);
                        Assert.That(controller.Actor(5000), Is.Not.Null);
                        playback.Tick(.02f);
                        Assert.That(controller.Actor(5000), Is.Null);
                    }
                    playback.Tick(at == 1 ? playback.Duration + 1 : playback.Duration * at);
                    Assert.That(playback.Finished, Is.EqualTo(at == 1));
                    if (at != 1) playback.Skip();
                    playback.Skip();
                    Assert.That(playback.Finished, Is.True);
                    Assert.That(playback.Stage, Is.Null);
                    Assert.That(Field("eventScene").GetValue(controller), Is.False);
                    Assert.That(Field("hiddenHud").GetValue(controller), Is.Zero);
                    Assert.That(Field("bars").GetValue(controller), Is.Zero);
                    Assert.That(Field("fade").GetValue(controller), Is.EqualTo(scene == TutorialScene.NanoPowerB ? 1f : 0f));
                    Assert.That(Field("nanoEquipped").GetValue(controller), Is.EqualTo(scene == TutorialScene.InfectionC));
                    Assert.That(pan.Active || pan.Loaded, Is.False);
                    if (scene == TutorialScene.BasicCombatA) Assert.That(player.GetComponent<TutorialPlayerEquipment>(), Is.Not.Null);
                    var cast = world.GetComponentsInChildren<TutorialActor>(true).OrderBy(a => a.RuntimeId).ToArray();
                    var wanted = scene == TutorialScene.NanoPowerB && at != 1 ? System.Array.Empty<int>() : expected;
                    Assert.That(cast.SelectMany(a => new[] { a.RuntimeId, a.NpcType }), Is.EqualTo(wanted), "Exit at " + at);
                    foreach (var actor in cast)
                    {
                        Assert.That(controller.Actor(actor.RuntimeId), Is.SameAs(actor.gameObject));
                        Assert.That(actor.ForceUpdate, Is.False);
                        Assert.That(actor.gameObject.activeInHierarchy, Is.True);
                        if (at == 1) continue;
                        var exit = prefab.Cast.Single(c => c.ActorId == actor.RuntimeId && c.NpcType == actor.NpcType).SkipMark;
                        Assert.That(Vector3.Distance(actor.transform.position, TutorialController.ToWorld(exit.position)),
                            Is.LessThan(.001f), "Skip landing for " + actor.RuntimeId);
                        Assert.That(Quaternion.Angle(actor.transform.rotation, TutorialScenery.Rotation * exit.rotation),
                            Is.LessThan(.1f), "Skip rotation for " + actor.RuntimeId);
                    }
                    if (scene == TutorialScene.BasicCombatB)
                    {
                        var mark = prefab.Cast.Single(c => c.ActorId == 1005).SkipMark;
                        void AssertOpponent()
                        {
                            var monster = controller.Actor(1005);
                            Assert.That(monster && monster.activeInHierarchy, Is.True, "Exit at " + at);
                            var actor = monster.GetComponent<TutorialActor>();
                            Assert.That(controller.CanTarget(actor), Is.True);
                            Assert.That(actor.NpcType, Is.EqualTo(2675));
                            Assert.That(monster.GetComponent<CapsuleCollider>().enabled, Is.True);
                            Assert.That(monster.GetComponentsInChildren<SkinnedMeshRenderer>().Any(r => r.enabled), Is.True);
                            Assert.That(Vector3.Distance(monster.transform.position, TutorialController.ToWorld(mark.position)),
                                Is.LessThan(6), "Combat landing");
                        }
                        AssertOpponent();
                        // Model the cast being retired before the first playable frame.
                        controller.RemoveActor(1005);
                        type.GetMethod("EnsureCombatOpponent", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(controller, null);
                        AssertOpponent();
                        var restored = controller.Actor(1005).transform;
                        var delta = restored.position - TutorialController.ToWorld(mark.position);
                        Assert.That(Vector3.ProjectOnPlane(delta, Vector3.up).magnitude, Is.LessThan(.001f));
                        Assert.That(Mathf.Abs(Mathf.DeltaAngle(restored.eulerAngles.y, mark.eulerAngles.y + TutorialScenery.Yaw)),
                            Is.LessThan(.1f));
                    }
                }
            }
            finally
            {
                playback.Dispose();
                Field("worldRoot").SetValue(controller, null);
                Object.DestroyImmediate(world);
                Object.DestroyImmediate(host);
                pan.Dispose();
            }
        }
    }
}
