using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using FFOne.Content;
using FFOne.Tutorial;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Timeline;

namespace FFOne.Tests
{
    public sealed class TutorialCinematicPlaybackTests
    {
        GameObject host, actorRoot;
        TutorialController owner;
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        [SetUp] public void SetUp()
        {
            host = new GameObject("cinematic regression"); owner = host.AddComponent<TutorialController>();
        }

        [TearDown] public void TearDown()
        {
            Object.DestroyImmediate(host);
            if (actorRoot) Object.DestroyImmediate(actorRoot);
        }

        TutorialCinematicStage OpenStage(TutorialScene scene)
        {
            var prefab = ContentAssets.Load<TutorialContent>("Tutorial/Content").Cinematics.Single(s => s.Scene == scene);
            var stage = Object.Instantiate(prefab, host.transform);
            foreach (var animator in stage.GetComponentsInChildren<Animator>(true)) animator.fireEvents = false;
            foreach (var track in stage.Timeline.GetOutputTracks().OfType<AudioTrack>())
                stage.Director.ClearGenericBinding(track);
            return stage;
        }

        static void Sample(TutorialCinematicStage stage, double time)
        {
            stage.Director.time = time;
            stage.Director.Evaluate();
        }

        [Test]
        public void AuthoredLocationTypewriterUsesTheLocationLabelAndFadesOut()
        {
            var stage = OpenStage(TutorialScene.BasicMove);
            Sample(stage, 2.55);
            Assert.That(stage.Characters, Is.InRange(.45f, .55f));
            owner.Subtitle(stage.Caption);
            var location = typeof(TutorialController).GetField("locationCaption", Private);
            Assert.That(location.GetValue(owner), Is.True);
            Sample(stage, 3.4);
            Assert.That(stage.Characters, Is.EqualTo(1).Within(.001));
            Assert.That(stage.Opacity, Is.EqualTo(1).Within(.001));
            Sample(stage, 4.65);
            Assert.That(stage.Opacity, Is.InRange(.3f, .65f));
            Sample(stage, 5.1);
            Assert.That(stage.Opacity, Is.Zero.Within(.001));
            Sample(stage, 5.2);
            Assert.That(stage.Characters, Is.Zero.Within(.001));
            owner.Subtitle("");
            Assert.That(location.GetValue(owner), Is.False);
        }

        [Test]
        public void FusionButtercupFallsInFrameBeforeTheNanoAppears()
        {
            var stage = OpenStage(TutorialScene.InfectionC);
            var fusion = stage.Cast.Single(m => m.ActorId == 4000);
            var nano = stage.Cast.Single(m => m.ActorId == -1);
            var type = typeof(TutorialController);
            type.GetField("content", Private).SetValue(owner, ContentAssets.Load<TutorialContent>("Tutorial/Content"));
            actorRoot = new GameObject("Defeated opponent");
            var opponent = actorRoot.AddComponent<TutorialActor>();
            opponent.RuntimeId = fusion.ActorId;
            opponent.NpcType = fusion.NpcType;
            opponent.Hp = 0;
            ((Dictionary<int, TutorialActor>)type.GetField("actors", Private).GetValue(owner)).Add(opponent.RuntimeId, opponent);
            owner.PrepareCast(fusion);
            var pelvis = fusion.Model.GetComponentsInChildren<Transform>(true).Single(t => t.name == "Bip01 Pelvis");
            Sample(stage, .05);
            owner.UpdateCast(fusion);
            Assert.That(owner.Actor(fusion.ActorId).GetComponent<TutorialActor>().Hp, Is.Zero);
            float startHeight = pelvis.position.y;
            Assert.That(fusion.Mark.gameObject.activeInHierarchy, Is.True);

            Sample(stage, 1.55);
            Assert.That(fusion.Mark.gameObject.activeInHierarchy, Is.True);
            Assert.That(startHeight - pelvis.position.y, Is.GreaterThan(.75f), "The actual rig must fall before the cut.");
            var landing = stage.Shot.WorldToViewportPoint(pelvis.position);
            Assert.That(landing.z, Is.Positive);
            Assert.That(landing.y, Is.InRange(DexterShipTimeline.BlackBarRatio + .05f, .75f),
                "The fallen opponent must stay above the lower cinematic bar.");

            Sample(stage, 1.8);
            owner.UpdateCast(fusion);
            Assert.That(owner.Actor(fusion.ActorId), Is.Null);
            Assert.That(fusion.Mark.gameObject.activeSelf || nano.Mark.gameObject.activeSelf, Is.False);
            Sample(stage, 2.9);
            Assert.That(nano.Mark.gameObject.activeInHierarchy, Is.True);
            Assert.That(fusion.Mark.gameObject.activeSelf, Is.False);
            Assert.That(stage.Shot.WorldToViewportPoint(nano.Mark.position).y, Is.InRange(.35f, .65f));
        }

