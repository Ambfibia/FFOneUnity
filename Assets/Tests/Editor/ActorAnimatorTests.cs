using System.Linq;
using FFOne.Content;
using FFOne.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class ActorAnimatorTests
    {
        [Test]
        public void CheeseSkillsRetainTheirAuthoredPoses()
        {
            const string prefabPath = "Assets/Characters/Nanos/Cheese/Prefabs/Cheese.prefab";
            const string source = "Assets/Editor/ActorMotionSources/AcademyCheeseSkills.glb";
            var reference = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath));
            var published = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath));
            var mesh = new Mesh();
            try
            {
                var expectedSkin = reference.GetComponentInChildren<SkinnedMeshRenderer>();
                var actualSkin = published.GetComponentInChildren<SkinnedMeshRenderer>();
                var player = published.GetComponentInChildren<Animation>();
                foreach (var original in AssetDatabase.LoadAllAssetsAtPath(source).OfType<AnimationClip>())
                {
                    var clip = player.GetClip(original.name);
                    if (!clip || !AssetDatabase.IsSubAsset(clip) || clip.length != original.length) throw new System.IO.InvalidDataException("Missing Cheese ability duration.");
                    Vector3[] earlier = null;
                    float movement = 0, error = 0;
                    foreach (float phase in new[] { 0f, .13f, .39f, .61f, .88f, 1f })
                    {
                        original.SampleAnimation(reference, phase * original.length);
                        clip.SampleAnimation(published, phase * original.length);
                        expectedSkin.BakeMesh(mesh);
                        var expected = mesh.vertices;
                        actualSkin.BakeMesh(mesh);
                        var actual = mesh.vertices;
                        for (int i = 0; i < actual.Length; i++)
                        {
                            error = Mathf.Max(error, Vector3.Distance(expected[i], actual[i]));
                            if (earlier != null) movement = Mathf.Max(movement, Vector3.Distance(actual[i], earlier[i]));
                        }
                        earlier = actual;
                    }
                    if (error > .00001f || movement < .0001f) throw new System.IO.InvalidDataException("Cheese ability skin differs from its source: " + original.name);
                    Debug.Log($"Cheese {clip.name}: {earlier.Length} vertices, {clip.length:R}s, six poses, largest source difference {error:R}, motion {movement:R}");
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); UnityEngine.Object.DestroyImmediate(reference); UnityEngine.Object.DestroyImmediate(published); }
        }

        static NativeNpcAnimator Load(string family, string model)
        {
            string path = $"Assets/Characters/{family}/{model}/Prefabs/{model}.prefab";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.That(prefab, Is.Not.Null, path);
            var actor = Object.Instantiate(prefab).GetComponentInChildren<NativeNpcAnimator>();
            actor.Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            actor.Animator.Rebind();
            actor.Animator.Update(0);
            return actor;
        }

        [Test]
        public void ChowderAnimatesOnTheSpotThroughAllThreeIdles()
        {
            var actor = Load("NPCs", "npc_chowder");
            try
            {
                var animator = actor.Animator;
                var arm = actor.GetComponentInChildren<SkinnedMeshRenderer>().bones.Single(b => b.name == "Bip01 L Forearm");
                var origin = actor.transform.position;
                Assert.That(animator.GetCurrentAnimatorClipInfo(0).Single().clip, Is.SameAs(actor.GetClip("stand1", true)));
                foreach (var (roll, idle) in new[] { (0, "stand1"), (50, "stand2"), (80, "stand3"), (0, "stand1") })
                {
                    Assert.That(actor.PlayWorldIdle(roll, false), Is.True);
                    Assert.That(actor.CurrentClip, Is.EqualTo(idle));
                    // Skip the crossfade so a frozen pose cannot pass on the blend alone.
                    for (int i = 0; i < 24; i++) animator.Update(1f / 60);
                    Assert.That(animator.GetCurrentAnimatorClipInfo(0).Single().clip, Is.SameAs(actor.CurrentMotion));
                    var start = arm.localRotation;
                    float swing = 0;
                    for (int i = 0; i < 60; i++)
                    {
                        animator.Update(actor.CurrentMotion.length / 60);
                        swing = Mathf.Max(swing, Quaternion.Angle(start, arm.localRotation));
                        Assert.That(actor.transform.position, Is.EqualTo(origin));
                    }
                    Assert.That(swing, Is.GreaterThan(5f), idle);
                }
            }
            finally { Object.DestroyImmediate(actor.transform.root.gameObject); }
        }

        [TestCase(2880, "npc_arturo")]
        [TestCase(2881, "npc_big_billy")]
        [TestCase(2882, "npc_grubber")]
        [TestCase(2883, "npc_snake")]
        public void AceCompanionsStandAtTheirAssignedSpawn(int type, string name)
        {
            var definition = World.WorldNpcCatalog.Load().Find(type);
            Assert.That(definition.HiddenMarker, Is.False);
            var prefab = NativeModelAssets.Load(definition.Model);
            Assert.That(AssetDatabase.GetAssetPath(prefab), Is.EqualTo($"Assets/Characters/NPCs/{name}/Prefabs/{name}.prefab"));
            var actor = Load("NPCs", name);
            var mesh = new Mesh();
            try
            {
                Assert.That(actor.PlayWorldIdle(0, false), Is.True);
                actor.Animator.Update(0);
                // The old imported staging offsets sit above the skeleton. Mesh-local
                // bounds alone miss them, even if the entire pose is below ground.
                var root = actor.transform.root;
                var min = Vector3.one * float.PositiveInfinity;
                var max = Vector3.one * float.NegativeInfinity;
                foreach (var renderer in actor.GetComponentsInChildren<SkinnedMeshRenderer>())
                {
                    renderer.BakeMesh(mesh);
                    var toActor = root.worldToLocalMatrix * renderer.localToWorldMatrix;
                    foreach (var v in mesh.vertices)
                    {
                        var point = toActor.MultiplyPoint3x4(v);
                        min = Vector3.Min(min, point);
                        max = Vector3.Max(max, point);
                    }
                }
                Assert.That(min.y, Is.InRange(-.05f, .05f));
                Assert.That(max.y, Is.GreaterThan(.7f));
                Assert.That(Mathf.Abs((min.x + max.x) * .5f), Is.LessThan(.25f));
                Assert.That(Mathf.Abs((min.z + max.z) * .5f), Is.LessThan(.25f));
            }
            finally
            {
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(actor.transform.root.gameObject);
            }
        }

        [TestCase("Fusions", "fusion_ace", "stand1")]
        [TestCase("Fusions", "fusion_finn", "stand1")]
        [TestCase("Fusions", "fusion_rex", "stand1")]
        [TestCase("Fusions", "fusion_johnnytest", "stand1")]
        [TestCase("Mobs", "mob_mole", "stand2")]
        [TestCase("Mobs", "mob_fuselord_left_arm", "ready")]
        [TestCase("NPCs", "npc_courage", "stand1")]
        [TestCase("NPCs", "npc_dexter", "stand1")]
        [TestCase("NPCs", "npc_dexter_pistol", "stand1")]
        [TestCase("NPCs", "npc_dexter_sword", "stand1")]
        [TestCase("NPCs", "npc_dexter_avatar", "stand1")]
        [TestCase("NPCs", "npc_jamie", "stand1")]
        [TestCase("NPCs", "npc_numbuh_one_tutorial", "npc_numbuhone")]
        public void FirstFrameUsesThePublishedRestPose(string family, string model, string idle)
        {
            var actor = Load(family, model);
            try
            {
                var animator = actor.Animator;
                var overrides = animator.runtimeAnimatorController as AnimatorOverrideController;
                Assert.That(overrides, Is.Not.Null);
                Assert.That(AssetDatabase.GetAssetPath(overrides.runtimeAnimatorController), Is.EqualTo(NpcAnimatorPublication.GraphPath));
                var clip = actor.GetClip(idle, true);
                Assert.That(AssetDatabase.GetAssetPath(clip), Does.EndWith(".glb"));
                var source = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GetAssetPath(clip));
                // glTFast selects the first embedded clip for previews outside the shared graph.
                Assert.That(source.GetComponentInChildren<Animation>(true).clip.name, Is.EqualTo(idle));
                AssertModelBasis(source.transform);
                AssertModelBasis(actor.transform.root);
                Assert.That(animator.GetCurrentAnimatorClipInfo(0).Single().clip, Is.SameAs(clip));
                Assert.That(actor.PlayWorldIdle(0, false), Is.True);
                Assert.That(actor.CurrentClip, Is.EqualTo(idle));
                if (!actor.GetClip("walk", true)) return;
                Assert.That(actor.Play("walk", true), Is.True);
                animator.Update(.03f);
                Assert.That(animator.IsInTransition(0), Is.True);
                animator.Update(.2f);
                animator.Update(0);
                Assert.That(animator.GetCurrentAnimatorClipInfo(0).Single().clip, Is.SameAs(actor.GetClip("walk", true)));
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).loop, Is.True);
            }
            finally { Object.DestroyImmediate(actor.transform.root.gameObject); }
        }

        static void AssertModelBasis(Transform root)
        {
            // glTFast can create a scene object above the actual GLB roots.
            foreach (var node in root.Cast<Transform>().Prepend(root))
            {
                Assert.That(Quaternion.Angle(node.localRotation, Quaternion.identity), Is.LessThan(.001f), node.name);
                Assert.That(Vector3.Distance(node.localScale, Vector3.one), Is.LessThan(.00001f), node.name);
            }
        }

        [Test]
        public void GroupEntriesSelectBoundMotionsAndReplacePendingRequests()
        {
            var root = new GameObject("Actor entry routes");
            try
            {
                var motions = NativeNpcAnimator.MotionGroups.Where(group => group.Group != "Cinematic")
                    .SelectMany(group => group.States).Select(name =>
                    {
                        bool loop = name.EndsWith(NativeNpcAnimator.LoopSuffix, System.StringComparison.Ordinal);
                        return (Name: loop ? name[..^NativeNpcAnimator.LoopSuffix.Length] : name, Loop: loop, End: 0f);
                    }).ToArray();
                using var rig = new NpcAnimatorTestRig(root, motions);
                foreach (var (name, loop, _) in motions)
                {
                    Assert.That(rig.Animation.Play(name, loop, 0), Is.True, name);
                    rig.Animator.Update(.02f);
                    Assert.That(rig.Animator.GetCurrentAnimatorClipInfo(0).Single().clip,
                        Is.SameAs(rig.Animation.GetClip(name, loop)), name);
                }
                rig.Animation.Play("walk", true);
                rig.Animation.Play("skill1", false);
                rig.Animation.Play("run", true, speed: 1.25f);
                rig.Advance(.5f);
                Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("Motion.Locomotion.run (Loop)"), Is.True);
                Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).speedMultiplier, Is.EqualTo(1.25f));
                rig.Animator.SetInteger("Gait", 1);
                rig.Advance(.3f);
                Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("Motion.Locomotion.walk (Loop)"), Is.True);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void ControllerReturnsFromWorldCombatButHoldsForcedActionsAndDeath()
        {
            var root = new GameObject("Actor combat return");
            try
            {
                using var rig = new NpcAnimatorTestRig(root, ("ready", true, 0), ("melee2", false, 0),
                    ("hit", false, 0), ("death", false, 0));
                var actor = rig.Animation;
                actor.Play("ready", true, 0);
                Assert.That(actor.PlayWorldAction("melee2"), Is.True);
                Assert.That(actor.HoldsWorldMovement, Is.True);
                rig.Advance(1.4f);
                Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("Motion.ready (Loop)"), Is.True);
                Assert.That(actor.ReachedEnd, Is.True);
                Assert.That(actor.HoldsWorldMovement, Is.False);
                actor.Play("ready", true);
                actor.PlayWorldAction("hit");
                rig.Advance(1.4f);
                Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("Motion.ready (Loop)"), Is.True);
                actor.Play("melee2", false, 0);
                rig.Advance(1.4f);
                Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("Motion.Actions.melee2"), Is.True);
                actor.Play("death", false, 0);
                rig.Advance(1.4f);
                Assert.That(rig.Animator.GetCurrentAnimatorStateInfo(0).IsName("Motion.Conditions.death"), Is.True);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void StoryOverridesAreLocalToTheActorInTheShot()
        {
            var actor = Load("NPCs", "npc_numbuh_two_tutorial");
            var other = Load("NPCs", "npc_numbuh_two_tutorial");
            var root = actor.transform.root.gameObject;
            try
            {
                var shared = other.Animator.runtimeAnimatorController;
                Assert.That(actor.Animator.runtimeAnimatorController, Is.SameAs(shared));
                foreach (string name in new[] { "talk", "think", "talk" })
                {
                    var clip = actor.GetClip(name, false);
                    Assert.That(AssetDatabase.GetAssetPath(clip), Does.EndWith(".glb"));
                    Assert.That(actor.Play(name, false, 0, true), Is.True);
                    actor.Animator.Update(.02f);
                    Assert.That(actor.Animator.GetCurrentAnimatorClipInfo(0).Single().clip, Is.SameAs(clip));
                    Assert.That(actor.Animator.runtimeAnimatorController, Is.Not.SameAs(shared));
                    Assert.That(other.Animator.runtimeAnimatorController, Is.SameAs(shared));
                    Assert.That(other.Animator.GetCurrentAnimatorClipInfo(0).Single().clip, Is.SameAs(other.GetClip("stand1", true)));
                }
                var local = actor.Animator.runtimeAnimatorController;
                Object.DestroyImmediate(root);
                Assert.False(local, "The shot's controller clone must be released with its actor.");
                Assert.True(shared);
                Assert.That(other.Animator.runtimeAnimatorController, Is.SameAs(shared));
            }
            finally
            {
                if (root) Object.DestroyImmediate(root);
                Object.DestroyImmediate(other.transform.root.gameObject);
            }
        }
    }
}
