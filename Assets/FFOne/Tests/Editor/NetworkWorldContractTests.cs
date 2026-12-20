using ContentPaths = FFOne.Content.ContentPaths;
using FFOne.Content;
using FFOne.Network;
using FFOne.World;
using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class NetworkWorldContractTests
    {
        [Test]
        public void AimSkipsDefeatedEnemiesEvenWhenTheirCapsulesCoincide()
        {
            var root = new GameObject("Aim test");
            try
            {
                root.transform.position = new Vector3(-10000, 8000, -10000);
                var observer = Child("Observer", 0);
                observer.SetActive(false);
                var world = observer.AddComponent<NetworkWorldController>();
                var camera = observer.AddComponent<Camera>();
                camera.enabled = false;
                var replicas = observer.AddComponent<NetworkWorldEntities>();
                typeof(NetworkWorldController).GetProperty(nameof(world.Player)).SetValue(world, observer.transform);
                typeof(NetworkWorldController).GetProperty(nameof(world.View)).SetValue(world, camera);
                typeof(NetworkWorldController).GetProperty(nameof(world.Replicas)).SetValue(world, replicas);

                var front = Enemy(1, 3);
                var first = Enemy(2, 5);
                var second = Enemy(3, 5);
                Physics.SyncTransforms();
                Assert.AreSame(front, world.Target());

                // Check both orders without assuming how PhysX sorts hits at an identical distance.
                front.Entity.Hp = first.Entity.Hp = 0;
                Assert.AreSame(second, world.Target(out var contact));
                Assert.That(contact.Value.z - root.transform.position.z, Is.EqualTo(4.5f).Within(.01f));
                first.Entity.Hp = 1;
                second.Entity.Hp = 0;
                Assert.AreSame(first, world.Target());
                first.Entity.Hp = 0;
                Assert.IsNull(world.Target(out contact));
                Assert.IsNull(contact);

                first.Entity.Hp = 1;
                var player = Child("Player", 3.25f);
                typeof(NetworkWorldController).GetProperty(nameof(world.Player)).SetValue(world, player.transform);
                front.Definition.Team = 1;
                Assert.AreSame(first, world.Target(out contact), "A speaker behind the player must not block an enemy ahead.");
                Assert.That(contact.Value.z - root.transform.position.z, Is.EqualTo(4.5f).Within(.01f));
                first.Entity.Hp = 0;
                Assert.AreSame(front, world.Target(), "A nearby speaker remains available when the enemy dies.");
                first.Entity.Hp = 1;
                player.transform.localPosition = Vector3.forward * 2;
                Assert.AreSame(front, world.Target(), "A speaker in front of the player retains priority.");
                front.Definition.Team = 2;
                Child("Wall", 4).AddComponent<BoxCollider>();
                Physics.SyncTransforms();
                Assert.IsNull(world.Target(out contact));
                Assert.That(contact.Value.z - root.transform.position.z, Is.EqualTo(3.5f).Within(.01f));

                front.Definition.Team = 1;
                Assert.AreSame(front, world.Target(), "A non-hostile speaker remains selectable at zero HP.");
                front.Entity = new WorldEntity { Kind = WorldEntityKind.Player, Id = 4, Hp = 0 };
                front.Definition = null;
                Assert.AreSame(front, world.Target(), "A fallen player can still be targeted for revival.");

                GameObject Child(string name, float distance)
                {
                    var child = new GameObject(name);
                    child.transform.SetParent(root.transform, false);
                    child.transform.localPosition = Vector3.forward * distance;
                    return child;
                }

                NetworkEntityView Enemy(int id, float distance)
                {
                    var actor = Child("Enemy " + id, distance).AddComponent<NetworkEntityView>();
                    actor.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, Id = id, Hp = 1 };
                    actor.Definition = new WorldNpcDefinition { Team = 2 };
                    var capsule = actor.gameObject.AddComponent<CapsuleCollider>();
                    capsule.radius = .5f;
                    capsule.isTrigger = true;
                    return actor;
                }
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void PublishedKndZiplineUsesItsNativeVolumeAndLeavesTheActiveCell()
        {
            const string path = "Assets/FFOne/Worlds/Overworld/Cells/map_12_15/CellDefinition.asset";
            var asset = AssetDatabase.LoadAssetAtPath<WorldCellDefinition>(path);
            Assert.IsNotNull(asset);
            Assert.IsNotNull(asset.Effects);
            var data = JObject.Parse(asset.Effects.Behaviour);
            var trigger = data["triggers"].First(t => (string)t["kind"] == "zipline" && (bool)t["enabled"]);
            var volume = data["triggerVolumes"].First(v => (string)v["node"] == (string)trigger["node"] && (bool)v["isTrigger"]);
            var root = new GameObject("KND zipline contract");
            var camera = root.AddComponent<Camera>();
            var fixture = new JObject { ["triggers"] = new JArray(trigger), ["triggerVolumes"] = new JArray(volume) };
            try
            {
                var owner = WorldBehaviour.Attach(root, fixture.ToString(), new(), new(), camera);
                var matrix = WorldBehaviour.NativeMatrix(trigger["worldMatrix"]);
                var center = matrix.MultiplyPoint3x4(WorldBehaviour.Vector(volume["center"]));
                var route = WorldZipline.Find(camera, center);
                Assert.IsNotNull(route, "The original volume admits a player at its local center.");
                Assert.AreSame(owner, route.Owner);
                Assert.That(Vector3.Distance(route.Start, route.End), Is.GreaterThan(.01f));
                Assert.That(route.Speed, Is.EqualTo((float)trigger["velocity"]));
                Assert.IsNull(WorldZipline.Find(camera, center + Vector3.up * 100));
                root.SetActive(false);
                Assert.IsNull(WorldZipline.Find(camera, center), "An unloading cell must never admit a ride.");
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void JumpPadRequiresEntryAndContactWithItsOwnSurfaceWithinThreeSeconds()
        {
            var asset = AssetDatabase.LoadAssetAtPath<WorldCellDefinition>(
                "Assets/FFOne/Worlds/Overworld/Cells/map_11_01/CellDefinition.asset");
            var data = JObject.Parse(asset.Effects.Behaviour);
            var trigger = data["triggers"].Single(t => (int?)t["objectId"] == 27000012);
            var volume = data["triggerVolumes"].First(v => (string)v["node"] == (string)trigger["node"] && (bool)v["isTrigger"]);
            var fixture = new JObject { ["triggers"] = new JArray(trigger), ["triggerVolumes"] = new JArray(volume) };
            var root = new GameObject("Jump pad test");
            var player = new GameObject("Jump pad probe");
            var camera = player.AddComponent<Camera>();
            try
            {
                var surface = root.AddComponent<BoxCollider>();
                var owner = WorldBehaviour.Attach(root, fixture.ToString(), new(),
                    new() { [(string)trigger["node"]] = new() { root.transform } }, camera);
                var motor = player.AddComponent<CharacterController>();
                var pad = owner.JumpPads.Single();
                var center = new Vector3(5970, -55.57f, 861.98f);
                Assert.That(pad.DistanceSquared(center, .5f, .3f), Is.LessThan(.01f));
                Assert.IsTrue(float.IsPositiveInfinity(pad.DistanceSquared(center + 4 * Vector3.right, .5f, .3f)));
                var contact = new JumpPadContact();
                Assert.AreEqual(0, contact.Consume(surface));
                contact.Update(pad, 1);
                Assert.AreEqual(0, contact.Consume(null));
                Assert.AreEqual(0, contact.Consume(motor));
                contact.Update(pad, 2);
                Assert.AreEqual(10, contact.Consume(surface));
                contact.Update(pad, 3);
                Assert.AreEqual(0, contact.Consume(surface));
                contact.Update(null, 4);
                contact.Update(pad, 5);
                contact.Update(pad, 8.1f);
                Assert.AreEqual(0, contact.Consume(surface));
                contact.Update(null, 9);
                contact.Update(pad, 10);
                owner.enabled = false;
                Assert.AreEqual(0, contact.Consume(surface));
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(player);
            }
        }

        [TestCase(13f, false, 8.45f)]
        [TestCase(13f, true, 8.45f)]
        [TestCase(40f, false, 69.31f)]
        [TestCase(40f, true, 80f)]
        public void JumpPadHeightRespectsImpulseAndHeldJump(float power, bool held, float height)
        {
            const float delta = 1f / 60;
            // Step moves at the full launch velocity on the first sweep.
            float velocity = power, rise = power * delta;
            for (int frame = 1; frame < 360 && velocity > 0; frame++)
            {
                float age = frame * delta;
                velocity = NativePlayerMotor.AdvanceJump(velocity, held, age, delta, !WorldJumpPad.KeepImpulse(age, held));
                rise += velocity * delta;
            }
            Assert.That(rise, Is.EqualTo(height).Within(.5f));
        }

        [TestCase(762, 7822.79f, -15.65f, 4893.49f)]
        [TestCase(827, 7777.12f, 2.69f, 5017.47f)]
        public void LairZiplinesReachTheirPublishedLandings(int id, float x, float y, float z)
        {
            var asset = AssetDatabase.LoadAssetAtPath<WorldCellDefinition>(
                "Assets/FFOne/Worlds/Overworld/Cells/map_15_09/CellDefinition.asset");
            var data = JObject.Parse(asset.Effects.Behaviour);
            var trigger = data["triggers"].Single(t => (int?)t["cneId"] == id && (string)t["kind"] == "zipline");
            var volume = data["triggerVolumes"].First(v => (string)v["node"] == (string)trigger["node"] && (bool)v["isTrigger"]);
            var root = new GameObject("Lair route");
            try
            {
                var owner = root.AddComponent<WorldBehaviour>();
                var route = new WorldZipline(owner, null, trigger, volume);
                Assert.That(Vector3.Distance(route.End, new Vector3(x, y, z)), Is.LessThan(.02f));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [TestCase(5f, false, true)]
        [TestCase(5f, true, false)]
        [TestCase(20f, false, false)]
        public void ZiplineMovementReplicatesAttachmentOnlyDuringTheRide(float moved, bool detached, bool attached)
        {
            var request = ProtocolZipline.Movement((100, 200, 300), (400, 500, 600),
                (.25f, -.5f, .75f), moved, 20f, -24, 600, detached);
            Assert.AreEqual(76, request.Length);
            Assert.AreEqual(100, Protocol0104.Read32(request, 8));
            Assert.AreEqual(.75f, BitConverter.Int32BitsToSingle(Protocol0104.Read32(request, 52)));
            Assert.AreEqual(detached ? 1 : 0, Protocol0104.Read32(request, 56));
            var response = new byte[88];
            Array.Copy(request, response, request.Length);
            Protocol0104.Write32(response, 76, 12);
            Protocol0104.Write64(response, 80, 99L);
            Assert.IsTrue(ProtocolWorld.TryDecode(new ProtocolFrame(ProtocolZipline.Broadcast, response), out var updates));
            var entity = updates.Single().Entity;
            Assert.AreEqual((12, 400, 500, 600, -24, 600), (entity.Id, entity.X, entity.Y, entity.Z, entity.Angle, entity.Speed));
            Assert.AreEqual(99UL, entity.ServerTime);
            Assert.AreEqual(attached, entity.Ziplining);
            Assert.AreEqual(!attached, entity.Jumping);
        }

        [TestCase(3f, 4f, 12f, 1300)]
        [TestCase(-3f, 4f, -12f, 1300)]
        [TestCase(0f, 0f, 0f, 0)]
        public void LauncherPreservesVelocitySpeedAndLanding(float x, float y, float z, int speed)
        {
            var request = ProtocolLauncher.Movement((150, 420, -300), x, y, z, 45);
            Assert.AreEqual(40, request.Length);
            Assert.AreEqual((x * 100, y * 100, z * 100), ((float)Protocol0104.Read32(request, 20),
                (float)Protocol0104.Read32(request, 24), (float)Protocol0104.Read32(request, 28)));
            Assert.AreEqual(speed, Protocol0104.Read32(request, 36));
            var response = new byte[52];
            Array.Copy(request, response, request.Length);
            Protocol0104.Write32(response, 40, 15);
            Protocol0104.Write64(response, 44, 9876543210L);
            Assert.True(ProtocolWorld.TryDecode(new ProtocolFrame(0x31000076, response), out var updates));
            var update = updates.Single();
            Assert.True(update.HasHeading);
            var entity = update.Entity;
            Assert.AreEqual((15, 150, 420, -300, 45, speed), (entity.Id, entity.X, entity.Y, entity.Z, entity.Angle, entity.Speed));
            Assert.AreEqual(speed > 0, entity.Jumping);
            Assert.AreEqual(9876543210UL, entity.ServerTime);
            Assert.Throws<ProtocolException>(() => ProtocolWorld.TryDecode(new ProtocolFrame(0x31000076, request), out _));
            Protocol0104.Write32(response, 40, 0);
            Assert.Throws<ProtocolException>(() => ProtocolWorld.TryDecode(new ProtocolFrame(0x31000076, response), out _));
        }

        [Test]
        public void ProtocolPositionUsesCentimetresAndZUpWithoutBevyReflection()
        {
            var unity = WorldCoordinates.FromServer(125, 375, -250);
            Assert.AreEqual(new Vector3(1.25f, -2.5f, 3.75f), unity);
            Assert.AreEqual(new Vector3Int(125, 375, -250), WorldCoordinates.ToServer(unity));
            // Legacy casts truncate toward zero; rounding negative coordinates changes tile-boundary behavior.
            Assert.AreEqual(new Vector3Int(-125, 375, -250), WorldCoordinates.ToServer(new Vector3(-1.259f, -2.509f, 3.759f)));
        }

        [TestCase(-180, 0f)]
        [TestCase(-90, 90f)]
        [TestCase(0, 180f)]
        [TestCase(90, 270f)]
        [TestCase(179, 359f)]
        public void EntryHeadingAndOutgoingHeadingAreInverse(int protocol, float unity)
        {
            Assert.AreEqual(unity, WorldCoordinates.FromServerHeading(protocol));
            Assert.AreEqual(protocol, WorldCoordinates.ToServerHeading(unity));
        }

        [Test]
        public void HeadingWrapsAndTruncatesBeforeTheProtocolHalfTurn()
        {
            Assert.AreEqual(-90, WorldCoordinates.ToServerHeading(450.9f));
            Assert.AreEqual(90, WorldCoordinates.ToServerHeading(-89.1f));
            Assert.AreEqual(0, WorldCoordinates.FromServerHeading(180));
        }

        [TestCase(0, 0, 0)]
        [TestCase(0, 1, 1)]
        [TestCase(1, 1, 2)]
        [TestCase(1, 0, 3)]
        [TestCase(1, -1, 4)]
        [TestCase(0, -1, 5)]
        [TestCase(-1, -1, 6)]
        [TestCase(-1, 0, 7)]
        [TestCase(-1, 1, 8)]
        public void DirectionUsesLegacyCompassKeys(float side, float forward, byte expected)
            => Assert.AreEqual(expected, WorldCoordinates.Direction(side, forward));

        [Test]
        public void CoverageRequiresOverworldAndActualImportedTileInterior()
        {
            var catalog = ScriptableObject.CreateInstance<WorldCatalog>();
            try
            {
                Assert.IsFalse(NetworkWorldController.HasCoverage(null, 0, Vector3.zero));
                Assert.IsFalse(NetworkWorldController.HasCoverage(catalog, 0, Vector3.zero));
                catalog.Tiles = new[]
                {
                    new WorldTileReference { Id = "a", Minimum = new Vector3(-100, -10, -200), Maximum = new Vector3(0, 10, -100),
                        OverflowCenters = new[] { new Vector2(500, 500) } },
                    new WorldTileReference { Id = "b", Minimum = new Vector3(0, -10, -200), Maximum = new Vector3(100, 10, -100) }
                };
                Assert.IsTrue(NetworkWorldController.HasCoverage(catalog, 0, new Vector3(-100, 9000, -200)), "Minimum edges included; elevation does not select the tile.");
                Assert.IsTrue(NetworkWorldController.HasCoverage(catalog, 0, new Vector3(0, 0, -150)), "Shared boundary belongs to the next tile.");
                Assert.IsFalse(NetworkWorldController.HasCoverage(catalog, 0, new Vector3(100, 0, -150)), "Maximum X is excluded.");
                Assert.IsFalse(NetworkWorldController.HasCoverage(catalog, 0, new Vector3(-50, 0, -100)), "Maximum Z is excluded.");
                Assert.IsFalse(NetworkWorldController.HasCoverage(catalog, 0, new Vector3(-100.01f, 0, -150)), "Nearby is not covered.");
                Assert.IsFalse(NetworkWorldController.HasCoverage(catalog, 0, new Vector3(500, 0, 500)), "Distant visual overflow does not establish playable map coverage.");
                Assert.IsFalse(NetworkWorldController.HasCoverage(catalog, 1, new Vector3(-50, 0, -150)), "Overworld geometry cannot stand in for an instance.");
            }
            finally { Object.DestroyImmediate(catalog); }
        }
    }
}
