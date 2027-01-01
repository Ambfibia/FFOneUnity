using System.Reflection;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class ChatMovementTests
    {
        GameObject player;
        NetworkWorldController world;

        [SetUp]
        public void SetUp()
        {
            player = new GameObject("Chat movement test");
            player.transform.position = Vector3.up * 1000;
            var motor = player.AddComponent<CharacterController>();
            NativePlayerMotor.Configure(motor);
            world = player.AddComponent<NetworkWorldController>();
            typeof(NetworkWorldController).GetField("motor", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(world, motor);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(player);

        [Test]
        public void ConfirmedValuesUseCentimetresAndResetOnWorldExit()
        {
            world.ApplyChatMovementValue(6, 900);
            world.ApplyChatMovementValue(7, 750);
            world.ApplyChatMovementValue(6, -1);
            world.ApplyChatMovementValue(7, NetworkWorldController.MaxChatMovementValue + 1);
            Assert.That(world.BuffJumpVelocity, Is.EqualTo(7.5f));
            Assert.That(world.SetChatFlight(null), Is.True);
            float start = player.transform.position.y;
            world.StepChatFlight(Vector3.zero, true, true, false, .1f);
            Assert.That(player.transform.position.y - start, Is.EqualTo(.9f).Within(.001f));
            Assert.That(world.Jumping, Is.False);
            Assert.That(world.SetChatFlight(null), Is.False);
            world.Stop();
            Assert.That(world.BuffJumpVelocity, Is.EqualTo(NativePlayerMotor.JumpSpeed));
        }

        [Test]
        public void FlightCannotLeaveTheWorldAndCanImmediatelyTurnBack()
        {
            world.SetChatFlight(true);
            var start = WorldCoordinates.FromServer(627890, 10, -8323);
            NativePlayerMotor.Teleport(player.GetComponent<CharacterController>(), start);
            var flags = world.StepChatFlight(Vector3.back * NetworkWorldController.MaxChatMovementValue / 100f, true, false, false, .1f);
            Assert.That(flags.HasFlag(CollisionFlags.Sides), Is.True);
            Assert.That(player.transform.position, Is.EqualTo(start));
            world.StepChatFlight(Vector3.forward * 10, true, false, false, .1f);
            Assert.That(player.transform.position.z, Is.GreaterThan(start.z));
            Assert.That(world.ChatFlight, Is.True);
        }

        [TestCase(511.9f, 4700, 1, 0, true)]  // No scene east of map_00_09.
        [TestCase(6278.9f, 511.9f, 0, 1, false)] // map_12_00 to map_12_01.
        public void FlightCrossesOnlyPublishedBorders(float x, float z, float dx, float dz, bool blocked)
        {
            var start = new Vector3(x, 1000, z);
            var motor = player.GetComponent<CharacterController>();
            NativePlayerMotor.Teleport(motor, start);
            world.SetChatFlight(true);
            var flags = world.StepChatFlight(new Vector3(dx, 0, dz) * 10, true, false, false, .1f);
            Assert.That(flags.HasFlag(CollisionFlags.Sides), Is.EqualTo(blocked));
            Assert.That(player.transform.position == start, Is.EqualTo(blocked));
        }

        [Test]
        public void PreviewWaitsAtRoutePointsAndWrapsOnlyCyclicPaths()
        {
            var points = new[]
            {
                new AdminRoutePlayback.Point(Vector3.zero, 8, .25f),
                new AdminRoutePlayback.Point(Vector3.forward, 8, 0)
            };
            foreach (bool cycle in new[] { false, true })
            {
                var route = new AdminRoutePlayback(points, cycle, true);
                void Step(float delta) => route.Advance(route.NextPosition(delta), delta);
                Assert.That(route.Position, Is.EqualTo(Vector3.zero));
                Step(.25f);
                Assert.That(route.Position, Is.EqualTo(Vector3.zero));
                Step(.0625f);
                Assert.That(route.Position.z, Is.EqualTo(.5f));
                Step(.0625f);
                Assert.That(route.Position, Is.EqualTo(Vector3.forward));
                Assert.That(route.Finished, Is.EqualTo(!cycle));
                Step(.125f);
                Assert.That(route.Position, Is.EqualTo(cycle ? Vector3.zero : Vector3.forward));
            }
        }

        [Test]
        public void RoutePreviewRequiresContinuousMovementForOverOneSecond()
        {
            var route = new AdminRoutePlayback(new[]
            {
                new AdminRoutePlayback.Point(Vector3.zero, 3, 0),
                new AdminRoutePlayback.Point(Vector3.forward, 3, 0)
            }, false, false);
            Assert.False(route.Interrupted(true, .8f));
            Assert.False(route.Interrupted(false, .01f));
            Assert.False(route.Interrupted(true, 1));
            Assert.True(route.Interrupted(true, .001f));
        }

        [Test]
        public void NoClipCrossesSolidWallsAndRestoresPreviousFlight()
        {
            var wall = new GameObject("Flight wall");
            try
            {
                var start = player.transform.position;
                wall.transform.position = start + Vector3.up + Vector3.forward;
                wall.AddComponent<BoxCollider>().size = new Vector3(3, 5, .25f);
                Physics.SyncTransforms();
                Assert.True(world.SetNoClip(true));
                Assert.True(world.ChatFlight);
                world.StepChatFlight(Vector3.forward * 20, true, false, false, .1f);
                Assert.That(player.transform.position.z, Is.EqualTo(start.z + 2).Within(.001f));
                Assert.False(world.SetNoClip(false));
                Assert.False(world.ChatFlight);
                world.SetChatFlight(true);
                world.SetNoClip(true);
                world.SetNoClip(false);
                Assert.True(world.ChatFlight);
                world.SetNoClip(true);
                world.SetChatFlight(false);
                Assert.False(world.NoClip);
                Assert.True(player.GetComponent<CharacterController>().detectCollisions);
            }
            finally { Object.DestroyImmediate(wall); }
        }

        [Test]
        public void FlightHoversWithoutInputAndSweepsAgainstTheCeiling()
        {
            world.SetChatFlight(true);
            var start = player.transform.position;
            world.StepChatFlight(Vector3.forward, false, true, false, .1f);
            world.StepChatFlight(Vector3.zero, true, true, true, .1f);
            world.StepChatFlight(Vector3.zero, true, false, false, .1f);
            Assert.That(player.transform.position, Is.EqualTo(start));

            var ceiling = new GameObject("Flight ceiling");
            try
            {
                ceiling.transform.position = start + Vector3.up * 2.5f;
                ceiling.AddComponent<BoxCollider>();
                Physics.SyncTransforms();
                var hits = world.StepChatFlight(Vector3.zero, true, true, false, .1f);
                Assert.That(hits.HasFlag(CollisionFlags.Above), Is.True);
                Assert.That(player.transform.position.y - start.y, Is.InRange(.35f, .46f));
                world.StepChatFlight(Vector3.zero, true, false, true, .1f);
                Assert.That(player.transform.position.y, Is.LessThan(start.y));
            }
            finally
            {
                Object.DestroyImmediate(ceiling);
            }
        }
    }
}
