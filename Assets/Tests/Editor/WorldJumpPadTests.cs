using FFOne.World;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class WorldJumpPadTests
    {
        [Test]
        public void SphereUsesItsLocalCenterAndLargestAbsoluteScale()
        {
            var root = new GameObject("Scaled jump pad");
            try
            {
                var trigger = new GameObject("Trigger").AddComponent<WorldSceneJumpPad>();
                trigger.transform.SetParent(root.transform, false);
                root.transform.SetPositionAndRotation(new Vector3(15, 2, -40), Quaternion.Euler(0, 60, 0));
                trigger.transform.localScale = new Vector3(-3, 2, 1);
                trigger.Center = new Vector3(1, .5f, -2);
                trigger.Radius = .5f;
                trigger.Power = 10;
                trigger.Models = new[] { root.transform };

                var pad = new WorldJumpPad(trigger);
                Assert.IsTrue(pad.Valid);
                var center = root.transform.TransformPoint(new Vector3(-3, 1, -2));
                Assert.That(pad.DistanceSquared(center, 0, 0), Is.LessThan(.0001f));
                Assert.IsTrue(float.IsFinite(pad.DistanceSquared(center + Vector3.forward * 1.49f, 0, 0)));
                Assert.IsTrue(float.IsPositiveInfinity(pad.DistanceSquared(center + Vector3.forward * 1.51f, 0, 0)));
            }
            finally { Object.DestroyImmediate(root); }
        }
    }
}
