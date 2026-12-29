using FFOne.World;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class WorldMotionLifecycleTests
    {
        Transform root;
        AnimationClip motion;
        WorldAnimationClip clip;

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("Motion fixture").transform;
            motion = new AnimationClip { legacy = true };
            // The edit-mode clock need not advance for a constant curve to move a real transform.
            motion.SetCurve("", typeof(Transform), "localPosition.x", AnimationCurve.Constant(0, 2, 2));
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(root.gameObject);
            if (clip) Object.DestroyImmediate(clip);
            Object.DestroyImmediate(motion);
        }

        Transform Child(string name)
        {
            var child = new GameObject(name).transform;
            child.SetParent(root, false);
            return child;
        }

        [Test]
        public void AnimationInstancesMoveIndependentlyAndRestoreAuthoredChildren()
        {
            var rig = Child("Shared rig").gameObject.AddComponent<WorldAnimationRig>();
            var pivot = Child("Arm");
            pivot.SetParent(rig.transform, false);
            rig.Pivots = new[] { rig.transform, pivot };
            clip = ScriptableObject.CreateInstance<WorldAnimationClip>();
            clip.Duration = 2;
            clip.TargetPaths = new[] { ".", "Arm" };
            clip.Channels = new[]
            {
                new WorldAnimationClip.TransformChannel { Target = 1, Property = "translation", Clip = motion, Last = 2 }
            };
            WorldSceneAnimation Create(Transform model, Transform board)
            {
                var animation = Child("Instance").gameObject.AddComponent<WorldSceneAnimation>();
                animation.Clip = clip;
                animation.Rig = rig;
                animation.Targets = new[]
                {
                    new WorldSceneAnimation.Target { Path = ".", Billboard = board },
                    new WorldSceneAnimation.Target { Slot = 1, Path = "Arm", Models = new[] { model } }
                };
                LifecycleTest.Invoke(animation, "Awake");
                return animation;
            }

            var first = Child("First");
            var second = Child("Second");
            var board = Child("Board");
            board.localPosition = Vector3.up;
            var a = Create(first, board);
            var b = Create(second, Child("Other board"));
            Assert.AreNotSame(first.parent, second.parent);
            LifecycleTest.Invoke(a, "Update");
            Assert.AreEqual(Vector3.right * 2, first.position);
            Assert.AreEqual(Vector3.zero, second.position);
            Assert.AreEqual(Vector3.zero, pivot.localPosition);

            var anchor = a.transform;
            // Edit Mode can omit OnDestroy when the player loop never ran.
            LifecycleTest.Invoke(a, "OnDestroy");
            Object.DestroyImmediate(a);
            Assert.AreEqual(0, anchor.childCount);
            Assert.AreSame(root, board.parent);
            Assert.AreEqual(Vector3.up, board.localPosition);
            Assert.AreEqual(0, board.childCount);
            Assert.AreSame(root, first.parent);
            Assert.AreEqual(Vector3.zero, first.position);
            LifecycleTest.Invoke(b, "Update");
            Assert.AreEqual(Vector3.right * 2, second.position);
            LifecycleTest.Invoke(b, "OnDestroy");
        }

        [Test]
        public void PlatformMovesOnlyItsOwnColliderAndReleasesItsSample()
        {
            var platform = Child("Platform").gameObject.AddComponent<MovingWorldPlatform>();
            var collider = Child("Deck").gameObject.AddComponent<BoxCollider>();
            platform.transform.localScale = Vector3.one * 2;
            platform.Models = new[] { collider.transform };
            platform.Clip = motion;
            platform.Mode = 1;
            platform.Velocity = 1;
            LifecycleTest.Invoke(platform, "Awake");
            Assert.AreSame(platform.transform, collider.transform.parent);
            Assert.AreEqual(2, platform.transform.childCount);
            LifecycleTest.Invoke(platform, "Update");
            Assert.AreEqual(Vector3.right * 4, collider.transform.position);
            LifecycleTest.Invoke(platform, "OnDestroy");
            Assert.AreEqual(1, platform.transform.childCount);
            Assert.AreSame(collider.transform, platform.transform.GetChild(0));
        }

        [Test]
        public void BillboardsFollowTheAssignedCameraWithIndependentModes()
        {
            var camera = Child("Camera").gameObject.AddComponent<Camera>();
            var full = WorldBillboard.Attach(Child("Full"), 0, camera);
            var upright = WorldBillboard.Attach(Child("Upright"), 1, camera);
            LifecycleTest.Invoke(full, "Awake");
            LifecycleTest.Invoke(upright, "Awake");
            camera.transform.rotation = Quaternion.Euler(25, 70, 0);
            LifecycleTest.Invoke(full, "LateUpdate");
            LifecycleTest.Invoke(upright, "LateUpdate");
            Assert.That(Quaternion.Angle(camera.transform.rotation, full.transform.rotation), Is.LessThan(.05f));
            Assert.That(Quaternion.Angle(Quaternion.Euler(0, 70, 0), upright.transform.rotation), Is.LessThan(.05f));
        }
    }
}
