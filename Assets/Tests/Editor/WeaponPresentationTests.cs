using FFOne.Content;
using FFOne.Creation;
using FFOne.Network;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class WeaponPresentationTests
    {
        [TestCase(0, 9, false, 1)]
        [TestCase(9, 9, false, 1.333333f)]
        [TestCase(12.15f, 9, false, 1.8f)]
        [TestCase(12.15f, 9, true, 1)]
        [TestCase(9, 0, false, 1)]
        public void VehicleEngineUsesBaseSpeedAndPreservesTimeSquadPitch(float speed, float baseSpeed, bool fixedPitch, float expected)
        {
            Assert.That(NetworkWorldController.EnginePitch(speed, baseSpeed, fixedPitch), Is.EqualTo(expected).Within(.00001f));
        }

        [TestCase("rocketattack1upper", true, .293333f)]
        [TestCase("rocketattack1upper", false, .25f)]
        [TestCase("stickattack1upper", true, .392f)]
        [TestCase("stickattack1upper", false, .296f)]
        [TestCase("bombattack1upper", true, .25f)]
        [TestCase("rifleattack1upper", false, .25f)]
        [TestCase("pistolattack1upper", true, .25f)]
        public void AttackTimeMatchesCharacterSelection(string motion, bool female, float time)
        {
            Assert.That(NativePlayerAnimator.WeaponSoundTime(motion, female), Is.EqualTo(time).Within(.00001f));
        }

        [TestCase(1, .296f)]
        [TestCase(2, .392f)]
        public void MeleeFollowsBothBladeSocketsAndStopsWithTheUpperLayer(int gender, float eventTime)
        {
            var catalog = new CreationCatalog();
            int Choice(string category) => (int)catalog.Choices(category, gender)[0]["value"];
            var character = CreationCatalog.Preview(new CharacterCreation
            {
                Style = new CharacterStyle
                {
                    Gender = gender, FaceStyle = Choice("face"), HairStyle = Choice("hair"), EyeColor = 1
                },
                UpperBodyId = Choice("shirt"), LowerBodyId = Choice("pants"), FootId = Choice("shoes")
            });
            character.Equipment[0] = new EquipmentItem { ItemType = 0, ItemId = 165, Option = 1 };
            var owner = new GameObject("Melee presentation");
            try
            {
                var avatar = owner.AddComponent<NativeAvatarPreview>();
                avatar.Apply(character);
                Assert.That(avatar.IsReady, Is.True, avatar.LastError);
                var motion = avatar.PlayerAnimation;
                int played = 0;
                void Step(float delta)
                {
                    motion.Animator.Update(delta);
                    motion.TickWeaponAttack();
                    avatar.FinishPose();
                }
                Assert.That(motion.Play("stickattack1upper", true), Is.True);
                motion.QueueWeaponSound(() => played++);
                Step(eventTime - .025f);
                Assert.AreEqual(0, played);
                Step(.05f);
                Assert.AreEqual(1, played);
                var trail = motion.transform.Find("Sword trail");
                Assert.IsTrue(trail && trail.gameObject.activeSelf);
                var mesh = trail.GetComponent<MeshFilter>().sharedMesh;
                Assert.AreEqual(60, mesh.vertexCount);
                Assert.AreEqual(29 * 6, mesh.triangles.Length);
                var vertices = mesh.vertices;
                Assert.That(Vector3.Distance(trail.TransformPoint(vertices[^2]), avatar.FindWeaponLink("Stag01").position), Is.LessThan(.0001f));
                Assert.That(Vector3.Distance(trail.TransformPoint(vertices[^1]), avatar.FindWeaponLink("Stag02").position), Is.LessThan(.0001f));
                Step(.5f);
                Assert.AreEqual(1, played);
                Assert.IsFalse(trail.gameObject.activeSelf);

                motion.Play("stickattack1upper", true);
                motion.QueueWeaponSound(() => played++);
                Step(.1f);
                motion.CancelUpperMotion();
                Step(.5f);
                Assert.AreEqual(1, played);
                Assert.IsFalse(trail.gameObject.activeSelf);
            }
            finally { Object.DestroyImmediate(owner); }
        }
    }
}
