using System;
using System.Linq;
using FFOne.Network;
using FFOne.World;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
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
            var root = new GameObject("Published slope");
            try
            {
                var route = Bind(root, tile, id);
                Assert.AreEqual(id, route.ObjectId);
                Assert.AreEqual(count, route.Points.Length);
                Assert.Less(Vector3.Distance(route.Points[0], new Vector3(x, y, z)), .02f);
                Assert.Less(Vector3.Distance(route.Points[count - 1], new Vector3(endX, endY, endZ)), .02f);
                var midpoint = Vector3.Lerp(route.Points[count - 2], route.Points[count - 1], .5f);
                Assert.AreEqual(count - 2, route.NearestSegment(midpoint));
            }
            finally { Object.DestroyImmediate(root); }
        }

        static WorldSlope Bind(GameObject root, string tile, int id)
        {
            var asset = AssetDatabase.LoadAssetAtPath<WorldCellDefinition>(
                "Assets/FFOne/Worlds/Overworld/Cells/" + tile + "/CellDefinition.asset");
            var data = JObject.Parse(asset.Effects.Behaviour);
            var record = data["triggers"].Single(t => (string)t["kind"] == "slope" && (int)t["objectId"] == id);
            var fixture = new JObject { ["triggers"] = new JArray(record), ["waypoints"] = data["waypoints"] };
            var surface = root.AddComponent<BoxCollider>();
            var other = root.AddComponent<SphereCollider>();
            other.isTrigger = true;
            var owner = WorldBehaviour.Attach(root, fixture.ToString(), new(),
                new() { [(string)record["node"]] = new() { root.transform } }, null);
            Assert.IsEmpty(owner.Errors);
            Assert.IsFalse(owner.Slopes.ContainsKey(other));
            return owner.Slopes[surface];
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
                root.transform.position = Vector3.up * 100;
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
                player.transform.position += Vector3.up;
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
                motion.Begin(route, start, 0);
                Assert.AreEqual(Vector3.zero, motion.Drift);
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