        [Test]
        public void InfectionFlyoverRetainsItsOpeningAimAndHighPoint()
        {
            var stage = OpenStage(TutorialScene.InfectionA);
            Sample(stage, 1);
            var camera = stage.Shot.transform;
            var eye = new Vector3(577, -90, 747);
            Assert.That(Vector3.Distance(camera.position, eye), Is.LessThan(.01f));
            Assert.That(Vector3.Angle(camera.forward, new Vector3(584, -95, 728) - eye), Is.LessThan(.1f));
            Sample(stage, 8.5);
            Assert.That(camera.position.y, Is.InRange(-82f, -80f));
            Sample(stage, 14.8);
            Assert.That(Vector3.Distance(camera.position, new Vector3(577, -92, 749)), Is.LessThan(.1f));
        }

        [Test]
        public void CyberusLandingShakesTheCameraAroundTheCapturedShot()
        {
            var stage = OpenStage(TutorialScene.BasicCombatB);
            Sample(stage, 34.2);
            var first = stage.Shot.transform.position;
            Sample(stage, 34.6);
            var second = stage.Shot.transform.position;
            // 35.1 is the cut back to the player. Sample the outgoing shot
            // one Timeline frame earlier to measure only the camera shake.
            Sample(stage, 35.1 - 1.0 / 60);
            var settled = stage.Shot.transform.position;
            Assert.That(Vector3.Distance(first, second), Is.InRange(.03f, .5f));
            Assert.That(Vector3.Distance(first, settled), Is.LessThan(.3f));
            Assert.That(Vector3.Distance(second, settled), Is.LessThan(.3f));
            Sample(stage, 35.1);
            Assert.That(Vector3.Distance(stage.Shot.transform.position, settled), Is.GreaterThan(5));
        }

        [Test]
        public void CombatIntroWalksTheSpawnToItsMarkAndEquipsTheWeaponDuringThePass()
        {
            var stage = OpenStage(TutorialScene.BasicCombatA);
            var mark = stage.Cast.Single(m => m.ActorId == 1001).Mark;
            Sample(stage, 1);
            var origin = new Vector2(573, 677);
            var goal = new Vector2(569, 675);
            Assert.That(Vector2.Distance(new Vector2(mark.position.x, mark.position.z),
                Vector2.MoveTowards(origin, goal, 3)), Is.LessThan(.03f));
            Sample(stage, 7.2);
            Assert.That(Vector2.Distance(new Vector2(mark.position.x, mark.position.z), goal), Is.LessThan(.02f));
            Assert.That(stage.EquipWeapon, Is.False);
            Sample(stage, 7.4);
            Assert.That(stage.EquipWeapon, Is.True);
        }

