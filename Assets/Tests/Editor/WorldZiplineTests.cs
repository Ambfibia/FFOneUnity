using FFOne.World;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class WorldZiplineTests
    {
        [TestCase(typeof(SphereCollider), 3f)]
        [TestCase(typeof(BoxCollider), 1f)]
        [TestCase(typeof(CapsuleCollider), 4f)]
        public void TriggerAndRideShareTheAuthoredLocalSpace(System.Type shape, float reach)
        {
            var root = new GameObject("Scaled zipline");
            try
            {
                var host = new GameObject("Trigger");
                var volume = (Collider)host.AddComponent(shape);
                volume.isTrigger = true;
                var trigger = host.AddComponent<WorldSceneZipline>();
                Assert.AreSame(volume, trigger.Volume);
                Assert.IsTrue(volume.isTrigger);
                trigger.transform.SetParent(root.transform, false);
                root.transform.SetPositionAndRotation(new Vector3(10, -5, 7), Quaternion.Euler(10, 70, 0));
                trigger.transform.localPosition = Vector3.up;
                trigger.transform.localScale = new Vector3(.5f, 2, 3);
                var center = new Vector3(1, 0, -2);
                switch (volume)
                {
                    case SphereCollider sphere:
                        sphere.center = center;
                        sphere.radius = 1;
                        break;
                    case BoxCollider box:
                        box.center = center;
                        box.size = new Vector3(4, 6, 8);
                        break;
                    case CapsuleCollider capsule:
                        capsule.center = center;
                        capsule.direction = 0;
                        capsule.radius = 1;
                        capsule.height = 16;
                        break;
                }
                trigger.From = Vector3.right;
                trigger.To = Vector3.forward;
                trigger.Speed = -6;

                var route = new WorldZipline(trigger);
                Assert.IsTrue(route.Valid);
                Assert.AreEqual(6, route.Speed);
                Assert.Less(Vector3.Distance(route.Start, root.transform.TransformPoint(new Vector3(.5f, 1, 0))), .001f);
                Assert.Less(Vector3.Distance(route.End, root.transform.TransformPoint(new Vector3(0, 1, 3))), .001f);
                Physics.SyncTransforms();
                Vector3 Sample(float x) => trigger.transform.TransformPoint(center) + trigger.transform.right * x;
                Assert.That(Physics.OverlapSphere(Sample(reach - .01f), .001f, ~0, QueryTriggerInteraction.Collide),
                    Does.Contain(volume));
                Assert.That(Physics.OverlapSphere(Sample(reach + .01f), .001f, ~0, QueryTriggerInteraction.Collide),
                    Has.No.Member(volume));
                root.transform.position += Vector3.up * 10;
                Physics.SyncTransforms();
                Assert.Less(Vector3.Distance(volume.bounds.center, Sample(0)), .001f);
                Assert.Less(Vector3.Distance(route.Start, trigger.transform.TransformPoint(trigger.From)), .001f);
            }
            finally { Object.DestroyImmediate(root); }
        }
    }
}
