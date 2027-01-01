using System;
using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class AnimatorPublicationTests
    {
        string folder;

        [SetUp]
        public void SetUp()
        {
            string name = "__Animator" + Guid.NewGuid().ToString("N");
            folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", name));
            Assert.That(folder, Is.EqualTo("Assets/" + name));
            AssetDatabase.CreateFolder(folder, "Profiles");
        }

        [TearDown]
        public void TearDown()
        {
            if (AssetDatabase.IsValidFolder(folder)) AssetDatabase.DeleteAsset(folder);
        }

        [Test]
        public void PublishedControllersMeetTheRuntimeContract()
        {
            PlayerAnimatorSetup.Validate();
            NpcAnimatorPublication.ValidateGraph(NpcAnimatorPublication.Graph());
        }

        [Test]
        public void MissingControllerIsNotRegeneratedWithNewIds()
        {
            string path = folder + "/Player.controller";
            var error = Assert.Throws<InvalidDataException>(() => PlayerAnimatorSetup.FillMissingOverrides(path));
            Assert.That(error.Message, Does.Contain(path));
            Assert.That(File.Exists(path), Is.False);
            Assert.That(File.Exists(path + ".meta"), Is.False);
        }

        [Test]
        public void FillingPlayerOverridesPreservesGraphEditsAndCustomClipsOnRepeat()
        {
            var graph = EditedCopy(PlayerAnimatorSetup.GraphPath);
            string path = AssetDatabase.GetAssetPath(graph);
            var male = PlayerProfile(graph, "male");
            var female = PlayerProfile(graph, "female");
            var custom = Object.Instantiate(Original("male")["stand1"]);
            custom.name = "stand1";
            AssetDatabase.CreateAsset(custom, folder + "/stand1.anim");
            male["stand1"] = custom;
            male["Preview"] = custom;
            var before = File.ReadAllBytes(path);

            PlayerAnimatorSetup.FillMissingOverrides(path);
            var saved = File.ReadAllBytes(AssetDatabase.GetAssetPath(male));
            PlayerAnimatorSetup.FillMissingOverrides(path);

            Assert.That(File.ReadAllBytes(path).SequenceEqual(before), Is.True, "Player graph changed");
            Assert.That(File.ReadAllBytes(AssetDatabase.GetAssetPath(male)).SequenceEqual(saved), Is.True, "Repeat changed overrides");
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            Assert.That(male["stand1"], Is.SameAs(custom));
            Assert.That(male["Preview"], Is.SameAs(custom));
            Assert.That(male["walk"], Is.SameAs(Original("male")["walk"]));
            Assert.That(female["walk"], Is.SameAs(Original("female")["walk"]));
            AssertEdits(AnimatorGraphLayout.Load(path));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void IncompatibleProfileStopsBeforeWritingEitherRig(bool sharedOverrides)
        {
            var graph = EditedCopy(PlayerAnimatorSetup.GraphPath);
            var male = PlayerProfile(graph, "male");
            var female = PlayerProfile(graph, "female");
            var profile = AssetDatabase.LoadAssetAtPath<NativePlayerAnimationProfile>(folder + "/Profiles/female-profile.asset");
            if (sharedOverrides) profile.Controller = male;
            else profile.ClipNames[0] = "Changed by hand";
            var paths = new Object[] { graph, male, female }.Select(AssetDatabase.GetAssetPath).ToArray();
            var before = paths.Select(File.ReadAllBytes).ToArray();
            var error = Assert.Throws<InvalidDataException>(() => PlayerAnimatorSetup.FillMissingOverrides(paths[0]));
            Assert.That(error.Message, Does.Contain(sharedOverrides ? "separate overrides" : "motion IDs"));
            if (sharedOverrides) Assert.That(profile.Controller, Is.SameAs(male));
            else Assert.That(profile.ClipNames[0], Is.EqualTo("Changed by hand"));
            for (int i = 0; i < paths.Length; i++)
                Assert.That(File.ReadAllBytes(paths[i]).SequenceEqual(before[i]), Is.True, paths[i]);
        }

        [Test]
        public void ActorBindingsPreserveAuthoredTransitionsAndReusedSlots()
        {
            var graph = EditedCopy(NpcAnimatorPublication.GraphPath);
            string path = AssetDatabase.GetAssetPath(graph);
            var before = File.ReadAllBytes(path);
            var target = new AnimatorOverrideController(graph);
            AssetDatabase.CreateAsset(target, folder + "/Actor.overrideController");
            var rest = new AnimationClip { name = "Rest pose" };
            var walk = new AnimationClip { name = "walk (Loop)" };
            AssetDatabase.AddObjectToAsset(rest, target);
            AssetDatabase.AddObjectToAsset(walk, target);
            target["Motion.Rest"] = rest;
            target["Preview"] = rest;
            for (int i = 0; i < 2; i++)
            {
                NpcAnimatorPublication.ValidateGraph(graph);
                Assert.That(NpcAnimatorPublication.Bind(target, new[] { walk }, walk), Is.Empty);
                Assert.That(target["Motion.Rest"], Is.SameAs(rest));
                Assert.That(target["Preview"], Is.SameAs(rest));
                Assert.That(target["Motion.Locomotion.walk (Loop)"], Is.SameAs(walk));
            }
            Assert.That(File.ReadAllBytes(path).SequenceEqual(before), Is.True, "Actor graph changed");
            AssertEdits(graph);
        }

        [Test]
        public void ActorBindingsRejectDifferentClipsSharingARequiredName()
        {
            var graph = EditedCopy(NpcAnimatorPublication.GraphPath);
            var duplicate = new AnimationClip { name = "Motion.Rest" };
            AssetDatabase.CreateAsset(duplicate, folder + "/Motion.Rest.anim");
            graph.layers.Last().stateMachine.AddState("Other").motion = duplicate;
            var controller = new AnimatorOverrideController(graph);
            AssetDatabase.CreateAsset(controller, folder + "/Actor.overrideController");
            var error = Assert.Throws<InvalidDataException>(() =>
                NpcAnimatorPublication.Bind(controller, Array.Empty<AnimationClip>(), duplicate));
            Assert.That(error.Message, Does.Contain("Ambiguous motion slot 'Motion.Rest'"));
        }

        AnimatorController EditedCopy(string source)
        {
            string path = folder + "/" + Path.GetFileName(source);
            Assert.That(AssetDatabase.CopyAsset(source, path), Is.True);
            var graph = AnimatorGraphLayout.Load(path);
            graph.AddParameter("Preview", AnimatorControllerParameterType.Bool);
            graph.AddLayer("Preview");
            var preview = new AnimationClip { name = "Preview" };
            AssetDatabase.CreateAsset(preview, folder + "/Preview.anim");
            var root = graph.layers[0].stateMachine;
            root.entryPosition = new Vector3(123, 456);
            var route = root.anyStateTransitions[0];
            route.duration = .4321f;
            var extra = graph.layers.Last().stateMachine;
            var state = extra.AddState("Preview");
            state.motion = preview;
            var shared = extra.AddState("Shared");
            shared.motion = graph.animationClips.First(c => c.name is "walk" or "Motion.Locomotion.walk (Loop)");
            state.AddTransition(shared).AddCondition(AnimatorConditionMode.If, 0, "Preview");
            foreach (var item in new Object[] { graph, root, route, extra, state, shared }) EditorUtility.SetDirty(item);
            AssetDatabase.SaveAssetIfDirty(graph);
            return graph;
        }

        static void AssertEdits(AnimatorController graph)
        {
            Assert.That(graph.parameters.Any(parameter => parameter.name == "Preview"), Is.True);
            Assert.That(graph.layers[0].stateMachine.entryPosition, Is.EqualTo(new Vector3(123, 456)));
            Assert.That(graph.layers[0].stateMachine.anyStateTransitions[0].duration, Is.EqualTo(.4321f));
            var preview = graph.layers.Single(layer => layer.name == "Preview").stateMachine;
            Assert.That(preview.states[0].state.transitions.Single().destinationState, Is.SameAs(preview.states[1].state));
        }

        static AnimatorOverrideController Original(string gender) =>
            (AnimatorOverrideController)ContentAssets.Load<NativePlayerAnimationProfile>(NativePlayerAnimator.ProfileAddress(gender)).Controller;

        AnimatorOverrideController PlayerProfile(AnimatorController graph, string gender)
        {
            var profile = Object.Instantiate(ContentAssets.Load<NativePlayerAnimationProfile>(NativePlayerAnimator.ProfileAddress(gender)));
            var controller = new AnimatorOverrideController(graph);
            AssetDatabase.CreateAsset(controller, folder + "/" + gender + ".overrideController");
            profile.Controller = controller;
            AssetDatabase.CreateAsset(profile, folder + "/Profiles/" + gender + "-profile.asset");
            return controller;
        }
    }
}