        [TestCase(2675, false)]
        [TestCase(2675, true)]
        [TestCase(2677, false)]
        [TestCase(2677, true)]
        public void CyberusAndTechWingUseTheirRealLoopingStandClips(int npcType, bool restart)
        {
            var content = ContentAssets.Load<TutorialContent>("Tutorial/Content");
            var definition = content.Actors.Single(a => a.NpcType == npcType);
            actorRoot = Object.Instantiate(NativeModelAssets.Resolve(definition.Model));
            actorRoot.AddComponent<TutorialActor>().NpcType = npcType;
            var animation = actorRoot.GetComponentInChildren<NativeNpcAnimator>(true);
            Assert.That(animation, Is.Not.Null);
            animation.Animator.fireEvents = false;
            animation.gameObject.AddComponent<TutorialAnimationEffectReceiver>().Initialize(owner, definition, null);
            Assert.That(animation.GetClip("idle", true), Is.Null);
            foreach (string stand in new[] { "stand1", "stand2", "stand3", "stand4" })
                Assert.That(animation.GetClip(stand, true), Is.Not.Null, definition.Name + "/" + stand);
            foreach (int roll in new[] { 0, 40, 70, 90 })
            {
                string expected = NativeNpcAnimator.SelectStand(roll, animation.CurrentClip);
                Assert.That(animation.PlayWorldIdle(roll, restart), Is.True);
                Assert.That(animation.CurrentMotion.isLooping, Is.True);
                Assert.That(animation.CurrentClip, Is.EqualTo(expected));
            }
        }

        [Test] public void IdleStandSelectionPreservesPrimaryWeightsAndAvoidsAlternateRepetition()
        {
            Assert.That(Enumerable.Range(0, 100).Select(roll => NativeNpcAnimator.SelectStand(roll, null))
                .GroupBy(clip => clip).ToDictionary(group => group.Key, group => group.Count()),
                Is.EquivalentTo(new Dictionary<string, int> { ["stand1"] = 40, ["stand2"] = 30, ["stand3"] = 20, ["stand4"] = 10 }));
            Assert.That(NativeNpcAnimator.SelectStand(45, "stand2"), Is.EqualTo("stand1"));
            Assert.That(NativeNpcAnimator.SelectStand(75, "stand3"), Is.EqualTo("stand1"));
            Assert.That(NativeNpcAnimator.SelectStand(95, "stand4"), Is.EqualTo("stand1"));
            Assert.That(NativeNpcAnimator.SelectStand(5, "stand1"), Is.EqualTo("stand1"));
        }

        [Test] public void DeathHoldsAndAnAuthoredEndRetriggersTheActiveCinematicMotion()
        {
            actorRoot = new GameObject("forced cinematic NPC");
            actorRoot.AddComponent<TutorialActor>();
            using var rig = new NpcAnimatorTestRig(actorRoot, ("death", false, 0), ("skill0", false, .75f),
                ("melee1", false, .9f), ("ready", true, 0));
            var receiver = actorRoot.AddComponent<TutorialAnimationEffectReceiver>();
            receiver.Initialize(owner, new TutorialActorDefinition(), null);
            Assert.That(receiver.PlayNpc("death", TutorialAnimationEffectReceiver.Completion.Hold), Is.True);
            rig.Animator.Update(1.1f);
            receiver.LateUpdate();
            Assert.That(rig.Animation.CurrentClip, Is.EqualTo("death"));
            Assert.That(rig.Animation.CurrentMotion.isLooping, Is.False);

            Assert.That(receiver.PlayNpc("skill0", TutorialAnimationEffectReceiver.Completion.Replay), Is.True);
            rig.Advance(.8f);
            float beforePause = rig.Animation.MotionTime;
            Assert.That(beforePause, Is.GreaterThan(.75f));
            receiver.PauseNpc();
            receiver.LateUpdate();
            Assert.That(rig.Animation.MotionTime, Is.EqualTo(beforePause).Within(.001f));
            Assert.That(rig.Animator.speed, Is.Zero);

            Assert.That(receiver.PlayNpc("skill0", TutorialAnimationEffectReceiver.Completion.Replay), Is.True);
            Assert.That(rig.Animator.speed, Is.EqualTo(1));
            rig.Advance(.8f);
            receiver.LateUpdate();
            Assert.That(rig.Animation.MotionTime, Is.Zero.Within(.001f), "Actual authored Animator event restarts a clip before its length.");

            receiver.PlayNpc("melee1", TutorialAnimationEffectReceiver.Completion.Ready, 0);
            rig.Animator.Update(.8f);
            receiver.LateUpdate();
            Assert.That(rig.Animation.CurrentClip, Is.EqualTo("melee1"));
            rig.Animator.Update(.15f);
            receiver.LateUpdate();
            Assert.That(rig.Animation.CurrentClip, Is.EqualTo("ready"));
            Assert.That(rig.Animation.CurrentMotion.isLooping, Is.True);
        }

