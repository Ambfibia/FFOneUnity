using FFOne.World;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class WorldZiplineTests
    {
        [TestCase(WorldSceneZipline.VolumeShape.Sphere, 1f)]
        [TestCase(WorldSceneZipline.VolumeShape.Box, 2f)]
        [TestCase(WorldSceneZipline.VolumeShape.Capsule, 3f)]
        public void TriggerAndRideShareTheAuthoredLocalSpace(WorldSceneZipline.VolumeShape shape, float reach)
        {
            var root = new GameObject("Scaled zipline");
            try
            {
                var trigger = new GameObject("Trigger").AddComponent<WorldSceneZipline>();
                trigger.transform.SetParent(root.transform, false);
                root.transform.SetPositionAndRotation(new Vector3(10, -5, 7), Quaternion.Euler(10, 70, 0));
                trigger.transform.localPosition = Vector3.up;
                trigger.transform.localScale = new Vector3(.5f, 2, 3);
                trigger.Shape = shape;
                trigger.Direction = WorldSceneZipline.CapsuleAxis.X;
                trigger.Center = new Vector3(1, 0, -2);
                trigger.Radius = 1;
                trigger.Height = 6;
                trigger.Size = new Vector3(4, 6, 8);
                trigger.From = Vector3.right;
                trigger.To = Vector3.forward;
                trigger.Speed = -6;

                var route = new WorldZipline(trigger, null);
                Assert.IsTrue(route.Valid);
                Assert.AreEqual(6, route.Speed);
                Assert.Less(Vector3.Distance(route.Start, root.transform.TransformPoint(new Vector3(.5f, 1, 0))), .001f);
                Assert.Less(Vector3.Distance(route.End, root.transform.TransformPoint(new Vector3(0, 1, 3))), .001f);
                Vector3 Sample(float x) => trigger.transform.TransformPoint(trigger.Center + Vector3.right * x);
                Assert.IsTrue(route.Contains(Sample(reach - .01f)));
                Assert.IsFalse(route.Contains(Sample(reach + .01f)));
            }
            finally { Object.DestroyImmediate(root); }
        }
    }
}
