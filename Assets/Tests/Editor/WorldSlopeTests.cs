using System;
using System.Linq;
using FFOne.Editor;
using FFOne.Network;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class WorldSlopeTests
    {
        [TestCase("map_14_02", 46000000, 2, 7392.41f, -28.64f, 1317.56f, 7392.36f, -37.85f, 1350.86f)]
        [TestCase("map_14_02", 46000001, 2, 7423.53f, -27.13f, 1421.81f, 7390.85f, -38.33f, 1421.77f)]
        [TestCase("map_14_01", 30000008, 42, 7302.97f, -15.48f, 753.73f, 7307.26f, -42.08f, 709.41f)]
        [TestCase("map_14_01", 30000023, 24, 7486.69f, -33.96f, 842.70f, 7453.83f, -51.31f, 808.08f)]
        public void PublishedSlopeFollowsItsOwnColliderAndWaypointChain(string tile, int id, int count,
            float x, float y, float z, float endX, float endY, float endZ)
        {
            EnvironmentCellBinding.Read(tile, owner =>
            {
                var trigger = owner.GetComponentsInChildren<WorldSceneSlope>(true).Single(s => s.ObjectId == id);
                var surface = trigger.Models.SelectMany(t => t.GetComponentsInChildren<Collider>(true))
                    .First(c => !c.isTrigger);
                try
                {
                    LifecycleTest.Invoke(trigger, "OnEnable");
                    var route = WorldSlope.Find(surface);
                    Assert.IsNotNull(route);
                    Assert.AreEqual(id, route.ObjectId);
                    Assert.AreEqual(count, route.Points.Length);
                    Assert.Less(Vector3.Distance(route.Points[0], new Vector3(x, y, z)), .02f);
                    Assert.Less(Vector3.Distance(route.Points[count - 1], new Vector3(endX, endY, endZ)), .02f);
                    var midpoint = Vector3.Lerp(route.Points[count - 2], route.Points[count - 1], .5f);
                    Assert.AreEqual(count - 2, route.NearestSegment(midpoint));
                }
                finally { LifecycleTest.Invoke(trigger, "OnDisable"); }
                Assert.IsNull(WorldSlope.Find(surface));
                return true;
            });
        }

        static WorldSlope Bind(GameObject root, string tile, int id)
        {
            // Copy coordinates while the preview is open. Physics fixtures own their own colliders.
            var data = EnvironmentCellBinding.Read(tile, cell =>
            {
                var slide = cell.GetComponentsInChildren<WorldSceneSlope>(true).Single(s => s.ObjectId == id);
                return (slide.Speed, Points: slide.Waypoints.Select(point => point.position).ToArray());
            });
            var surface = root.AddComponent<BoxCollider>();
            var other = root.AddComponent<SphereCollider>();
            other.isTrigger = true;
            var trigger = root.AddComponent<WorldSceneSlope>();
            trigger.ObjectId = id;
            trigger.Speed = data.Speed;
            trigger.Models = new[] { surface.transform };
            trigger.Waypoints = data.Points.Select(position =>
            {
                var point = new GameObject("Waypoint").transform;
                point.SetParent(root.transform, false);
                point.position = position;
                return point;
            }).ToArray();
            var route = new WorldSlope(trigger);
            Assert.IsFalse(route.Surfaces.Contains(other));
            Assert.IsTrue(route.Surfaces.Contains(surface));
            return route;
        }

        [Test]
        public void SlideRetainsSupportAcrossSmallDropsOnlyOnTheSameSurface()
        {
            var root = new GameObject("Slope contact");
            var player = new GameObject("Motor");
            var floor = new GameObject("Other floor");
            try
            {
                var route = Bind(root, "map_14_01", 30000023);
                root.transform.position = route.Points[0] - Vector3.up * .5f;
                var motor = player.AddComponent<CharacterController>();
                NativePlayerMotor.Configure(motor);
                player.transform.position = root.transform.position + Vector3.up * .65f;
                floor.transform.position = root.transform.position + Vector3.right * 2;
                floor.AddComponent<BoxCollider>();
                Physics.SyncTransforms();
                Assert.IsTrue(route.Supports(motor, out float normal));
                Assert.AreEqual(1, normal, .001f);
                player.transform.position = root.transform.position + Vector3.up * 1.08f;
                Physics.SyncTransforms();
                Assert.IsTrue(route.Supports(motor, out _), "Drop at the bend on the Goat's Junk Yard slide");
                player.transform.position = root.transform.position + Vector3.up * 1.94f;
                Physics.SyncTransforms();
                Assert.IsTrue(route.Supports(motor, out _), "The steepest joint drops 1.44 m");
                Assert.IsFalse(WorldSlope.Floor(motor, false, out _), "A free fall must not attach above the joint");
                player.transform.position = root.transform.position + Vector3.up * 2.08f;
                Physics.SyncTransforms();
                Assert.IsFalse(route.Supports(motor, out _));
                player.transform.position = floor.transform.position + Vector3.up * .65f;
                Physics.SyncTransforms();
                Assert.IsFalse(route.Supports(motor, out _));
            }
            finally
            {
                Object.DestroyImmediate(floor);
                Object.DestroyImmediate(player);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void OnlyAnExistingRideCanCrossTheDownhillFaceOfAJoint()
        {
            var root = new GameObject("Slope joint");
            var player = new GameObject("Motor");
            var bevel = new Mesh();
            try
            {
                var route = Bind(root, "map_14_02", 46000000);
                root.transform.position = new Vector3(32, 100, 32);
                route.Points[0] = root.transform.position - Vector3.forward;
                route.Points[1] = root.transform.position + Vector3.forward;
                var bed = root.GetComponent<BoxCollider>();
                bed.center = new Vector3(0, -1.5f, .7f);
                bed.size = new Vector3(3, 1, .8f);
                // Match the authored joint: an exposed downhill face with no horizontal top cap.
                bevel.vertices = new[]
                {
                    new Vector3(-1.5f, 0, -.05f), new Vector3(-1.5f, -1, .3f),
                    new Vector3(1.5f, -1, .3f), new Vector3(1.5f, 0, -.05f)
                };
                bevel.triangles = new[] { 0, 1, 2, 0, 2, 3 };
                var face = root.AddComponent<MeshCollider>();
                face.sharedMesh = bevel;
                route.Surfaces.Add(face);
                var motor = player.AddComponent<CharacterController>();
                NativePlayerMotor.Configure(motor);
                NativePlayerMotor.Teleport(motor, root.transform.position + Vector3.up * .2f);
                Physics.SyncTransforms();
                bool supported = WorldSlope.Floor(motor, false, out var hit, Vector3.forward);
                Assert.AreSame(face, hit.collider, $"Unexpected surface at {hit.point}, normal {hit.normal}");
                Assert.That(hit.normal.y, Is.LessThan(Mathf.Cos(motor.slopeLimit * Mathf.Deg2Rad)));
                Assert.IsFalse(supported);
                Assert.IsFalse(route.Supports(motor, out _, Vector3.right));
                Assert.IsFalse(route.Supports(motor, out _, Vector3.back));
                Assert.IsTrue(route.Supports(motor, out _, Vector3.forward));
                route.Surfaces.Remove(bed);
                Assert.IsFalse(route.Supports(motor, out _, Vector3.forward));
            }
            finally
            {
                Object.DestroyImmediate(player);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(bevel);
            }
        }

        [Test]
        public void LandingsUseTheWholeBedButNotTheRimOrAdjacentGround()
        {
            var root = new GameObject("Slope cross-section");
            var player = new GameObject("Motor");
            try
            {
                var route = Bind(root, "map_14_02", 46000000);
                root.transform.position = Vector3.up * 100;
                route.Points[0] = root.transform.position - Vector3.forward * 10;
                route.Points[1] = root.transform.position + Vector3.forward * 10;
                var bed = root.GetComponent<BoxCollider>();
                bed.size = new Vector3(3, 1, 20);
                bed.center = Vector3.down * .5f;
                var rim = root.AddComponent<BoxCollider>();
                rim.center = new Vector3(1.8f, .1f, 0);
                rim.size = new Vector3(.6f, 1, 20);
                route.Surfaces.Add(rim);
                var ground = root.AddComponent<BoxCollider>();
                ground.center = new Vector3(2.6f, -.5f, 0);
                ground.size = new Vector3(1, 1, 20);
                var motor = player.AddComponent<CharacterController>();
                NativePlayerMotor.Configure(motor);
                bool Supports(float x, float y, float z)
                {
                    player.transform.position = root.transform.position + new Vector3(x, y, z);
                    Physics.SyncTransforms();
                    return route.Supports(motor, out _);
                }
                foreach (float z in new[] { -9.9f, 0, 9.9f })
                {
                    Assert.IsTrue(Supports(-1.2f, .04f, z));
                    Assert.IsTrue(Supports(0, .04f, z));
                    Assert.IsTrue(Supports(1.2f, .04f, z));
                    Assert.IsFalse(Supports(1.8f, .64f, z), "Flat top of tagged rim");
                    Assert.IsFalse(Supports(2.2f, .04f, z), "Adjacent ground touching rim");
                    Assert.IsFalse(Supports(-1.6f, .04f, z), "Edge contact with no floor under centre");
                }
                Assert.IsTrue(Supports(0, .5f, 0));
                Assert.IsFalse(WorldSlope.Floor(motor, false, out _), "An airborne approach cannot snap onto a slide");
            }
            finally
            {
                Object.DestroyImmediate(player);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void SlopeDriftFollowsTheGradeAndRespondsToSteering()
        {
            var root = new GameObject("Slope control");
            try
            {
                var route = Bind(root, "map_14_02", 46000000);
                var start = route.Points[0];
                var motion = new SlopeMotion();
                motion.Begin(route, start, 0);
                var fast = motion;
                var slow = motion;
                var first = motion.Step(start, .964f, 0, 0, 1f / 60);
                Assert.That(first.z, Is.GreaterThan(0));
                Assert.That(first.y, Is.LessThan(-NativePlayerMotor.Gravity));
                Assert.That(motion.Speed, Is.EqualTo(1.036f * 12 * .135f).Within(.0001f));
                Assert.That(fast.Step(start, .964f, 1, 1, 1f / 60).z, Is.GreaterThan(first.z));
                Assert.That(fast.Heading, Is.GreaterThan(motion.Heading));
                Assert.AreEqual(motion.PathHeading, fast.PathHeading);
                Assert.That(slow.Step(start, .964f, 0, -1, 1f / 60).z, Is.LessThan(first.z));
                var drift = motion.Drift;
                motion.Step(start, .964f, 0, 0, 1f / 60, contact: false);
                Assert.That(motion.Drift.z, Is.EqualTo(drift.z * .9675f).Within(.00001f));
                Assert.That(motion.Drift.y, Is.Zero);
                motion.Begin(route, start, 0);
                Assert.AreEqual(Vector3.zero, motion.Drift);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void LandingAtABendSelectsTheOutgoingWaypointWhenThePlayerHasPassedTheCorner()
        {
            var root = new GameObject("Slope bend");
            try
            {
                var route = Bind(root, "map_14_01", 30000023);
                var points = route.Points;
                points[0] = Vector3.zero;
                points[1] = Vector3.forward * 10;
                for (int i = 2; i < points.Length; i++)
                    points[i] = points[1] + Vector3.right * (10 * (i - 1));
                Assert.AreEqual(1, route.StartTarget(new Vector3(.05f, 0, 9)));
                Assert.AreEqual(2, route.StartTarget(new Vector3(.2f, 0, 9)));
                Assert.AreEqual(points.Length - 1, route.StartTarget(points[^1]));
                var entry = new Vector3(0, 0, 9);
                var motion = new SlopeMotion();
                motion.Begin(route, entry, 0);
                var step = motion.Step(entry, 1, 0, 0, 1f / 60);
                Assert.That(step.z, Is.Positive, "A landing from rest must not cut straight into the inside rim");
                Assert.That(step.x, Is.EqualTo(0).Within(.0001f));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void SlopePacketUsesServerAxesAndNewerMovementEndsRemoteSlide()
        {
            Assert.AreEqual(0x13000041u, ProtocolSlope.Request);
            Assert.AreEqual(0x31000079u, ProtocolSlope.Broadcast);
            var request = ProtocolSlope.Movement((11, 12, -13), -90, 165, 8, (.25f, .75f, -.5f), 46000000);
            Assert.AreEqual(48, request.Length);
            Assert.AreEqual(0, Protocol0104.Read64(request, 0));
            Assert.AreEqual(8, Protocol0104.Read32(request, 28));
            Assert.AreEqual(.25f, BitConverter.Int32BitsToSingle(Protocol0104.Read32(request, 32)));
            Assert.AreEqual(.75f, BitConverter.Int32BitsToSingle(Protocol0104.Read32(request, 36)));
            Assert.AreEqual(-.5f, BitConverter.Int32BitsToSingle(Protocol0104.Read32(request, 40)));
            var broadcast = new byte[60];
            Array.Copy(request, broadcast, 32);
            Protocol0104.Write32(broadcast, 32, 71);
            Protocol0104.Write64(broadcast, 36, 1000);
            Array.Copy(request, 32, broadcast, 44, 16);
            var frame = new ProtocolFrame(ProtocolSlope.Broadcast, broadcast);
            var session = new WorldEntitySession(1);
            var enter = new byte[232];
            Protocol0104.Write32(enter, 0, 71);
            session.Apply(new ProtocolFrame(ProtocolWorld.PlayerEnter, enter));
            Assert.IsTrue(session.Apply(frame));
            Assert.IsTrue(session.TryGet(WorldEntityKind.Player, 71, out var actor));
            Assert.AreEqual((11, 12, -13, -90, 165, 46000000), (actor.X, actor.Y, actor.Z, actor.Angle, actor.Speed, actor.SlopeId));
            Assert.AreEqual(1000UL, actor.ServerTime);
            var stop = new byte[32];
            Protocol0104.Write32(stop, 20, 71);
            Protocol0104.Write64(stop, 24, 1001);
            session.Apply(new ProtocolFrame(ProtocolWorld.PlayerStop, stop));
            session.Apply(frame);
            Assert.IsTrue(session.TryGet(WorldEntityKind.Player, 71, out actor));
            Assert.AreEqual(0, actor.SlopeId);
            Assert.Throws<ProtocolException>(() => ProtocolSlope.ReadBroadcast(request));
            Protocol0104.Write32(broadcast, 32, 0);
            Assert.Throws<ProtocolException>(() => ProtocolSlope.ReadBroadcast(broadcast));
        }
    }
}