        [Test]
        public void NativeAnimatorMovesTheBoundNodeAndRestoresAnInterruptedFaceCue()
        {
            actorRoot = new GameObject("animated face owner");
            var face = new GameObject("face");
            face.transform.SetParent(actorRoot.transform, false);
            var renderer = face.AddComponent<MeshRenderer>();
            var material = new Material(Shader.Find("Unlit/Texture")) { name = "face_sub" };
            var normal = new Texture2D(1, 1);
            var expression = new Texture2D(1, 1);
            try
            {
                renderer.sharedMaterial = material;
                material.mainTexture = normal;
                using var rig = new NpcAnimatorTestRig(actorRoot, ("talk", false, 0), ("stand1", true, 0));
                rig.Animation.Faces = new[] { new TutorialFaceTexture { Name = "blink", Texture = expression } };
                var talk = rig.Animation.GetClip("talk", false);
                talk.SetCurve("face", typeof(Transform), "localPosition.y", AnimationCurve.Linear(0, 0, 1, 1));
                UnityEditor.AnimationUtility.SetAnimationEvents(talk, new[]
                {
                    new AnimationEvent { time = .25f, functionName = "FFOneFaceOn", stringParameter = "blink" },
                    new AnimationEvent { time = .75f, functionName = "FFOneFaceOff" }
                });
                rig.Animator.Rebind();

                Assert.That(rig.Animation.Play("talk", false, 0), Is.True);
                rig.Animator.Update(.5f);
                var block = new MaterialPropertyBlock();
                renderer.GetPropertyBlock(block, 0);
                Assert.That(face.transform.localPosition.y, Is.EqualTo(.5f).Within(.01f));
                Assert.That(block.GetTexture("_MainTex"), Is.SameAs(expression));

                Assert.That(rig.Animation.Play("stand1", true, 0), Is.True);
                renderer.GetPropertyBlock(block, 0);
                Assert.That(block.GetTexture("_MainTex"), Is.SameAs(normal));
            }
            finally
            {
                Object.DestroyImmediate(material);
                Object.DestroyImmediate(normal);
                Object.DestroyImmediate(expression);
            }
        }

        [Test] public void StaticLocationActorsKeepTheirAuthoredHeightWithoutGravity()
        {
            actorRoot = new GameObject("static location actor"); actorRoot.transform.position = new Vector3(2, 30, 4);
            var actor = actorRoot.AddComponent<TutorialActor>(); actor.RuntimeId = 9; actor.Class = 100; actor.Hp = 1;
            ((Dictionary<int, TutorialActor>)typeof(TutorialController).GetField("actors", Private).GetValue(owner)).Add(9, actor);
            typeof(TutorialController).GetMethod("GroundActors", Private).Invoke(owner, new object[] { 1f });
            Assert.That(actorRoot.transform.position, Is.EqualTo(new Vector3(2, 30, 4)));
        }

