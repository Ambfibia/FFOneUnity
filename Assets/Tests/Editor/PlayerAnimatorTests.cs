using ContentPaths = FFOne.Content.ContentPaths;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FFOne.Content;
using FFOne.Creation;
using FFOne.Network;
using FFOne.Tutorial;
using FFOne.World;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class PlayerAnimatorTests
    {
        static readonly string[] ShapeClips = { "height_Add", "height", "shape_Add", "shape" };
        static readonly MethodInfo AnimatorLateUpdate = typeof(NativePlayerAnimator).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
        const float Frame = 1f / 120;

        static IEnumerable<AnimatorStateMachine> Machines(AnimatorStateMachine root)
        {
            yield return root;
            foreach (var child in root.stateMachines)
                foreach (var machine in Machines(child.stateMachine))
                    yield return machine;
        }

        internal static IEnumerable<AnimatorState> States(AnimatorStateMachine root) =>
            Machines(root).SelectMany(m => m.states).Select(s => s.state);

        [TestCase("male")]
        [TestCase("female")]
        public void EveryAcceptedClipHasItsOriginalPlaybackAndAnEditableReachableState(string gender)
        {
            var rig = Rig(gender);
            var vehicle = NativeData.Object("characters/player/shared/vehicle_animations")["genders"].Single(g => (string)g["gender"] == gender);
            var locomotion = NativeData.Object("characters/player/shared/locomotion_animations")["genders"].Single(g => (string)g["gender"] == gender);
            var damage = NativeData.Object("characters/player/shared/damage_animations")["genders"].Single(g => (string)g["gender"] == gender);
            var launcher = NativeData.Object("characters/player/shared/launcher_animations")["genders"].Single(g => (string)g["gender"] == gender);
            var accepted = rig["clips"].Concat(vehicle["clips"]).Concat(locomotion["clips"]).Concat(damage["clips"]).OrderBy(c => (int)c["gltfAnimationIndex"]).ToArray();
            var profile = Profile(gender);
            var overrides = profile.Controller as AnimatorOverrideController;
            Assert.That(overrides, Is.Not.Null);
            var controller = overrides.runtimeAnimatorController as AnimatorController;
            var other = (AnimatorOverrideController)Profile(gender == "male" ? "female" : "male").Controller;
            Assert.That(other.runtimeAnimatorController, Is.SameAs(controller));
            Assert.That(controller, Is.Not.Null);
            Assert.That(profile.Avatar.isValid, Is.True);
            Assert.That(accepted.Length, Is.EqualTo(143));
            Assert.That(accepted.Count(c => (string)c["playback"] == "loop"), Is.EqualTo(58));
            Assert.That(accepted.Count(c => (string)c["playback"] == "clamp"), Is.EqualTo(85));
            // The profile also publishes the HNPC idle and dodge motions after the accepted rig.
            var supplemental = new[]
            {
                "foldedarms", "observe", "report", "rifleguard", "rocketstand3", "rocketstand4", "scratch",
                "stand2", "stand3", "stun", "swordguard", "talk", "talkexclamation", "talkquestion", "usestanding",
                "stickdash", "rifledash", "rifletumbling", "rocketsomersault", "rifledodgeupper", "stickdodgeupper", "stand4"
            };
            Assert.That(profile.ClipNames.Take(accepted.Length), Is.EqualTo(accepted.Select(c => (string)c["name"])));
            Assert.That(profile.ClipNames.Skip(accepted.Length).Take(supplemental.Length), Is.EquivalentTo(supplemental));
            Assert.That(profile.ClipNames.Skip(accepted.Length + supplemental.Length),
                Is.EqualTo(new[] { "luncher", "scooter_turnleft", "scooter_turnright", "sheath" }));
            Assert.That(launcher["clips"].Single()["name"].Value<string>(), Is.EqualTo("luncher"));
            var clips = overrides.animationClips.GroupBy(NativePlayerAnimator.MotionName).ToDictionary(g => g.Key, g => g.First());
            var legacy = Prefab(gender).GetComponent<Animation>();
            var extraMotions = new[] { "scooter_turnleft", "scooter_turnright", "sheath" }
                .Select(name => new JObject { ["name"] = name, ["playback"] = "clamp" });
            foreach (var row in accepted.Concat(launcher["clips"]).Concat(extraMotions))
            {
                string name = (string)row["name"];
                Assert.That(clips.ContainsKey(name), Is.True, gender + "/" + name);
                var clip = clips[name];
                Assert.That(clip.legacy, Is.False, name);
                Assert.That(ContentPaths.Legacy(AssetDatabase.GetAssetPath(clip)), Does.EndWith("_skeleton.glb"), name);
                // The male angry face-off event follows the last skeletal key.
                float expectedLength = gender == "male" && name == "angry" ? 1.254f : legacy.GetClip(name).length;
                Assert.That(clip.length, Is.EqualTo(expectedLength).Within(1e-5), name);
                // Unity lists the same walk clip once per layer. Different assets with
                // the same name are still a contract violation.
                Assert.That(controller.animationClips.Distinct().Single(c => c.name == name).isLooping,
                    Is.EqualTo(clip.isLooping), name);
                Assert.That(AnimationUtility.GetCurveBindings(clip), Is.Not.Empty, name);
                bool loop = (string)row["playback"] == "loop";
                Assert.That(AnimationUtility.GetAnimationClipSettings(clip).loopTime, Is.EqualTo(loop), name);
                Assert.That(clip.wrapMode, Is.EqualTo(loop ? WrapMode.Loop : WrapMode.ClampForever), name);
                var layer = controller.layers.Single(l => l.name == (ShapeClips.Contains(name) ? name
                    : name == NativePlayerAnimator.DamageClip ? NativePlayerAnimator.DamageLayer
                    : name.EndsWith("turnleft", StringComparison.Ordinal) ? NativePlayerAnimator.LeftTurnLayer
                    : name.EndsWith("turnright", StringComparison.Ordinal) ? NativePlayerAnimator.RightTurnLayer
                    : NativePlayerAnimator.IsUpperMotion(name) ? NativePlayerAnimator.UpperLayer : NativePlayerAnimator.BaseLayer));
                var state = States(layer.stateMachine).Single(s => s.name == name);
                Assert.That(overrides[(AnimationClip)state.motion], Is.SameAs(clip), name);
                if (name == "walk")
                {
                    var walk = controller.layers.Single(l => l.name == NativePlayerAnimator.CombatWalkLayer);
                    Assert.That(walk.stateMachine.defaultState.motion, Is.SameAs(state.motion));
                    Assert.That(walk.defaultWeight, Is.Zero);
                    Assert.That(walk.avatarMask, Is.Not.Null);
                }
                if (name is "staying" or "standup")
                {
                    var resume = state.transitions.Single();
                    Assert.That(resume.destinationState.name, Is.EqualTo("stand1"), name);
                    Assert.That(resume.exitTime * clip.length, Is.EqualTo(name == "standup" ? 2.0833335f : clip.length).Within(.00001f), name);
                    Assert.That(resume.duration, Is.EqualTo(.3f).Within(.00001f), name);
                }
                float vehicleEnd = NativeVehicleAnimation.EndSeconds(name);
                if (vehicleEnd > 0)
                {
                    string next = NativeVehicleAnimation.NextClip(name);
                    var timed = state.transitions.Where(t => t.hasExitTime);
                    if (next == null) Assert.That(timed, Is.Empty, name + " is a continuous source loop.");
                    else
                    {
                        var transition = timed.Single();
                        Assert.That(transition.destinationState.name, Is.EqualTo(next), name);
                        Assert.That(transition.hasExitTime, Is.True, name);
                        Assert.That(transition.exitTime * clip.length, Is.EqualTo(vehicleEnd).Within(.00001f), name + " original end event");
                        Assert.That(transition.hasFixedDuration, Is.True, name);
                        Assert.That(transition.duration, Is.EqualTo(.3f), name + " EndAnimation return blend");
                    }
                }
                if (ShapeClips.Contains(name) || NativePlayerAnimator.IsDirectionalPose(name))
                {
                    Assert.That(layer.blendingMode, Is.EqualTo(AnimatorLayerBlendingMode.Additive), name);
                    Assert.That(state.timeParameterActive, Is.True, name);
                    continue;
                }
                if (loop) continue;
                if (name == "luncher")
                {
                    Assert.That(state.transitions, Is.Empty, "Only leaving the launcher flight ends this pose.");
                    continue;
                }
                Assert.That(state.transitions.Any(t => t.hasExitTime && t.destinationState != null), Is.True,
                    name + " must leave its one-shot state without exposing the bind pose.");
            }
            var root = controller.layers.Single(l => l.name == NativePlayerAnimator.BaseLayer).stateMachine;
            Assert.That(root.defaultState.name, Is.EqualTo("stand1"));
            Assert.That(States(root).All(s => s.motion != null), Is.True);
            foreach (var transition in Machines(root).SelectMany(m => m.anyStateTransitions).Concat(States(root).SelectMany(s => s.transitions)))
            {
                var target = transition.destinationStateMachine ? transition.destinationStateMachine.defaultState : transition.destinationState;
                Assert.That(target, Is.Not.Null);
                Assert.That(target.motion, Is.Not.Null);
                if (transition.conditions.Any(c => c.parameter == "RestartMotion"))
                {
                    Assert.That(transition.duration, Is.Zero, "An explicit restart must apply immediately.");
                    Assert.That(transition.conditions.Any(c => c.parameter == "Locomotion" && c.mode == AnimatorConditionMode.IfNot), Is.True);
                }
                else Assert.That(transition.duration, Is.GreaterThan(0).And.LessThanOrEqualTo(.3f));
            }
        }

        [TestCase("male")]
        [TestCase("female")]
        public void AcceptedMotionStatesEvaluateFiniteBonePoses(string gender)
        {
            using var rig = new AnimatedRig(gender, false);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("stand1"), Is.True, "Initial pose");
            AssertFinite(rig.Pose(), "Initial pose");
            Assert.That(rig.Motion.Play("run", true), Is.True, "The first request for stand1 must leave another state.");
            foreach (string name in Profile(gender).ClipNames)
            {
                Assert.That(rig.Motion.Supports(name), Is.True, name);
                if (ShapeClips.Contains(name) || NativePlayerAnimator.IsDirectionalPose(name))
                {
                    Assert.That(rig.Motion.Play(name), Is.False, name + " is an additive pose, not a full-body motion.");
                    continue;
                }
                string layerName = name == NativePlayerAnimator.DamageClip ? NativePlayerAnimator.DamageLayer
                    : NativePlayerAnimator.IsUpperMotion(name) ? NativePlayerAnimator.UpperLayer : NativePlayerAnimator.BaseLayer;
                int layer = rig.Animator.GetLayerIndex(layerName);
                if (name == NativePlayerAnimator.DamageClip) rig.Animator.SetLayerWeight(layer, 1);
                rig.Animator.SetLayerWeight(1, layer == 1 ? 1 : 0);
                // Exercise the graph's request and entry conditions before sampling the selected pose.
                Assert.That(rig.Motion.Play(name), Is.True, name);
                rig.Step(.01f);
                var target = rig.Animator.IsInTransition(layer)
                    ? rig.Animator.GetNextAnimatorStateInfo(layer) : rig.Animator.GetCurrentAnimatorStateInfo(layer);
                Assert.That(target.shortNameHash, Is.EqualTo(Animator.StringToHash(name)), name);
                if (rig.Animator.IsInTransition(layer))
                {
                    float duration = rig.Animator.GetAnimatorTransitionInfo(layer).duration;
                    if (name is "inven" or "board_inven" or "scooter_inven")
                        Assert.That(duration, Is.EqualTo(.1f).Within(.00001f), name);
                    rig.Advance(duration);
                    // At the exact blend boundary Unity may still report an empty clip list
                    // for the interrupted source. Sample the first rendered step, then seek.
                    rig.Step(Frame);
                }
                rig.Animator.Play(target.fullPathHash, layer, .2f);
                rig.Animator.Update(0);
                var active = rig.Animator.GetCurrentAnimatorClipInfo(layer);
                Assert.That(active.Any(c => NativePlayerAnimator.MotionName(c.clip) == name), Is.True,
                    $"{name}, active {string.Join(",", active.Select(c => c.clip.name))}, transition {rig.Animator.IsInTransition(layer)} {rig.Animator.GetAnimatorTransitionInfo(layer).normalizedTime}");
                AssertFinite(rig.Pose(), name);
            }
        }

        [TestCase("male", "run")]
        [TestCase("male", "riflerun")]
        [TestCase("male", "scooter_run")]
        [TestCase("female", "run")]
        [TestCase("female", "riflerun")]
        [TestCase("female", "scooter_run")]
        public void DirectionalPosesTurnRunningBodyWithoutReplacingOrAccumulatingItsMotion(string gender, string clip)
        {
            using var turning = new AnimatedRig(gender, false);
            using var straight = new AnimatedRig(gender, false);
            foreach (var rig in new[] { turning, straight })
            {
                rig.Motion.Play(clip, true);
                rig.Animator.Play(clip, 0, .23f);
                rig.Animator.Update(0);
            }
            turning.Animator.SetLayerWeight(turning.Animator.GetLayerIndex(NativePlayerAnimator.LeftTurnLayer), 1);
            turning.Animator.SetLayerWeight(turning.Animator.GetLayerIndex(NativePlayerAnimator.RightTurnLayer), 1);
            turning.Animator.Update(Frame);
            straight.Animator.Update(Frame);
            int layer = turning.Animator.GetLayerIndex(NativePlayerAnimator.LeftTurnLayer);
            Assert.That(turning.Animator.GetCurrentAnimatorStateInfo(layer).IsName(clip[..^3] + "turnleft"), Is.True);
            AssertPoseEqual(straight.Pose(), turning.Pose(), .1f, 1e-4f, "Zero turn must be an identity delta");
            turning.Motion.SetMovementDirection(-1, 0, .5f);
            turning.Animator.Update(0);
            var initial = turning.Pose();
            Assert.That(MaxAngle(straight.Pose(), initial), Is.GreaterThan(15), "Strafing must sample the authored turn pose.");
            Assert.That(turning.Animator.GetFloat("LeftTurn"), Is.EqualTo(1));
            Assert.That(turning.Animator.GetFloat("RightTurn"), Is.EqualTo(0));
            for (int loop = 0; loop < 5; loop++) turning.Advance(turning.Motion.Duration(clip));
            AssertPoseEqual(initial, turning.Pose(), .2f, .002f, "Turn deltas must not accumulate over run loops");
            turning.Motion.SetMovementDirection(0, 0, .25f);
            Assert.That(turning.Animator.GetFloat("LeftTurn"), Is.EqualTo(.5f).Within(1e-5));
            turning.Motion.SetMovementDirection(0, 0, .25f);
            turning.Animator.Update(0);
            Assert.That(turning.Animator.GetFloat("LeftTurn"), Is.EqualTo(0));
            Assert.That(turning.Animator.GetCurrentAnimatorStateInfo(0).IsName(clip), Is.True);
        }

        [TestCase("male")]
        [TestCase("female")]
        public void ForwardStickNoiseKeepsCombatAndVehiclePosesStraight(string gender)
        {
            using var rig = new AnimatedRig(gender, true);
            foreach (var prefix in new[] { "rifle", "scooter_", "board_" })
            {
                rig.Motion.UpdateLocomotion(.7f, .7f, true, false, prefix, prefix == "rifle", .5f);
                Assert.That(rig.Animator.GetFloat("RightTurn"), Is.EqualTo(.5f), prefix);
                foreach (float drift in new[] { -.08f, .08f })
                {
                    rig.Motion.UpdateLocomotion(drift, .97f, true, false, prefix, prefix == "rifle", .5f);
                    Assert.That(rig.Animator.GetFloat("LeftTurn"), Is.Zero, prefix);
                    Assert.That(rig.Animator.GetFloat("RightTurn"), Is.Zero, prefix);
                }
            }
        }

        [TestCase("male")]
        [TestCase("female")]
        public void ScooterUsesItsOwnTurnLayersAndSwitchingToBoardRestoresOrdinaryTurns(string gender)
        {
            using var rig = new AnimatedRig(gender, true);
            int left = rig.Animator.GetLayerIndex(NativePlayerAnimator.LeftTurnLayer);
            int right = rig.Animator.GetLayerIndex(NativePlayerAnimator.RightTurnLayer);
            rig.Motion.UpdateLocomotion(1, 0, true, false, "scooter_", false, .5f);
            rig.Advance(.3f);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("scooter_run"), Is.True);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(left).IsName("scooter_turnleft"), Is.True);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(right).IsName("scooter_turnright"), Is.True);
            Assert.That(rig.Animator.GetFloat("RightTurn"), Is.EqualTo(1));
            rig.Motion.UpdateLocomotion(1, -1, true, false, "scooter_", false, .5f);
            rig.Advance(.3f);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("scooter_runback"), Is.True);
            Assert.That(rig.Animator.GetFloat("LeftTurn"), Is.EqualTo(.5f));
            Assert.That(rig.Animator.GetFloat("RightTurn"), Is.Zero);
            rig.Motion.UpdateLocomotion(-1, 0, true, false, "board_", false, .5f);
            rig.Advance(.3f);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("board_run"), Is.True);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(left).IsName("turnleft"), Is.True);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(right).IsName("turnright"), Is.True);
        }

        [TestCase("male", false)]
        [TestCase("male", true)]
        [TestCase("female", false)]
        [TestCase("female", true)]
        public void LocomotionKeepsBackwardJumpAndLandingStatesUntilTheyComplete(string gender, bool armed)
        {
            using var rig = new AnimatedRig(gender, false);
            string prefix = armed ? "rifle" : "";
            void Tick(float forward, bool grounded, bool launched = false)
            {
                rig.Motion.UpdateLocomotion(0, forward, grounded, launched, armed, Frame);
                rig.Step(Frame);
            }
            Tick(-1, true);
            for (int i = 0; i < 30; i++) Tick(-1, true);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName(prefix + "runback"), Is.True);
            Tick(-1, false, true);
            for (int i = 0; i < 180; i++) Tick(-1, false);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName(prefix + "jump"), Is.True);
            Tick(-1, true);
            for (int i = 0; i < 24; i++) Tick(-1, true);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName(prefix + "jumplandrun"), Is.True);
            for (int i = 0; i < 180; i++) Tick(-1, true);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName(prefix + "runback"), Is.True);
            AssertFinite(rig.Pose(), "backward jump and landing");
        }

        [TestCase("male")]
        [TestCase("female")]
        public void WalkingTurnsTheStrideWhileKeepingTheHeadForward(string gender)
        {
            using var straight = new AnimatedRig(gender, true);
            using var turning = new AnimatedRig(gender, true);
            float Angle(string bone)
            {
                string path = turning.Paths.Single(p => p.EndsWith("/Bip01 " + bone, StringComparison.Ordinal));
                return Quaternion.Angle(straight.Root.transform.Find(path).rotation, turning.Root.transform.Find(path).rotation);
            }

            foreach (var (side, forward, turn) in new[]
            {
                (-1f, 0f, 1f), (-1f, 1f, .5f), (1f, 1f, .5f), (1f, -.08f, 1f),
                (.08f, 1f, 0f), (1f, -1f, 0f)
            })
            {
                for (int i = 0; i < 65; i++)
                {
                    straight.Motion.UpdateLocomotion(0, 1, true, false, "", false, Frame, walking: true);
                    turning.Motion.UpdateLocomotion(side, forward, true, false, "", false, Frame, walking: true);
                    straight.Step(Frame);
                    turning.Step(Frame);
                }
                Assert.That(turning.Animator.GetCurrentAnimatorStateInfo(0).IsName("walk"), Is.True);
                Assert.That(turning.Animator.GetFloat("LeftTurn"), Is.EqualTo(side < 0 ? turn : 0));
                Assert.That(turning.Animator.GetFloat("RightTurn"), Is.EqualTo(side > 0 ? turn : 0));
                Assert.That(Angle("Pelvis"), Is.EqualTo(90 * turn).Within(6));
                Assert.That(Angle("Spine1"), Is.LessThan(35));
                Assert.That(Angle("Head"), Is.LessThan(10));
            }
        }

        [TestCase("male")]
        [TestCase("female")]
        public void CombatWalkUsesStandingShotsAboveTheStrideAndRunningUsesOriginalUpperClips(string gender)
        {
            using var running = new AnimatedRig(gender, true);
            using var walking = new AnimatedRig(gender, true);
            using var stride = new AnimatedRig(gender, true);
            using var standing = new AnimatedRig(gender, true);
            int layer = walking.Animator.GetLayerIndex(NativePlayerAnimator.CombatWalkLayer);
            int shot = walking.Animator.GetLayerIndex(NativePlayerAnimator.WalkingShotLayer);
            Assert.That(shot, Is.GreaterThan(1));
            Assert.That(layer, Is.GreaterThan(shot));
            int[] spine = Enumerable.Range(0, walking.Paths.Length).Where(i => walking.Paths[i].Contains("/Bip01 Spine")).ToArray();
            int[] legs = Enumerable.Range(0, walking.Paths.Length).Where(i => walking.Paths[i].Contains(" Thigh")).ToArray();
            Assert.That(spine, Is.Not.Empty);
            Assert.That(legs, Is.Not.Empty);
            foreach (var prefix in new[] { "rifle", "pistol", "stick", "rocket", "bomb" })
            {
                for (int i = 0; i < 40; i++)
                {
                    if (i == 22)
                    {
                        running.Motion.Play(prefix + "attack1upper", true);
                        walking.Motion.Play(prefix + "attack1upper", true);
                        standing.Motion.Play(prefix + "attack1", true);
                    }
                    running.Motion.UpdateLocomotion(0, 1, true, false, prefix, true, Frame);
                    walking.Motion.UpdateLocomotion(0, 1, true, false, prefix, true, Frame, walking: true);
                    stride.Motion.UpdateLocomotion(0, 1, true, false, prefix, true, Frame, walking: true);
                    running.Step(Frame);
                    walking.Step(Frame);
                    stride.Step(Frame);
                    standing.Step(Frame);
                    if (i < 20) continue;
                    if (i < 22)
                    {
                        AssertPoseEqual(running.Pose(), walking.Pose(), .1f, .001f, prefix, spine);
                        continue;
                    }
                    bool ranged = prefix != "stick";
                    Assert.That(running.Animator.GetLayerWeight(shot), Is.Zero);
                    Assert.That(walking.Animator.GetLayerWeight(shot), Is.EqualTo(ranged ? 1 : 0));
                    var attack = running.Animator.IsInTransition(1)
                        ? running.Animator.GetNextAnimatorStateInfo(1) : running.Animator.GetCurrentAnimatorStateInfo(1);
                    Assert.That(attack.IsName(prefix + "attack1upper"), Is.True);
                    if (i == 23 && ranged)
                        Assert.That(running.Animator.GetAnimatorTransitionInfo(1).duration, Is.EqualTo(.15f).Within(.001f));
                    AssertPoseEqual(ranged ? standing.Pose() : running.Pose(), walking.Pose(), .1f, .001f, prefix, spine);
                    AssertPoseEqual(stride.Pose(), walking.Pose(), .1f, .001f, prefix, legs);
                }
                Assert.That(walking.Animator.GetLayerWeight(layer), Is.EqualTo(1));
                Assert.That(MaxAngle(running.Pose(), walking.Pose(), legs), Is.GreaterThan(1), prefix);
                walking.Motion.CancelUpperMotion();
                running.Motion.CancelUpperMotion();
            }
            walking.Motion.Play("rifleattack1upper", true);
            walking.Motion.UpdateLocomotion(1, -.08f, true, false, "rifle", true, .5f, walking: true);
            Assert.That(walking.Animator.GetFloat("RightTurn"), Is.EqualTo(1));
            Assert.That(walking.Animator.GetFloat("WalkDirection"), Is.EqualTo(1));
            walking.Motion.UpdateLocomotion(0, 1, false, true, "rifle", true, Frame, walking: true);
            Assert.That(walking.Animator.GetLayerWeight(layer), Is.Zero);
            Assert.That(walking.Animator.GetLayerWeight(shot), Is.Zero);
        }

        [TestCase("male")]
        [TestCase("female")]
        public void RunningShotBlendsInWithoutDelayingTheCueOrSofteningABurst(string gender)
        {
            using var rig = new AnimatedRig(gender, true);
            rig.Motion.UpdateLocomotion(0, 1, true, false, "rifle", true, Frame);
            rig.Advance(.4f);
            int cues = 0;
            void Fire()
            {
                Assert.That(rig.Motion.Play("rifleattack1upper", true), Is.True);
                rig.Motion.QueueWeaponSound(() => cues++);
            }
            Fire();
            rig.Advance(.08f);
            Assert.That(rig.Animator.GetLayerWeight(1), Is.InRange(.4f, .65f));
            rig.Advance(.16f);
            Assert.That(cues, Is.Zero);
            rig.Advance(.02f);
            Assert.That(cues, Is.EqualTo(1));
            Fire();
            rig.Step(Frame);
            Assert.That(rig.Animator.GetLayerWeight(1), Is.EqualTo(1));
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(1).normalizedTime, Is.LessThan(.03f));
            rig.Advance(.25f);
            Assert.That(cues, Is.EqualTo(2));
        }

        [TestCase("male")]
        [TestCase("female")]
        public void SlopePlantingFollowsGroundedStridesAndStopsInTheAirAndWater(string gender)
        {
            using var rig = new AnimatedRig(gender, true);
            foreach (bool armed in new[] { false, true })
            foreach (bool walk in new[] { false, true })
            {
                void Move(float side, float forward, bool slopeAdjusted = false)
                {
                    bool idle = side == 0 && forward == 0;
                    bool slopeStep = !idle && walk && slopeAdjusted;
                    for (int i = 0; i < 60; i++)
                    {
                        rig.Motion.UpdateLocomotion(side, forward, true, false, armed ? "rifle" : "", armed,
                            Frame, walking: walk, slopeAdjusted: slopeAdjusted);
                        rig.Step(Frame);
                        if (i <= 30) continue;
                        Assert.True(rig.Motion.CanPlantFeet(true, true, requireSlope: false), "Unrestricted NPC pose");
                        Assert.AreEqual(idle, rig.Motion.CanPlantFeet(true, false), "Standing only");
                        Assert.AreEqual(slopeStep, rig.Motion.CanPlantFeet(false, true), "Slope walking only");
                        Assert.AreEqual(idle || slopeStep, rig.Motion.CanPlantFeet(true, true), "Both options");
                        Assert.False(rig.Motion.CanPlantFeet(false, false));
                    }
                }
                Move(0, 0);
                Move(0, 1);
                Move(0, 1, slopeAdjusted: true);
                Move(1, 0);
                Move(0, -1, slopeAdjusted: true);
                Move(0, -1);
                Move(0, 0);
                rig.Motion.UpdateLocomotion(0, 1, false, true, "", false, Frame, walking: walk, slopeAdjusted: true);
                rig.Advance(.4f);
                Assert.False(rig.Motion.CanPlantFeet(true, true));
                rig.Motion.UpdateLocomotion(0, 1, true, false, "", false, Frame, inWater: true, walking: walk, slopeAdjusted: true);
                rig.Advance(.4f);
                Assert.False(rig.Motion.CanPlantFeet(true, true));
            }
        }

        [TestCase("male")]
        [TestCase("female")]
        public void WalkingLoopsAndReturnsControlToRunJumpAndCombat(string gender)
        {
            using var rig = new AnimatedRig(gender, false);
            void Expect(string motion, int ticks, bool walk, bool combat = false, bool jump = false)
            {
                for (int i = 0; i < ticks; i++)
                {
                    rig.Motion.UpdateLocomotion(0, 1, !jump, jump && i == 0, combat ? "rifle" : "", combat,
                        Frame, walking: walk);
                    rig.Step(Frame);
                }
                Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName(motion), Is.True, motion);
            }
            Expect("walk", 180, true);
            Expect("run", 30, false);
            Expect("walk", 30, true);
            Expect("riflerun", 30, true, combat: true);
            Expect("riflerun", 30, false, combat: true);
            Expect("walk", 30, true);
            Expect("jump", 120, true, jump: true);
        }

        [TestCase(1, "male")]
        [TestCase(2, "female")]
        public void RemoteGaitCrossfadesBetweenTheSelectedCharactersOwnWalkAndRun(int genderCode, string gender)
        {
            var root = new GameObject("Remote gait");
            try
            {
                var actor = root.AddComponent<NetworkEntityView>();
                actor.Entity = new WorldEntity
                {
                    Kind = WorldEntityKind.Player, Hp = 100, Character = CreationCatalog.Preview(Draft(genderCode))
                };
                actor.Avatar = root.AddComponent<NativeAvatarPreview>();
                actor.Avatar.Apply(actor.Entity.Character);
                Assert.That(actor.Avatar.IsReady, Is.True, actor.Avatar.LastError);
                var animator = actor.Avatar.PlayerAnimation.Animator;
                string skeleton = AssetDatabase.GetAssetPath(Prefab(gender));
                Assert.That(skeleton, Is.Not.Empty);

                void Move(byte direction, int speed, string name, bool blend = false)
                {
                    actor.Entity.MoveDirection = direction;
                    actor.Entity.Speed = speed;
                    actor.PresentPlayerMovement();
                    Assert.That(actor.LastClip, Is.EqualTo(name));
                    animator.Update(Frame);
                    if (blend) Assert.That(animator.IsInTransition(0), Is.True);
                    for (int i = 0; i < 30; i++) animator.Update(Frame);
                    var clip = animator.GetCurrentAnimatorClipInfo(0).Single().clip;
                    Assert.That(NativePlayerAnimator.MotionName(clip), Is.EqualTo(name));
                    Assert.That(AssetDatabase.GetAssetPath(clip), Is.EqualTo(skeleton), name);
                }
                Move(1, 300, "walk");
                Move(1, 380, "walk");
                Move(1, 381, "run", true);
                Move(1, 300, "walk", true);
                Move(1, 800, "run", true);
                Move(1, 300, "walk", true);
                Move(5, 400, "runback");
                actor.Entity.ConditionFlags = 1; // Run power stays active across gait changes.
                Move(5, NativePlayerMotor.DefaultWalkSpeed, "walk");
                Move(1, 1030, "run");
                Move(1, NativePlayerMotor.DefaultWalkSpeed, "walk");
                typeof(NetworkEntityView).GetField("attackUntil", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(actor, Time.time + 1);
                Move(1, NativePlayerMotor.DefaultWalkSpeed, "run");
                actor.Entity.SpecialStateFlags = ProtocolWorld.CombatFlag;
                actor.FinishPlayerAttack(Time.time + 2);
                Move(1, NativePlayerMotor.DefaultWalkSpeed, "run");
                int legs = animator.GetLayerIndex(NativePlayerAnimator.CombatWalkLayer);
                Assert.That(animator.GetLayerWeight(legs), Is.EqualTo(1));
                actor.Entity.SpecialStateFlags = 0;
                Move(1, NativePlayerMotor.DefaultWalkSpeed, "walk");
                Assert.That(animator.GetLayerWeight(legs), Is.Zero);
                Move(0, 0, "stand1");
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [TestCase(1)]
        [TestCase(2)]
        public void RemoteHolsterChangesIdleImmediatelyAndKeepsTheNextRunUnarmed(int gender)
        {
            var root = new GameObject("Remote weapon pose");
            try
            {
                var actor = root.AddComponent<NetworkEntityView>();
                var character = CreationCatalog.Preview(Draft(gender));
                character.Equipment[0] = new EquipmentItem { ItemType = 0, ItemId = 313, Option = 1 };
                actor.Entity = new WorldEntity { Kind = WorldEntityKind.Player, Hp = 100, Character = character };
                actor.Avatar = root.AddComponent<NativeAvatarPreview>();
                actor.Avatar.Apply(character);
                Assert.That(actor.Avatar.IsReady, Is.True, actor.Avatar.LastError);
                var animator = actor.Avatar.PlayerAnimation.Animator;
                void Expect(string name)
                {
                    for (int i = 0; i < 30; i++) animator.Update(Frame);
                    Assert.That(animator.GetCurrentAnimatorStateInfo(0).IsName(name), Is.True, name);
                }
                actor.PresentPlayerMovement();
                Expect("riflestand1");
                actor.Entity.Pose = new PlayerPose(100, true, false, 0, 0);
                actor.PresentWeaponPose();
                Assert.True(actor.Avatar.WeaponHolstered);
                Expect("stand1");
                actor.Entity.Speed = 800;
                actor.Entity.MoveDirection = 1;
                actor.PresentPlayerMovement();
                Expect("run");
                actor.Entity.Pose = new PlayerPose(100, false, false, 0, 0);
                actor.PresentWeaponPose();
                Assert.False(actor.Avatar.WeaponHolstered);
                Expect("riflerun");
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [TestCase(1)]
        [TestCase(2)]
        public void RemoteShotKeepsItsPhaseAcrossStrafingWalkingAndRunning(int gender)
        {
            var root = new GameObject("Remote shot");
            try
            {
                var actor = root.AddComponent<NetworkEntityView>();
                var character = CreationCatalog.Preview(Draft(gender));
                character.Equipment[0] = new EquipmentItem { ItemType = 0, ItemId = 313, Option = 1 };
                actor.Entity = new WorldEntity
                {
                    Kind = WorldEntityKind.Player, Hp = 100, Character = character,
                    Speed = NativePlayerMotor.DefaultWalkSpeed, MoveDirection = 3
                };
                actor.Avatar = root.AddComponent<NativeAvatarPreview>();
                actor.Avatar.Apply(character);
                Assert.That(actor.Avatar.IsReady, Is.True, actor.Avatar.LastError);
                var motion = actor.Avatar.PlayerAnimation;
                var animator = motion.Animator;
                int legs = animator.GetLayerIndex(NativePlayerAnimator.CombatWalkLayer);
                int shot = animator.GetLayerIndex(NativePlayerAnimator.WalkingShotLayer);
                void Step()
                {
                    animator.Update(Frame);
                    AnimatorLateUpdate.Invoke(motion, null);
                }
                actor.PresentPlayerMovement();
                for (int i = 0; i < 30; i++) Step();
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).IsName("walk"), Is.True);
                actor.Animate("attack1");
                float phase = 0;
                foreach (int speed in new[] { NativePlayerMotor.DefaultWalkSpeed, 800, NativePlayerMotor.DefaultWalkSpeed })
                {
                    actor.Entity.Speed = speed;
                    actor.PresentPlayerMovement();
                    for (int i = 0; i < 8; i++) Step();
                    var upper = animator.GetCurrentAnimatorStateInfo(1);
                    Assert.That(upper.IsName("rifleattack1upper"), Is.True);
                    Assert.That(upper.normalizedTime, Is.GreaterThan(phase));
                    phase = upper.normalizedTime;
                    Assert.That(animator.GetFloat("RightTurn"), Is.EqualTo(1));
                    Assert.That(animator.GetLayerWeight(legs), Is.EqualTo(speed == 800 ? 0 : 1));
                    Assert.That(animator.GetLayerWeight(shot), Is.EqualTo(speed == 800 ? 0 : 1));
                }
                actor.FinishPlayerAttack(Time.time + 1);
                for (int i = 0; i < 100; i++) Step();
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).IsName("walk"), Is.True);
                Assert.That(animator.GetLayerWeight(shot), Is.Zero);
                Assert.That(animator.GetLayerWeight(legs), Is.Zero);
                Assert.That(animator.GetLayerWeight(1), Is.Zero);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [TestCase("", false)]
        [TestCase("rifle", true)]
        [TestCase("scooter_", false)]
        public void MovementTakesOverTheStartingPoseWithoutReenteringIt(string prefix, bool ready)
        {
            using var rig = new AnimatedRig("female", false);
            if (prefix.Length != 0) rig.Motion.Play(prefix + (ready ? "ready" : "stand1"), true);
            rig.Advance(.2f);
            var pose = rig.Animator.GetCurrentAnimatorStateInfo(0);
            rig.Motion.UpdateLocomotion(0, 0, true, false, prefix, ready, Frame);
            rig.Step(Frame);
            Assert.That(rig.Animator.IsInTransition(0), Is.False);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).fullPathHash, Is.EqualTo(pose.fullPathHash));
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).normalizedTime, Is.GreaterThan(pose.normalizedTime));
        }

        [TestCase("male", "rifle")]
        [TestCase("female", "stick")]
        public void ControllerHandlesMovementAndLandingFromParametersAlone(string gender, string prefix)
        {
            using var rig = new AnimatedRig(gender, false);
            var animator = rig.Animator;
            void Expect(string suffix, float seconds = .2f)
            {
                rig.Advance(seconds);
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).IsName(prefix + suffix), Is.True, suffix);
            }

            animator.SetBool("Locomotion", true);
            animator.SetInteger("Stance", Array.IndexOf(NativePlayerAnimator.Stances, prefix));
            animator.SetTrigger("PlayMotion");
            Expect("stand1");
            animator.SetBool("Ready", true);
            Expect("ready");
            animator.SetBool("Moving", true);
            animator.SetInteger("Forward", 1);
            Expect("run");
            animator.SetInteger("Forward", -1);
            Expect("runback");
            animator.SetBool("Airborne", true);
            Expect("jumpstart");
            Expect("jump", rig.Motion.Duration(prefix + "jumpstart") + .2f);
            animator.SetBool("Moving", false);
            animator.SetInteger("Forward", 0);
            animator.SetBool("Airborne", false);
            Expect("jumpend");
            Expect("ready", rig.Motion.Duration(prefix + "jumpend") + .4f);
        }

        [TestCase(0, 0, "swimidle")]
        [TestCase(0, 1, "swim")]
        [TestCase(0, -1, "swimback")]
        [TestCase(1, 0, "swimright")]
        [TestCase(-1, 0, "swimleft")]
        [TestCase(1, 1, "swim")]
        [TestCase(-1, -1, "swimback")]
        public void WaterContactUsesSwimmingMotions(int side, int forward, string clip)
        {
            using var rig = new AnimatedRig("male", false);
            var heard = new List<string>();
            rig.Motion.VoiceCue = heard.Add;
            rig.Motion.UpdateLocomotion(side, forward, true, false, "rifle", true, Frame, inWater: true);
            rig.Advance(.2f);
            Assert.That(heard, Is.Empty);
            rig.Advance(.05f);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName(clip), Is.True, clip);
            rig.Advance(.05f);
            CollectionAssert.AreEqual(new[] { clip }, heard);
            rig.Advance(rig.Motion.Duration(clip));
            CollectionAssert.AreEqual(new[] { clip, clip }, heard);
            rig.Motion.UpdateLocomotion(0, 0, true, false, "rifle", true, Frame);
            rig.Advance(rig.Motion.Duration(clip));
            CollectionAssert.AreEqual(new[] { clip, clip, "waterExit" }, heard);
            rig.Motion.UpdateLocomotion(0, 0, true, false, "rifle", true, Frame);
            rig.Advance(rig.Motion.Duration(clip));
            CollectionAssert.AreEqual(new[] { clip, clip, "waterExit" }, heard,
                "Swimming sounds must stop on dry land and the exit splash must play only once.");
            rig.Motion.UpdateLocomotion(side, forward, true, false, "rifle", true, Frame, inWater: true);
            CollectionAssert.AreEqual(new[] { clip, clip, "waterExit", "waterEnter" }, heard);
        }

        [TestCase("male", "stick", "rocket")]
        [TestCase("female", "pistol", "bomb")]
        [TestCase("male", "", "rifle")]
        public void LocomotionPreservesRunPhaseAndUsesCurrentWeaponAfterSwimming(string gender, string first, string second)
        {
            using var rig = new AnimatedRig(gender, false);
            void Move(string prefix, int forward, bool water = false)
            {
                for (int frame = 0; frame < 30; frame++)
                {
                    rig.Motion.UpdateLocomotion(0, forward, true, false, prefix, true, Frame, inWater: water);
                    rig.Step(Frame);
                }
            }
            Move(first, 1);
            var before = rig.Animator.GetCurrentAnimatorStateInfo(0);
            Assert.That(before.IsName(first + "run"), Is.True);
            Move(first, 1);
            Assert.That(rig.Animator.IsInTransition(0), Is.False);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).normalizedTime,
                Is.EqualTo(before.normalizedTime + 30 * Frame / rig.Motion.Duration(first + "run")).Within(.001f));
            Move(second, 1);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName(second + "run"), Is.True);
            Move(second, -1, true);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("swimback"), Is.True);
            Move(second, 0);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName(second + "ready"), Is.True);
        }

        [TestCase("male", "rifle")]
        [TestCase("female", "")]
        public void LaunchWhileAirborneRestartsJumpAndStationaryLandingReturnsToIdle(string gender, string prefix)
        {
            using var rig = new AnimatedRig(gender, false);
            void Launch()
            {
                rig.Motion.UpdateLocomotion(0, 0, false, true, prefix, false, Frame);
                rig.Advance(.2f);
                Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName(prefix + "jumpstart"), Is.True);
            }
            Launch();
            rig.Advance(rig.Motion.Duration(prefix + "jumpstart") + .2f);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName(prefix + "jump"), Is.True);
            Launch();
            rig.Motion.UpdateLocomotion(0, 0, true, false, prefix, false, Frame);
            rig.Advance(.2f);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName(prefix + "jumpend"), Is.True);
            rig.Advance(rig.Motion.Duration(prefix + "jumpend") + .3f);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName(prefix + "stand1"), Is.True);
        }

        [TestCase("male")]
        [TestCase("female")]
        public void ExplicitActionsInterruptLocomotionWithoutStaleRunRequests(string gender)
        {
            using var rig = new AnimatedRig(gender, false);
            rig.Motion.UpdateLocomotion(0, 1, true, false, "rifle", false, Frame);
            rig.Advance(.25f);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("riflerun"), Is.True);
            Assert.That(rig.Motion.Play("hello", true), Is.True);
            rig.Advance(.25f);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("hello"), Is.True);
            rig.Motion.UpdateLocomotion(0, -1, true, false, "rifle", false, Frame);
            rig.Advance(.25f);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("riflerunback"), Is.True);
            Assert.That(rig.Motion.Play("die"), Is.True);
            rig.Advance(.25f);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("die"), Is.True);
            rig.Advance(rig.Motion.Duration("die") + .3f);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("death"), Is.True);
        }

        [TestCase("male", "stand1")]
        [TestCase("male", "run")]
        [TestCase("female", "stand1")]
        [TestCase("female", "run")]
        [TestCase("male", "board_stand1")]
        [TestCase("male", "board_run")]
        [TestCase("male", "board_runback")]
        [TestCase("male", "board_jump")]
        [TestCase("male", "scooter_stand1")]
        [TestCase("male", "scooter_run")]
        [TestCase("male", "scooter_runback")]
        [TestCase("male", "scooter_jump")]
        [TestCase("female", "board_stand1")]
        [TestCase("female", "board_run")]
        [TestCase("female", "board_runback")]
        [TestCase("female", "board_jump")]
        [TestCase("female", "scooter_stand1")]
        [TestCase("female", "scooter_run")]
        [TestCase("female", "scooter_runback")]
        [TestCase("female", "scooter_jump")]
        public void LocomotionRepeatsTheSamePoseAfterACompleteLoop(string gender, string clip)
        {
            using var rig = new AnimatedRig(gender, false);
            rig.Animator.Play(clip, 0, .23f);
            rig.Animator.Update(0);
            var before = rig.Pose();
            float normalized = rig.Animator.GetCurrentAnimatorStateInfo(0).normalizedTime;
            rig.Advance(rig.Motion.Duration(clip));
            var state = rig.Animator.GetCurrentAnimatorStateInfo(0);
            Assert.That(rig.Animator.IsInTransition(0), Is.False, "Loop end events must not introduce an automatic reset blend.");
            Assert.That(state.IsName(clip), Is.True);
            Assert.That(state.loop, Is.True);
            Assert.That(state.normalizedTime, Is.EqualTo(normalized + 1).Within(.001));
            AssertPoseEqual(before, rig.Pose(), .05f, 1e-4f, "loop boundary");
            Assert.That(MaxAngle(rig.BindPose, before), Is.GreaterThan(5), "The loop must evaluate an authored pose.");
        }

        [TestCase("male", "board_stand1")]
        [TestCase("female", "board_stand1")]
        [TestCase("male", "scooter_stand1")]
        [TestCase("female", "scooter_stand1")]
        public void VehicleIdleEndCallbackDoesNotRewindItsActiveLoop(string gender, string clip)
        {
            using var rig = new AnimatedRig(gender, false);
            float duration = rig.Motion.Duration(clip), end = NativeVehicleAnimation.EndSeconds(clip);
            rig.Animator.Play(clip, 0, (end - Frame) / duration);
            rig.Animator.Update(0);
            rig.Advance(Frame * 3);
            float before = rig.Animator.GetCurrentAnimatorStateInfo(0).normalizedTime;
            // The original stand1 callback CrossFades to the same mounted idle.
            // Its wrapper does not rewind the AnimationState; repeat requests stay idempotent.
            Assert.That(rig.Motion.Play(clip), Is.True);
            rig.Step(Frame);
            Assert.That(rig.Animator.IsInTransition(0), Is.False);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).normalizedTime, Is.EqualTo(before + Frame / duration).Within(.001f));
        }

        [TestCase("male", "board_jumpstart", "board_jump")]
        [TestCase("male", "board_jumpend", "board_stand1")]
        [TestCase("male", "board_jumplandrun", "board_run")]
        [TestCase("male", "scooter_jumpstart", "scooter_jump")]
        [TestCase("male", "scooter_jumpend", "scooter_stand1")]
        [TestCase("male", "scooter_jumplandrun", "scooter_run")]
        [TestCase("female", "board_jumpstart", "board_jump")]
        [TestCase("female", "board_jumpend", "board_stand1")]
        [TestCase("female", "board_jumplandrun", "board_run")]
        [TestCase("female", "scooter_jumpstart", "scooter_jump")]
        [TestCase("female", "scooter_jumpend", "scooter_stand1")]
        [TestCase("female", "scooter_jumplandrun", "scooter_run")]
        public void VehicleClampEntersAtPoint15AndReturnsAtItsSourceEventWithPoint3Blend(string gender, string clip, string successor)
        {
            using var rig = new AnimatedRig(gender, false);
            Assert.That(rig.Motion.Play(clip), Is.True);
            rig.Step(Frame);
            Assert.That(rig.Animator.IsInTransition(0), Is.True);
            Assert.That(rig.Animator.GetNextAnimatorStateInfo(0).IsName(clip), Is.True);
            Assert.That(rig.Animator.GetAnimatorTransitionInfo(0).duration, Is.EqualTo(.15f).Within(.00001f));
            rig.Advance(.2f);
            float end = NativeVehicleAnimation.EndSeconds(clip);
            rig.Animator.Play(clip, 0, (end - Frame) / rig.Motion.Duration(clip));
            rig.Animator.Update(0);
            Assert.That(rig.Animator.IsInTransition(0), Is.False);
            rig.Advance(Frame * 3);
            Assert.That(rig.Animator.IsInTransition(0), Is.True);
            Assert.That(rig.Animator.GetNextAnimatorStateInfo(0).IsName(successor), Is.True);
            Assert.That(rig.Animator.GetAnimatorTransitionInfo(0).duration, Is.EqualTo(.3f).Within(.00001f));
            rig.Advance(.15f);
            Assert.That(rig.Animator.IsInTransition(0), Is.True, "The original return must retain its full .3 second blend.");
            rig.Advance(.2f);
            Assert.That(rig.Animator.IsInTransition(0), Is.False);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName(successor), Is.True);
        }

        [TestCase("male")]
        [TestCase("female")]
        public void IdleToRunBlendsThroughRealPosesAndRepeatedRequestsDoNotRestart(string gender)
        {
            using var rig = new AnimatedRig(gender, false);
            rig.Animator.Play("stand1", 0, .2f);
            rig.Animator.Update(0);
            var previous = rig.Pose();
            Assert.That(rig.Motion.Play("run"), Is.True);
            rig.Step(Frame);
            Assert.That(rig.Animator.IsInTransition(0), Is.True);
            for (int i = 0; i < 35; i++)
            {
                var pose = rig.Pose();
                AssertFinite(pose, "idle/run blend");
                Assert.That(MaxAngle(previous, pose), Is.LessThan(25), "A blend must not snap through the bind pose.");
                Assert.That(MaxAngle(rig.BindPose, pose), Is.GreaterThan(5), "The avatar entered the bind pose.");
                previous = pose;
                Assert.That(rig.Motion.Play("run"), Is.True);
                rig.Step(Frame);
            }
            Assert.That(rig.Animator.IsInTransition(0), Is.False);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("run"), Is.True);
            float time = rig.Animator.GetCurrentAnimatorStateInfo(0).normalizedTime;
            rig.Motion.Play("run");
            rig.Step(Frame);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).normalizedTime, Is.GreaterThan(time));
            rig.Motion.Play("run", true);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).normalizedTime, Is.LessThan(.01f), "Explicit restart must restart an already active state.");
        }

        [TestCase("male")]
        [TestCase("female")]
        public void ReturningToIdleCancelsAnActiveRunTransitionWithoutRepeatedIdleResets(string gender)
        {
            using var rig = new AnimatedRig(gender, false);
            string idle = "stand1";
            rig.Animator.Play(idle, 0, .2f);
            rig.Animator.Update(0);
            Assert.That(rig.Motion.Play("run"), Is.True);
            rig.Advance(Frame * 4);
            Assert.That(rig.Animator.IsInTransition(0), Is.True);
            Assert.That(rig.Animator.GetNextAnimatorStateInfo(0).IsName("run"), Is.True);
            var previous = rig.Pose();
            Assert.That(rig.Motion.Play("stand1"), Is.True);
            rig.Step(Frame);
            var target = rig.Animator.IsInTransition(0) ? rig.Animator.GetNextAnimatorStateInfo(0) : rig.Animator.GetCurrentAnimatorStateInfo(0);
            Assert.That(target.IsName(idle), Is.True, "Returning to the current idle state must cancel the pending run state.");
            for (int i = 0; i < 36; i++)
            {
                var pose = rig.Pose();
                Assert.That(MaxAngle(previous, pose), Is.LessThan(25), "Cancelling locomotion must preserve pose continuity.");
                Assert.That(MaxAngle(rig.BindPose, pose), Is.GreaterThan(5), "Cancelling locomotion entered the bind pose.");
                previous = pose;
                Assert.That(rig.Motion.Play("stand1"), Is.True);
                rig.Step(Frame);
            }
            Assert.That(rig.Animator.IsInTransition(0), Is.False);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName(idle), Is.True);
            float normalized = rig.Animator.GetCurrentAnimatorStateInfo(0).normalizedTime;
            for (int i = 0; i < 12; i++) { rig.Motion.Play("stand1"); rig.Step(Frame); }
            Assert.That(rig.Animator.IsInTransition(0), Is.False, "Repeated idle requests must not start self-transitions.");
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).normalizedTime,
                Is.EqualTo(normalized + Frame * 12 / rig.Motion.Duration("stand1")).Within(.001f));
        }

        [TestCase("male")]
        [TestCase("female")]
        public void SameFrameIdleCancelsQueuedRunWithoutDroppingTheUpperAttack(string gender)
        {
            using var rig = new AnimatedRig(gender, false);
            Assert.That(rig.Motion.Play("run"), Is.True);
            Assert.That(rig.Motion.Play("rifleattack1upper"), Is.True);
            Assert.That(rig.Motion.Play("stand1"), Is.True);
            rig.Advance(.2f);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("stand1"), Is.True);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(1).IsName("rifleattack1upper"), Is.True);
        }

        [TestCase("male", 3, "pistol")]
        [TestCase("female", 10, "bomb")]
        public void EquippedLocomotionSelectsMatchingReadyPoseAndDelaysFallMotionOnShallowEdges(string gender, int equipType, string prefix)
        {
            using var rig = new AnimatedRig(gender, false);
            Assert.That(WorldWeaponCatalog.AnimationPrefix(equipType), Is.EqualTo(prefix));
            void Tick(float forward, bool grounded, float vertical)
            {
                rig.Motion.UpdateLocomotion(0, forward, grounded, false, prefix, true, Frame, vertical);
                rig.Advance(.2f);
            }
            Tick(0, true, 0);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName(prefix + "ready"), Is.True);
            Tick(-1, false, -2);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName(prefix + "runback"), Is.True);
            Tick(-1, false, -6);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName(prefix + "jumpstart"), Is.True);
        }

        [Test]
        public void TutorialRenderGateFreezesTheIndependentPlayerRoot()
        {
            using var rig = new AnimatedRig("male", false);
            var root = new GameObject("Tutorial render gate test");
            try
            {
                var owner = root.AddComponent<TutorialController>();
                typeof(TutorialController).GetProperty(nameof(TutorialController.Player)).SetValue(owner, rig.Root.transform);
                typeof(TutorialController).GetProperty(nameof(TutorialController.ViewCamera)).SetValue(owner, root.AddComponent<Camera>());
                typeof(TutorialController).GetField("worldStream", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(owner, root.AddComponent<WorldStreamer>());
                var gateType = typeof(TutorialCinematics).GetNestedType("PresentationGate", BindingFlags.NonPublic);
                rig.Motion.Play("staying", true);
                using (var gate = (IDisposable)Activator.CreateInstance(gateType, new object[] { owner }))
                {
                    Assert.That(rig.Animator.speed, Is.Zero);
                    rig.Advance(2f);
                    Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("staying"), Is.True);
                }
                Assert.That(rig.Animator.speed, Is.EqualTo(1));
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [TestCase("male", "jumpstart")]
        [TestCase("female", "riflejumpend")]
        [TestCase("male", "stun")]
        [TestCase("female", "die")]
        public void MotionVoiceFollowsClipTimeAndCancelsOnInterruption(string gender, string clip)
        {
            using var rig = new AnimatedRig(gender, false);
            var heard = new List<string>();
            rig.Motion.VoiceCue = heard.Add;
            Assert.That(rig.Motion.Play(clip, true), Is.True);
            rig.Advance(.2f);
            rig.Motion.TickMotionSound();
            Assert.That(heard, Is.Empty);
            rig.Motion.Play("stand1", true);
            rig.Advance(.3f);
            rig.Motion.TickMotionSound();
            Assert.That(heard, Is.Empty);

            rig.Motion.Play(clip, true);
            rig.Advance(.26f);
            rig.Motion.TickMotionSound();
            rig.Advance(.1f);
            rig.Motion.TickMotionSound();
            CollectionAssert.AreEqual(new[] { clip }, heard);
        }

        [TestCase("male", "slide", "slide")]
        [TestCase("female", "slide", "slide")]
        [TestCase("male", "ropedown", "SFX_Zipline_Final.wav")]
        [TestCase("female", "ropedown", "SFX_Zipline_Final.wav")]
        [TestCase("male", "luncher", "Avatar_Flying.wav")]
        [TestCase("female", "luncher", "Avatar_Flying.wav")]
        public void TraversalCuesFollowTheMotionAndStopOnExit(string gender, string motion, string cue)
        {
            using var rig = new AnimatedRig(gender, false);
            var sounds = new List<string>();
            var voices = new List<string>();
            rig.Motion.SourceSound += sounds.Add;
            rig.Motion.VoiceCue = voices.Add;
            Assert.That(rig.Motion.Play(motion, true), Is.True);
            rig.Advance(.2f);
            rig.Motion.Play("stand1", true);
            rig.Advance(.3f);
            Assert.That(sounds, Is.Empty);
            Assert.That(voices, Is.Empty);

            rig.Motion.Play(motion, true);
            rig.Advance(.27f);
            var heard = motion == "slide" ? voices : sounds;
            CollectionAssert.AreEqual(new[] { cue }, heard);
            rig.Advance(rig.Motion.Duration(motion));
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName(motion), Is.True);
            Assert.That(heard.Count, Is.EqualTo(motion == "luncher" ? 1 : 2));
            Assert.That(motion == "slide" ? sounds : voices, Is.Empty);
            if (motion == "slide")
            {
                rig.Motion.UpdateLocomotion(0, 1, false, true, true, Frame);
                rig.Advance(.2f);
                Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("riflejumpstart"), Is.True);
                rig.Advance(.8f);
                Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("riflejump"), Is.True,
                    "The takeoff end event precedes the last blend keys.");
            }
        }

        [TestCase("male", "jumpstart", "jump")]
        [TestCase("female", "jumpstart", "jump")]
        [TestCase("male", "jumplandrun", "run")]
        [TestCase("female", "jumplandrun", "run")]
        [TestCase("male", "hello", "stand1")]
        [TestCase("female", "hello", "stand1")]
        [TestCase("male", "die", "death")]
        [TestCase("female", "die", "death")]
        public void OneShotReturnsToAnAnimatedSuccessor(string gender, string clip, string successor)
        {
            using var rig = new AnimatedRig(gender, false);
            Assert.That(rig.Motion.Play(clip), Is.True);
            float elapsed = 0, duration = rig.Motion.Duration(clip) + .5f;
            var previous = rig.Pose();
            while (elapsed < duration)
            {
                rig.Step(Frame);
                Assert.That(rig.Animator.GetCurrentAnimatorClipInfo(0), Is.Not.Empty, clip);
                var pose = rig.Pose();
                AssertFinite(pose, clip);
                Assert.That(MaxAngle(previous, pose), Is.LessThan(45), clip + " must blend through its entry and exit.");
                Assert.That(MaxAngle(rig.BindPose, pose), Is.GreaterThan(5), clip + " entered the bind pose.");
                previous = pose;
                elapsed += Frame;
            }
            Assert.That(rig.Animator.IsInTransition(0), Is.False, clip);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName(successor), Is.True, clip);
            Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).loop, Is.True, successor);
        }

        [TestCase(1)]
        [TestCase(2)]
        public void StandingKeepsTheFootCenterStillAndReleasesItForRunning(int gender)
        {
            var root = new GameObject("Standing preview");
            try
            {
                var avatar = root.AddComponent<NativeAvatarPreview>();
                avatar.Apply(CreationCatalog.Preview(Draft(gender)));
                Assert.That(avatar.IsReady, Is.True, avatar.LastError);
                var motion = avatar.PlayerAnimation;
                // Clothing prefabs retain their own copies of the source skeleton.
                var rig = motion.transform.Find("m/Bip01");
                if (!rig) rig = motion.transform.Find("w/Bip01");
                Assert.IsTrue(rig, "Missing avatar skeleton");
                var feet = rig.GetComponentsInChildren<Transform>().Where(t => t.name.EndsWith(" Toe0")).ToArray();
                Assert.That(feet.Length, Is.EqualTo(2));
                Vector3 Center() => (feet[0].position + feet[1].position) * .5f;
                var start = Center();
                var origin = motion.transform.localPosition;
                for (int frame = 0; frame < 24; frame++)
                {
                    motion.Animator.Update(motion.Duration("stand1") / 24);
                    avatar.FinishPose();
                    Assert.That(Vector3.Distance(Center(), start), Is.LessThan(.001f), "Idle frame " + frame);
                }
                motion.Play("run", true);
                avatar.FinishPose();
                Assert.That(motion.transform.localPosition, Is.EqualTo(origin));
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [TestCase(1)]
        [TestCase(2)]
        public void RemoteLauncherHoldsTheFlightPoseAndRestoresWeaponsOnLanding(int gender)
        {
            const int playerId = 71;
            var session = new WorldEntitySession(1);
            var enter = new byte[232];
            Protocol0104.Write32(enter, 0, playerId);
            Protocol0104.Write32(enter, 88, 100);
            session.Apply(new ProtocolFrame(ProtocolWorld.PlayerEnter, enter));
            Assert.That(session.TryGet(WorldEntityKind.Player, playerId, out var entity), Is.True);
            entity.Character = CreationCatalog.Preview(Draft(gender));
            entity.Character.Equipment[0] = new EquipmentItem { ItemType = 0, ItemId = 165, Option = 1 };
            var root = new GameObject("Remote launcher");
            try
            {
                var actor = root.AddComponent<NetworkEntityView>();
                actor.Entity = entity;
                actor.Avatar = root.AddComponent<NativeAvatarPreview>();
                actor.Avatar.Apply(entity.Character);
                Assert.That(actor.Avatar.IsReady, Is.True, actor.Avatar.LastError);
                var animator = actor.Avatar.PlayerAnimation.Animator;
                var weapon = animator.GetComponentsInChildren<Transform>()
                    .Where(t => t.name == "Bip01 Rweapon01" || t.name == "Bip01 Lweapon01")
                    .SelectMany(t => t.GetComponentsInChildren<Renderer>()).First(r => r.enabled);
                actor.PresentPlayerMovement();
                session.Changed += update =>
                {
                    actor.Entity = update.Entity;
                    actor.PresentPlayerMovement();
                };
                void Move(uint type, float lateral, float vertical, long time)
                {
                    var payload = new byte[52];
                    ProtocolLauncher.Movement((0, 0, 0), lateral, 0, vertical, 0).CopyTo(payload, 0);
                    Protocol0104.Write32(payload, 40, playerId);
                    Protocol0104.Write64(payload, 44, time);
                    Assert.That(session.Apply(new ProtocolFrame(type, payload)), Is.True);
                }

                Move(ProtocolLauncher.Broadcast, 10, 8, 100);
                animator.Update(.35f);
                var pose = animator.GetCurrentAnimatorStateInfo(0);
                Assert.That(pose.IsName("luncher"), Is.True);
                Assert.That(weapon.enabled, Is.False);
                Move(ProtocolLauncher.Broadcast, 10, -4, 101);
                animator.Update(.05f);
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).normalizedTime, Is.GreaterThan(pose.normalizedTime));
                Move(ProtocolLauncher.Broadcast, 0, 0, 102);
                Move(ProtocolLauncher.Broadcast, 10, 8, 100);
                // Evaluate the landing request before advancing the full blend interval.
                animator.Update(0);
                animator.Update(.3f);
                Assert.That(actor.Entity.LauncherFlight, Is.False);
                Assert.That(actor.LastClip, Is.EqualTo("stand1"));
                Assert.That(weapon.enabled, Is.True);
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).IsName("luncher"), Is.False);
                Move(ProtocolWorld.PlayerJumpPad, 0, 8, 103);
                Assert.That(actor.Entity.Jumping, Is.True);
                Assert.That(actor.Entity.LauncherFlight, Is.False);
                Assert.That(actor.LastClip, Is.EqualTo("jumpstart"));
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [TestCase(1)]
        [TestCase(2)]
        public void RemoteDamageFallsOnceAndHoldsUntilRevival(int gender)
        {
            var root = new GameObject("Replica damage regression");
            try
            {
                var actor = root.AddComponent<NetworkEntityView>();
                actor.Entity = new WorldEntity { Kind = WorldEntityKind.Player, Character = CreationCatalog.Preview(Draft(gender)), Hp = 75 };
                actor.Avatar = root.AddComponent<NativeAvatarPreview>();
                actor.Avatar.Apply(actor.Entity.Character);
                Assert.That(actor.Avatar.IsReady, Is.True, actor.Avatar.LastError);
                var motion = actor.Avatar.PlayerAnimation;
                var animator = motion.Animator;
                int damage = animator.GetLayerIndex(NativePlayerAnimator.DamageLayer);
                void Advance(float seconds)
                {
                    for (float t = 0; t < seconds; t += Frame)
                    {
                        animator.Update(Frame);
                        AnimatorLateUpdate.Invoke(motion, null);
                    }
                }

                actor.Animate("attack1");
                actor.PresentPlayerHealth(100);
                Advance(.1f);
                Assert.That(animator.GetLayerWeight(damage), Is.Positive);
                actor.Entity.Hp = 0;
                actor.PresentPlayerHealth(75);
                Advance(.25f);
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).IsName("die"), Is.True);
                Assert.That(animator.GetLayerWeight(damage), Is.Zero);
                Assert.That(animator.GetLayerWeight(1), Is.Zero);
                actor.PresentPlayerHealth(0);
                actor.Animate("run");
                actor.Animate("attack1");
                Advance(motion.Duration("die") + .5f);
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).IsName("death"), Is.True);
                Assert.That(animator.GetLayerWeight(1), Is.Zero);
                actor.Entity.Hp = 100;
                actor.PresentPlayerHealth(0);
                Advance(.3f);
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).IsName("stand1"), Is.True);
                Assert.That(animator.GetLayerWeight(damage), Is.Zero);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [TestCase("male")]
        [TestCase("female")]
        public void WoundAddsRecoilWithoutInterruptingTheAttack(string gender)
        {
            using var hit = new AnimatedRig(gender, false);
            using var control = new AnimatedRig(gender, false);
            foreach (var rig in new[] { hit, control })
            {
                rig.Motion.Play("rifleready", true);
                rig.Motion.Play("rifleattack1upper", true);
                rig.Advance(.05f);
            }
            int layer = hit.Animator.GetLayerIndex(NativePlayerAnimator.DamageLayer);
            Assert.That(layer, Is.GreaterThan(1));
            Assert.That(hit.Motion.Play(NativePlayerAnimator.DamageClip, true), Is.True);
            hit.Step(0);
            AssertPoseEqual(control.Pose(), hit.Pose(), .25f, .001f, "The first wound sample must be neutral");
            hit.Advance(.1f);
            control.Advance(.1f);
            Assert.That(hit.Animator.GetCurrentAnimatorStateInfo(1).fullPathHash, Is.EqualTo(control.Animator.GetCurrentAnimatorStateInfo(1).fullPathHash));
            var arms = hit.Paths.Select((path, i) => (path, i)).Where(p => p.path.Contains(" UpperArm", StringComparison.Ordinal)).Select(p => p.i).ToArray();
            Assert.That(MaxAngle(control.Pose(), hit.Pose(), arms), Is.GreaterThan(1));
            hit.Motion.Play(NativePlayerAnimator.DamageClip, true);
            hit.Advance(.08f);
            Assert.That(hit.Animator.GetCurrentAnimatorStateInfo(layer).normalizedTime, Is.GreaterThan(.25f));
            hit.Advance(.8f);
            control.Advance(.08f);
            control.Advance(.8f);
            Assert.That(hit.Animator.GetLayerWeight(layer), Is.Zero);
            AssertPoseEqual(control.Pose(), hit.Pose(), .1f, 1e-4f, "Damage must release the underlying pose");
        }

        [TestCase("male")]
        [TestCase("female")]
        public void WeaponChangeUsesTheAuthoredUpperBodyMotionWhileRunning(string gender)
        {
            using var rig = new AnimatedRig(gender, false);
            rig.Motion.Play("stickrun", true);
            rig.Advance(.1f);
            Assert.IsTrue(rig.Motion.Play("sheath"));
            rig.Step(.01f);
            Assert.That(rig.Animator.GetAnimatorTransitionInfo(1).duration, Is.EqualTo(.15f).Within(.001f));
            rig.Advance(.22f);
            Assert.IsTrue(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("stickrun"));
            Assert.IsTrue(rig.Animator.GetCurrentAnimatorStateInfo(1).IsName("sheath"));
            Assert.That(rig.Animator.GetLayerWeight(1), Is.GreaterThan(.95f));
            rig.Advance(.26f);
            Assert.IsTrue(rig.Animator.GetNextAnimatorStateInfo(1).IsName("Empty"), "Return starts at the original 0.417 s end event.");
            rig.Advance(.25f);
            Assert.That(rig.Animator.GetLayerWeight(1), Is.Zero);
            Assert.IsTrue(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("stickrun"));
        }

        [TestCase("male")]
        [TestCase("female")]
        public void UpperAttackPreservesRunningLegsAndReleasesItsPoseOnExit(string gender)
        {
            using var attacking = new AnimatedRig(gender, false);
            using var running = new AnimatedRig(gender, false);
            foreach (var rig in new[] { attacking, running })
            {
                rig.Animator.Play("run", 0, .2f);
                rig.Animator.Update(0);
            }
            Assert.That(attacking.Motion.Play("rifleattack1upper"), Is.True);
            var legs = attacking.Paths.Select((path, i) => (path, i)).Where(p => p.path.Contains(" Thigh", StringComparison.Ordinal)
                || p.path.Contains(" Calf", StringComparison.Ordinal) || p.path.Contains(" Foot", StringComparison.Ordinal)).Select(p => p.i).ToArray();
            var arms = attacking.Paths.Select((path, i) => (path, i)).Where(p => p.path.Contains(" UpperArm", StringComparison.Ordinal)
                || p.path.Contains(" Forearm", StringComparison.Ordinal)).Select(p => p.i).ToArray();
            Assert.That(legs, Is.Not.Empty); Assert.That(arms, Is.Not.Empty);
            float peakUpperDifference = 0;
            float duration = attacking.Motion.Duration("rifleattack1upper") + .6f;
            var previous = attacking.Pose();
            for (float elapsed = 0; elapsed < duration; elapsed += Frame)
            {
                attacking.Step(Frame); running.Step(Frame);
                var attackPose = attacking.Pose(); var runPose = running.Pose();
                AssertPoseEqual(runPose, attackPose, .05f, 1e-4f, "Upper attack must preserve locomotion", legs);
                Assert.That(MaxAngle(previous, attackPose, arms), Is.LessThan(25), "Upper attack must fade out without snapping to locomotion.");
                peakUpperDifference = Mathf.Max(peakUpperDifference, MaxAngle(runPose, attackPose, arms));
                previous = attackPose;
            }
            Assert.That(peakUpperDifference, Is.GreaterThan(5), "Upper attack never animated the arms.");
            Assert.That(attacking.Animator.GetCurrentAnimatorStateInfo(1).IsName("Empty"), Is.True);
            AssertPoseEqual(running.Pose(), attacking.Pose(), .1f, 1e-4f, "The completed upper attack must release its previous pose");
            var layer = ((AnimatorController)((AnimatorOverrideController)Profile(gender).Controller).runtimeAnimatorController).layers.Single(l => l.name == NativePlayerAnimator.UpperLayer);
            Assert.That(layer.avatarMask, Is.Not.Null);
            for (int i = 0; i < layer.avatarMask.transformCount; i++)
            {
                string path = layer.avatarMask.GetTransformPath(i);
                if (path.EndsWith("Bip01 Pelvis", StringComparison.Ordinal) || path.Contains(" Thigh", StringComparison.Ordinal))
                    Assert.That(layer.avatarMask.GetTransformActive(i), Is.False, path);
                if (path.EndsWith("Bip01 Spine", StringComparison.Ordinal) || path.EndsWith("Bip01 L UpperArm", StringComparison.Ordinal))
                    Assert.That(layer.avatarMask.GetTransformActive(i), Is.True, path);
            }
        }

        [TestCase("male", 0, 0)]
        [TestCase("male", 4, 2)]
        [TestCase("female", 0, 0)]
        [TestCase("female", 4, 2)]
        public void StaticHeightAndShapeModifyProportionsWithoutFreezingIdle(string gender, int height, int body)
        {
            using var shaped = new AnimatedRig(gender, true);
            using var unshaped = new AnimatedRig(gender, false);
            shaped.Motion.SetBodyShape(height, body);
            foreach (var rig in new[] { shaped, unshaped })
            {
                rig.Animator.Play("stand1", 0, .13f);
                rig.Animator.Update(0);
            }
            var firstShaped = shaped.Pose(); var firstUnshaped = unshaped.Pose();
            Assert.That(firstShaped.Scales.Zip(firstUnshaped.Scales, Vector3.Distance).Max()
                + firstShaped.Positions.Zip(firstUnshaped.Positions, Vector3.Distance).Max(), Is.GreaterThan(.001f), "Body customization was not applied.");
            foreach (var rig in new[] { shaped, unshaped })
            {
                rig.Animator.Play("stand1", 0, .57f);
                rig.Animator.Update(0);
            }
            var secondShaped = shaped.Pose(); var secondUnshaped = unshaped.Pose();
            var legacy = Prefab(gender).GetComponent<Animation>();
            var affected = new HashSet<string>(new[] { "height_Add", "shape_Add" }.SelectMany(n => AnimationUtility.GetCurveBindings(legacy.GetClip(n))).Select(b => b.path));
            int movingCustomizedBones = 0;
            for (int i = 0; i < shaped.Paths.Length; i++)
            {
                float expected = Quaternion.Angle(firstUnshaped.Rotations[i], secondUnshaped.Rotations[i]);
                if (!affected.Contains(shaped.Paths[i]) || expected < .05f) continue;
                movingCustomizedBones++;
                Assert.That(Quaternion.Angle(firstShaped.Rotations[i], secondShaped.Rotations[i]),
                    Is.EqualTo(expected).Within(.1f), shaped.Paths[i] + " must retain its idle motion under the static poses.");
            }
            Assert.That(movingCustomizedBones, Is.GreaterThan(0));
            AssertFinite(firstShaped, "body customization"); AssertFinite(secondShaped, "animated body customization");
        }

        [TestCase(1, "male")]
        [TestCase(2, "female")]
        public void SameGenderAppearanceChangesPreserveSkeletonAnimatorAndPlaybackTime(int genderCode, string gender)
        {
            var catalog = new CreationCatalog();
            var draft = Draft(genderCode);
            var root = new GameObject("Same gender avatar regression");
            try
            {
                var preview = root.AddComponent<NativeAvatarPreview>();
                preview.Apply(CreationCatalog.Preview(draft));
                Assert.That(preview.IsReady, Is.True, preview.LastError);
                var driver = preview.PlayerAnimation;
                Assert.That(driver, Is.Not.Null);
                driver.Animator.Update(.37f);
                var animator = driver.Animator;
                var skeleton = animator.gameObject;
                var before = animator.GetCurrentAnimatorStateInfo(0);
                var bones = Paths(gender).Select(path => skeleton.transform.Find(path)).ToArray();
                var pose = Snapshot(bones);
                draft.Style.HairColor = 2; draft.Style.EyeColor = 2;
                draft.Style.FaceStyle = (int)catalog.Choices("face", genderCode)[1]["value"];
                preview.Apply(CreationCatalog.Preview(draft));
                Assert.That(preview.IsReady, Is.True, preview.LastError);
                Assert.That(preview.PlayerAnimation, Is.SameAs(driver));
                Assert.That(preview.PlayerAnimation.Animator, Is.SameAs(animator));
                Assert.That(preview.PlayerAnimation.Animator.gameObject, Is.SameAs(skeleton));
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).fullPathHash, Is.EqualTo(before.fullPathHash));
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).normalizedTime, Is.EqualTo(before.normalizedTime).Within(1e-5));
                Assert.That(Paths(gender).Select(path => skeleton.transform.Find(path)).ToArray(), Is.EqualTo(bones));
                AssertPoseEqual(pose, Snapshot(bones), .05f, 1e-4f, "Appearance replacement must retain the animated skeleton pose.");
                animator.Update(.1f);
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).normalizedTime, Is.GreaterThan(before.normalizedTime));
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [Test]
        public void GameplayClothingVariantOutsideCreatorChoicesUsesAcceptedRigWithoutRestartingAnimation()
        {
            Assert.That(Rig("male")["creatorChoices"].Any(c => (string)c["appearanceCategory"] == "shirt" && (int)c["itemNumber"] == 19), Is.False);
            var root = new GameObject("Gameplay clothing regression");
            try
            {
                var preview = root.AddComponent<NativeAvatarPreview>();
                var character = CreationCatalog.Preview(Draft(1));
                preview.Apply(character); Assert.That(preview.IsReady, Is.True, preview.LastError);
                var animator = preview.PlayerAnimation.Animator;
                var controller = animator.runtimeAnimatorController;
                animator.Update(.37f);
                var state = animator.GetCurrentAnimatorStateInfo(0);
                character.Equipment[1] = new EquipmentItem { ItemType = 1, ItemId = 19, Option = 1 };
                preview.Apply(character);
                Assert.That(preview.LastError, Is.Null);
                Assert.That(preview.PlayerAnimation.Animator, Is.SameAs(animator));
                Assert.That(animator.runtimeAnimatorController, Is.SameAs(controller));
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).normalizedTime, Is.EqualTo(state.normalizedTime).Within(1e-5));
                Assert.That(root.GetComponentsInChildren<Renderer>().SelectMany(r => r.sharedMaterials)
                    .Select(m => m.GetTexture("_MainTex"))
                    .Any(texture => texture && texture.name == "m_shirt_baseballset"), Is.True);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [TestCase(1, "male")]
        [TestCase(2, "female")]
        public void CustomizedAvatarDoesNotAccumulateBodyPoseAcrossTwentyIdleLoops(int genderCode, string gender)
        {
            var root = new GameObject("Long running customized avatar regression");
            try
            {
                var preview = root.AddComponent<NativeAvatarPreview>();
                preview.Apply(CreationCatalog.Preview(Draft(genderCode)));
                Assert.That(preview.IsReady, Is.True, preview.LastError);
                var motion = preview.PlayerAnimation;
                var animator = motion.Animator;
                animator.Play("stand1", 0, .23f);
                animator.Update(0);
                var paths = Paths(gender);
                var bones = paths.Select(path => animator.transform.Find(path)).ToArray();
                var first = Snapshot(bones);
                var firstBounds = BakedAvatarBounds(root);
                Assert.That(firstBounds.size.x, Is.GreaterThan(0));
                Assert.That(firstBounds.size.y, Is.GreaterThan(0));
                Assert.That(firstBounds.size.z, Is.GreaterThan(0));
                float phase = animator.GetCurrentAnimatorStateInfo(0).normalizedTime;
                for (int loop = 1; loop <= 20; loop++)
                {
                    float remaining = motion.Duration("stand1");
                    while (remaining > Frame) { animator.Update(Frame); remaining -= Frame; }
                    if (remaining > 0) animator.Update(remaining);
                    AnimatorLateUpdate.Invoke(motion, null);
                    Assert.That(animator.GetCurrentAnimatorStateInfo(0).normalizedTime, Is.EqualTo(phase + loop).Within(.002f));
                    var pose = Snapshot(bones);
                    AssertFinite(pose, "idle loop " + loop);
                    AssertPoseEqual(first, pose, .1f, .001f, "Static body poses accumulated during idle loop " + loop);
                    for (int i = 0; i < pose.Scales.Length; i++)
                        for (int axis = 0; axis < 3; axis++)
                            Assert.That(pose.Scales[i][axis], Is.GreaterThan(0).And.LessThanOrEqualTo(first.Scales[i][axis] * 1.01f + .001f),
                                paths[i] + " has invalid accumulated scale during idle loop " + loop);
                    var bounds = BakedAvatarBounds(root);
                    Assert.That(Vector3.Distance(bounds.size, firstBounds.size), Is.LessThan(firstBounds.size.magnitude * .001f),
                        "The skinned avatar's world size drifted during idle loop " + loop);
                    Assert.That(Vector3.Distance(bounds.center, firstBounds.center), Is.LessThan(firstBounds.size.magnitude * .001f),
                        "The skinned avatar moved away from its original framing during idle loop " + loop);
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        static CharacterCreation Draft(int genderCode)
        {
            var catalog = new CreationCatalog();
            int First(string category) => (int)catalog.Choices(category, genderCode)[0]["value"];
            return new CharacterCreation {
                Style = new CharacterStyle { Gender = genderCode, FaceStyle = First("face"), HairStyle = First("hair"),
                    EyeColor = 1, SkinColor = 1, HairColor = 1, Height = 2, Body = 1 },
                UpperBodyId = First("shirt"), LowerBodyId = First("pants"), FootId = First("shoes")
            };
        }
        static Bounds BakedAvatarBounds(GameObject root)
        {
            var mesh = new Mesh();
            var bounds = new Bounds();
            bool found = false;
            try
            {
                foreach (var renderer in root.GetComponentsInChildren<SkinnedMeshRenderer>())
                {
                    // BakeMesh evaluates current skinning in EditMode, where Renderer.bounds can
                    // still describe the previous scene repaint rather than Animator.Update's pose.
                    renderer.BakeMesh(mesh);
                    mesh.RecalculateBounds();
                    var local = mesh.bounds;
                    for (int x = -1; x <= 1; x += 2)
                        for (int y = -1; y <= 1; y += 2)
                            for (int z = -1; z <= 1; z += 2)
                            {
                                var point = renderer.transform.TransformPoint(local.center + Vector3.Scale(local.extents, new Vector3(x, y, z)));
                                if (found) bounds.Encapsulate(point);
                                else { bounds = new Bounds(point, Vector3.zero); found = true; }
                            }
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
            Assert.That(found, Is.True, "The avatar must contain skinned renderers.");
            return bounds;
        }

        static JToken Rig(string gender) => FFOne.Content.NativeData.Load("characters/player/shared/player_rig_contract").ToToken()["genders"]
            .Single(r => (string)r["gender"] == gender);
        static string[] Paths(string gender) => Rig(gender)["nodes"].Select(n => (string)n["fullPath"]).ToArray();
        static GameObject Prefab(string gender)
        {
            string path = (string)Rig(gender)["skeletonGlb"];
            return FFOne.Content.ContentAssets.Load<GameObject>(path.Substring(0, path.LastIndexOf('.')));
        }
        static NativePlayerAnimationProfile Profile(string gender)
        {
            var profile = FFOne.Content.ContentAssets.Load<NativePlayerAnimationProfile>("characters/player/shared/animation/" + gender + "-profile");
            Assert.That(profile, Is.Not.Null, $"Missing {gender} animation profile.");
            Assert.That(profile.Controller, Is.Not.Null); Assert.That(profile.Avatar, Is.Not.Null);
            return profile;
        }
        sealed class AnimatedRig : IDisposable
        {
            public readonly GameObject Root;
            public readonly NativePlayerAnimator Motion;
            public readonly Animator Animator;
            public readonly string[] Paths;
            public readonly BonePose BindPose;
            readonly Transform[] bones;
            public AnimatedRig(string gender, bool bodyPoses)
            {
                Profile(gender);
                Root = UnityEngine.Object.Instantiate(Prefab(gender));
                foreach (var legacy in Root.GetComponentsInChildren<Animation>(true)) UnityEngine.Object.DestroyImmediate(legacy);
                Paths = PlayerAnimatorTests.Paths(gender);
                bones = Paths.Select(path => Root.transform.Find(path)).ToArray();
                Assert.That(bones.All(b => b != null), Is.True);
                BindPose = Snapshot(bones);
                Motion = Root.AddComponent<NativePlayerAnimator>();
                Motion.Configure(gender, 2, 1);
                Animator = Motion.Animator;
                if (!bodyPoses) for (int i = 2; i < Animator.layerCount; i++) Animator.SetLayerWeight(i, 0);
                Animator.Update(0);
            }
            public BonePose Pose() => Snapshot(bones);
            public void Step(float delta)
            {
                Animator.Update(delta);
                // EditMode's manual Animator evaluation omits the component callback Unity normally
                // executes afterward to release a completed upper-body overlay.
                AnimatorLateUpdate.Invoke(Motion, null);
            }
            public void Advance(float seconds)
            {
                while (seconds > Frame) { Step(Frame); seconds -= Frame; }
                if (seconds > 0) Step(seconds);
            }
            public void Dispose() { if (Root) UnityEngine.Object.DestroyImmediate(Root); }
        }
        sealed class BonePose
        {
            public Vector3[] Positions, Scales;
            public Quaternion[] Rotations;
        }
        static BonePose Snapshot(Transform[] bones) => new() {
            Positions = bones.Select(b => b.localPosition).ToArray(), Scales = bones.Select(b => b.localScale).ToArray(),
            Rotations = bones.Select(b => b.localRotation).ToArray()
        };
        static float MaxAngle(BonePose a, BonePose b, int[] indices = null) => ((IEnumerable<int>)indices ?? Enumerable.Range(0, a.Rotations.Length))
            .Select(i => Quaternion.Angle(a.Rotations[i], b.Rotations[i])).Max();
        static void AssertPoseEqual(BonePose expected, BonePose actual, float angle, float distance, string message, int[] indices = null)
        {
            foreach (int i in (IEnumerable<int>)indices ?? Enumerable.Range(0, expected.Rotations.Length))
            {
                Assert.That(Quaternion.Angle(expected.Rotations[i], actual.Rotations[i]), Is.LessThanOrEqualTo(angle), message + " rotation " + i);
                Assert.That(Vector3.Distance(expected.Positions[i], actual.Positions[i]), Is.LessThanOrEqualTo(distance), message + " position " + i);
                Assert.That(Vector3.Distance(expected.Scales[i], actual.Scales[i]), Is.LessThanOrEqualTo(distance), message + " scale " + i);
            }
        }
        static void AssertFinite(BonePose pose, string context)
        {
            for (int i = 0; i < pose.Rotations.Length; i++)
            {
                bool finite = true;
                for (int axis = 0; axis < 3; axis++)
                {
                    finite &= float.IsFinite(pose.Positions[i][axis]) && float.IsFinite(pose.Scales[i][axis]);
                }
                for (int axis = 0; axis < 4; axis++) finite &= float.IsFinite(pose.Rotations[i][axis]);
                if (!finite) Assert.Fail(context + " has a non-finite transform at accepted bone " + i);
            }
        }
    }
}
