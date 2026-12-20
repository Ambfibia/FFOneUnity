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
        static NativeNpcAnimator Load(string family, string model)
        {
            string path = $"Assets/FFOne/Content/Characters/{family}/{model}/Prefabs/{model}.prefab";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.That(prefab, Is.Not.Null, path);
            var actor = Object.Instantiate(prefab).GetComponentInChildren<NativeNpcAnimator>();
            actor.Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            actor.Animator.Rebind();
            actor.Animator.Update(0);
            return actor;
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
        public void StoryOverridesAreLocalToTheActorInTheShot()
        {
            var actor = Load("NPCs", "npc_numbuh_two_tutorial");
            var other = Load("NPCs", "npc_numbuh_two_tutorial");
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
            }
            finally
            {
                Object.DestroyImmediate(actor.transform.root.gameObject);
                Object.DestroyImmediate(other.transform.root.gameObject);
            }
        }
    }
}