        [Test]
        public void ActorMovementAndGroundingRespectTimelineOwnership()
        {
            actorRoot = new GameObject("cutscene actor with forced pose");
            var actor = actorRoot.AddComponent<TutorialActor>();
            actor.RuntimeId = 7;
            actor.Hp = 1;
            actor.ForceUpdate = true;
            actorRoot.transform.position = new Vector3(10, 5, 0);
            ((Dictionary<int, TutorialActor>)typeof(TutorialController).GetField("actors", Private)
                .GetValue(owner)).Add(7, actor);
            using var rig = new NpcAnimatorTestRig(actorRoot, ("stand1", true, 0), ("walk", true, 0),
                ("melee1", true, 0), ("death", false, 0));
            var receiver = actorRoot.AddComponent<TutorialAnimationEffectReceiver>();
            receiver.Initialize(owner, new TutorialActorDefinition(), null);
            Assert.That(receiver.PlayNpc("melee1", TutorialAnimationEffectReceiver.Completion.Loop), Is.True);
            var ground = typeof(TutorialController).GetMethod("GroundActors", Private);
            ground.Invoke(owner, new object[] { .1f });
            Assert.That(actorRoot.transform.position, Is.EqualTo(new Vector3(10, 5, 0)));
            Assert.That(rig.Animation.CurrentClip, Is.EqualTo("melee1"));
            Assert.That(receiver.PlayNpc("death", TutorialAnimationEffectReceiver.Completion.Hold), Is.True);
            rig.Advance(.75f);
            float time = rig.Animation.MotionTime;
            Assert.That(time, Is.GreaterThan(.7f));
            actor.ForceUpdate = false;
            ground.Invoke(owner, new object[] { .1f });
            Assert.That(actor.transform.position.y, Is.EqualTo(4.9f).Within(.001f));
            Assert.That(rig.Animation.MotionTime, Is.EqualTo(time));
        }

        [Test] public void FacingAnActorOnAnotherFloorDoesNotTiltThePlayerOrNpcRoot()
        {
            typeof(TutorialController).GetProperty(nameof(TutorialController.Player)).SetValue(owner, host.transform);
            host.transform.position = new Vector3(10, 30, 0);
            actorRoot = new GameObject("actor on another floor");
            var actor = actorRoot.transform;
            owner.FacePlayer(TutorialController.Heading(host.transform.position, actor.position, host.transform.rotation));
            Assert.That(Vector3.Angle(host.transform.up, Vector3.up), Is.LessThan(.001f));
            Assert.That(Vector3.Angle(host.transform.forward, Vector3.left), Is.LessThan(.001f));
            actor.rotation = TutorialController.Heading(actor.position, host.transform.position, actor.rotation);
            Assert.That(Vector3.Angle(actor.up, Vector3.up), Is.LessThan(.001f));
            Assert.That(Vector3.Angle(actor.forward, Vector3.right), Is.LessThan(.001f));
        }

        [Test] public void PlayerGroundContactSurvivesTheControllerSkinGapButNotJumpAscentOrLeavingTheFloor()
        {
            typeof(TutorialController).GetProperty(nameof(TutorialController.Player)).SetValue(owner, host.transform);
            var motor = host.AddComponent<CharacterController>(); motor.height = 1.8f; motor.radius = .45f; motor.center = Vector3.up * .9f;
            typeof(TutorialController).GetField("motor", Private).SetValue(owner, motor);
            actorRoot = GameObject.CreatePrimitive(PrimitiveType.Cube);
            actorRoot.name = "floor under controller skin gap";
            actorRoot.transform.position = new Vector3(0, -.55f, 0); actorRoot.transform.localScale = new Vector3(10, 1, 10);
            Physics.SyncTransforms();
            Assert.That(motor.isGrounded, Is.False, "The fixture must exercise contact without an existing Below flag.");
            Assert.That(Grounded(), Is.True, "The 5cm skin gap must not alternate idle and falling animation or swallow a jump.");
            typeof(TutorialController).GetField("vertical", Private).SetValue(owner, 5.68f);
            Assert.That(Grounded(), Is.False, "Ascending must leave the ground even while the sphere is still close to the floor.");
            typeof(TutorialController).GetField("vertical", Private).SetValue(owner, 0f);
            host.transform.position = Vector3.up; Physics.SyncTransforms();
            Assert.That(Grounded(), Is.False, "A distant floor must not permit a mid-air jump.");
            bool Grounded() => (bool)typeof(TutorialController).GetMethod("IsPlayerGrounded", Private).Invoke(owner, null);
        }
    }
}
