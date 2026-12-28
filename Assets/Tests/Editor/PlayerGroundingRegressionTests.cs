using System.Linq;
using System.Reflection;
using FFOne.Content;
using FFOne.Tutorial;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class PlayerGroundingRegressionTests
    {
        [TestCase(60)]
        [TestCase(10)]
        public void LandingOnTheNanoStationUsesItsAuthoredRoof(int fps)
        {
            const string path = "Assets/Characters/NPCs/npc_nano_station/Prefabs/npc_nano_station.prefab";
            var root = new GameObject("nano station landing");
            try
            {
                var prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(path);
                var station = Object.Instantiate(prefab, root.transform, false);
                var roof = station.GetComponentInChildren<MeshCollider>();
                Physics.SyncTransforms();
                var start = roof.bounds.center + Vector3.up * (roof.bounds.extents.y + 3);
                Assert.That(roof.Raycast(new Ray(start, Vector3.down), out var contact, 4), Is.True);
                Assert.That(contact.normal.y, Is.GreaterThan(.9f));
                var motor = new GameObject("player").AddComponent<CharacterController>();
                motor.transform.SetParent(root.transform, false);
                motor.transform.position = start;
                NativePlayerMotor.Configure(motor);
                float vertical = -10, age = 0;
                for (int i = 0; i < fps * 2; i++)
                {
                    NativePlayerMotor.Step(motor, Vector3.zero, ref vertical, ref age, 1f / fps, false, false);
                    Assert.That(motor.transform.position.y, Is.GreaterThanOrEqualTo(contact.point.y - .04f));
                }
                Assert.That(motor.transform.position.y, Is.EqualTo(contact.point.y).Within(.05f));
                Assert.That(NativePlayerMotor.IsGrounded(motor, vertical), Is.True);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void OnlyWaterSupportingTheFeetCountsAsWaterContact()
        {
            var root = new GameObject("water contact");
            var mesh = new Mesh();
            try
            {
                var stream = root.AddComponent<WorldStreamer>();
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var tiles = (System.Collections.IDictionary)typeof(WorldStreamer).GetField("tiles", flags).GetValue(stream);
                var type = typeof(WorldStreamer).GetNestedType("Tile", BindingFlags.NonPublic);
                var tile = System.Activator.CreateInstance(type, true);
                type.GetField("Root", flags).SetValue(tile, root);
                type.GetField("Ready", flags).SetValue(tile, true);
                tiles.Add("water", tile);
                mesh.vertices = new[] { new Vector3(-2, 0, -2), new Vector3(-2, 0, 2), new Vector3(2, 0, 2), new Vector3(2, 0, -2) };
                mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
                var water = new GameObject("ffWater upper").AddComponent<MeshCollider>();
                water.transform.SetParent(root.transform, false);
                water.sharedMesh = mesh;
                var motor = new GameObject("player").AddComponent<CharacterController>();
                motor.transform.SetParent(root.transform, false);
                NativePlayerMotor.Configure(motor);
                NativePlayerMotor.Surface Contact()
                {
                    Physics.SyncTransforms();
                    return NativePlayerMotor.Contact(motor, stream);
                }
                Assert.That(Contact(), Is.EqualTo(NativePlayerMotor.Surface.Water));
                water.transform.localPosition = Vector3.up;
                Assert.That(Contact(), Is.EqualTo(NativePlayerMotor.Surface.Other), "Water overhead");
                water.transform.localPosition = Vector3.down * .2f;
                var walkway = new GameObject("walkway").AddComponent<BoxCollider>();
                walkway.transform.SetParent(root.transform, false);
                walkway.center = Vector3.down * .5f;
                Assert.That(Contact(), Is.EqualTo(NativePlayerMotor.Surface.Other), "A solid deck above water");
                motor.transform.localPosition = Vector3.right * .63f;
                Assert.That(Contact(), Is.EqualTo(NativePlayerMotor.Surface.Other), "Feet still supported at the edge");
                walkway.enabled = false;
                water.name = "ffPoison pool";
                Assert.That(Contact(), Is.EqualTo(NativePlayerMotor.Surface.Water));
                motor.transform.localPosition = Vector3.right * 2.13f;
                Assert.That(Contact(), Is.EqualTo(NativePlayerMotor.Surface.Water), "Water supports the capsule at the bank");
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
            }
        }

        [TestCase(8f, 60)]
        [TestCase(12f, 30)]
        [TestCase(35f, 10)]
        public void FastMovementStaysOnAdjacentTriangleSurfaces(float speed, int fps)
        {
            var root = new GameObject("joined ground");
            var mesh = new Mesh();
            try
            {
                root.transform.position = new Vector3(2048, 0, 3072);
                mesh.vertices = new[] { new Vector3(-2, 0, -2), new Vector3(-2, 0, 2), new Vector3(2, 0, 2), new Vector3(2, 0, -2) };
                mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
                for (int i = 0; i <= 10; i++)
                {
                    var floor = new GameObject("tile").AddComponent<MeshCollider>();
                    floor.transform.SetParent(root.transform, false);
                    floor.transform.localPosition = Vector3.forward * (4 * i);
                    floor.sharedMesh = mesh;
                }
                var motor = new GameObject("runner").AddComponent<CharacterController>();
                motor.transform.SetParent(root.transform, false);
                motor.transform.localPosition = Vector3.up * .05f;
                NativePlayerMotor.Configure(motor);
                Physics.SyncTransforms();
                float vertical = 0, age = 0;
                for (int i = 0; i < fps; i++)
                {
                    NativePlayerMotor.Step(motor, Vector3.forward * speed, ref vertical, ref age, 1f / fps, false, false);
                    Assert.That(motor.transform.localPosition.y, Is.InRange(-.04f, .06f), "Frame " + i);
                }
                Assert.That(motor.transform.localPosition.z, Is.EqualTo(speed).Within(.1f));
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void ReleasedJumpIsLowerAndHeldJumpStillLandsAtDifferentFrameRates()
        {
            foreach (float delta in new[] { 1f / 120, 1f / 60, 1f / 50, 1f / 30, .1f })
            {
                float shortJump = JumpHeight(.05f, delta);
                float longJump = JumpHeight(1, delta);
                Assert.That(longJump, Is.GreaterThan(shortJump + 1), "Held versus tap at " + delta);
                Assert.That(shortJump, Is.EqualTo(.49f).Within(.06f), "Tap apex at " + delta);
                Assert.That(longJump, Is.EqualTo(1.78f).Within(.06f), "Held apex at " + delta);
            }
            Assert.That(JumpHeight(.1f, .1f), Is.EqualTo(.81f).Within(.06f), "One full frame held at 10 Hz");
        }

        [Test]
        public void HeldJumpReturnsToNormalGravityOnlyAfterCooldown()
        {
            Assert.That(NativePlayerMotor.AdvanceJump(4, true, .1f, .02f), Is.EqualTo(3.6f).Within(.0001f));
            Assert.That(NativePlayerMotor.AdvanceJump(4, true, .49f, .02f), Is.EqualTo(3.7f).Within(.0001f));
            Assert.That(NativePlayerMotor.AdvanceJump(4, false, .49f, .02f), Is.EqualTo(1.3411f).Within(.0001f));
            Assert.That(NativePlayerMotor.AdvanceJump(4, true, .49f, .02f, false), Is.EqualTo(3.8f).Within(.0001f));
            Assert.That(NativePlayerMotor.AdvanceJump(.85f, true, .51f, .01f), Is.EqualTo(.75f).Within(.0001f));
            Assert.That(NativePlayerMotor.AdvanceJump(.6f, true, .4f, .05f), Is.EqualTo(.3f).Within(.0001f));
            Assert.That(NativePlayerMotor.AdvanceJump(.6f, true, .4f, .05f, false), Is.EqualTo(.1f).Within(.0001f));
            Assert.That(NativePlayerMotor.AdvanceJump(-9.9f, true, 1, .02f), Is.EqualTo(-10));
            Assert.That(NativePlayerMotor.AdvanceJump(-19.9f, false, 1, .02f), Is.EqualTo(-20));
        }

        [Test]
        public void ReleasingJumpBrakesOverMultipleSweepsAndDoesNotDoubleTheInitialFall()
        {
            const float dt = 1f / 60;
            float first = NativePlayerMotor.AdvanceJump(8, false, .05f, dt);
            float second = NativePlayerMotor.AdvanceJump(first, false, .05f + dt, dt);
            Assert.That(first, Is.InRange(3f, 4f));
            Assert.That(second, Is.InRange(1f, 2f));
            Assert.That(NativePlayerMotor.AdvanceJump(8, false, .05f, 0), Is.EqualTo(8));
            Assert.That(NativePlayerMotor.AdvanceJump(-.2f, false, .15f, dt), Is.EqualTo(-.25f).Within(.0001f));
            Assert.That(NativePlayerMotor.AdvanceJump(-2, false, .3f, dt), Is.EqualTo(-2 - NativePlayerMotor.Gravity * dt).Within(.0001f));
        }

        [Test]
        public void WalkingOffAnEdgeKeepsOneJumpUntilTheFallThreshold()
        {
            var input = new NativePlayerMotor.JumpInput();
            Assert.That(input.TryLaunch(true, true, false, 0, 0), Is.False, "Airborne spawn");
            Assert.That(input.TryLaunch(true, false, true, 0, 1), Is.False, "Expired press");
            Assert.That(input.TryLaunch(true, true, false, -5, 1.5f), Is.True);
            Assert.That(input.TryLaunch(true, true, false, -1, 2.1f), Is.False, "No double jump");
            Assert.That(input.TryLaunch(true, false, true, 0, 3), Is.False);
            Assert.That(input.TryLaunch(true, true, false, -5.01f, 3.5f), Is.False);
        }

        [Test]
        public void PressSurvivesLandingAndCooldownOnceButNotBlockedInput()
        {
            var input = new NativePlayerMotor.JumpInput();
            Assert.That(input.TryLaunch(true, true, false, -8, 1), Is.False);
            Assert.That(input.TryLaunch(true, false, true, 0, 1.05f), Is.True, "Landing");
            Assert.That(input.TryLaunch(true, true, true, 0, 1.48f), Is.False);
            Assert.That(input.TryLaunch(true, false, true, 0, 1.55f), Is.True, "Cooldown");
            Assert.That(input.TryLaunch(true, false, true, 0, 2.1f), Is.False, "No auto-repeat");
            Assert.That(input.TryLaunch(true, true, false, -8, 3), Is.False);
            Assert.That(input.TryLaunch(false, false, true, 0, 3.01f), Is.False);
            Assert.That(input.TryLaunch(true, false, true, 0, 3.02f), Is.False, "Blocked");
        }

        [Test]
        public void CapsuleLipSupportsJumpAndWalkingOffUsesOrdinaryGravity()
        {
            var root = new GameObject("edge support regression");
            root.transform.position = Vector3.one * 10000;
            try
            {
                var floor = new GameObject("ledge").AddComponent<BoxCollider>();
                floor.transform.SetParent(root.transform, false);
                floor.transform.localPosition = new Vector3(-2, -.5f, 0);
                floor.size = new Vector3(4, 1, 4);
                var motor = new GameObject("player").AddComponent<CharacterController>();
                motor.transform.SetParent(root.transform, false);
                NativePlayerMotor.Configure(motor);
                // The centre ray misses the ledge, but its edge touches the
                // walkable part of the controller's lower hemisphere.
                motor.transform.localPosition = new Vector3(.22f, -.06f, 0);
                Physics.SyncTransforms();
                Assert.That(NativePlayerMotor.IsGrounded(motor, 0), Is.True);
                NativePlayerMotor.Teleport(motor, root.transform.TransformPoint(Vector3.right));
                Assert.That(NativePlayerMotor.IsGrounded(motor, 0), Is.False);
                float vertical = 0, age = 0;
                NativePlayerMotor.Step(motor, Vector3.zero, ref vertical, ref age, 1f / 60, false, false, jumping: false);
                Assert.That(vertical, Is.EqualTo(-10f / 60).Within(.0001f));
            }
            finally { Object.DestroyImmediate(root); }
        }

        static float JumpHeight(float hold, float delta)
        {
            var root = new GameObject("jump regression");
            root.transform.position = Vector3.one * 10000;
            try
            {
                var floor = new GameObject("floor", typeof(BoxCollider)); floor.transform.SetParent(root.transform);
                floor.transform.localPosition = new Vector3(0, -.5f, 0); floor.GetComponent<BoxCollider>().size = new Vector3(20, 1, 20);
                var player = new GameObject("player", typeof(CharacterController)); player.transform.SetParent(root.transform);
                player.transform.localPosition = Vector3.zero;
                var motor = player.GetComponent<CharacterController>(); NativePlayerMotor.Configure(motor);
                Physics.SyncTransforms();
                float velocity = 5.68f * NativePlayerMotor.JumpMultiplier, peak = 0, age = 0;
                float elapsed = 0;
                for (int i = 0; i < Mathf.CeilToInt(3 / delta); i++)
                {
                    // End the held sample at the actual release instant. A 50 ms
                    // tap must not become a 100 ms hold in the 10 Hz run.
                    bool held = elapsed < hold - .00001f;
                    float dt = held ? Mathf.Min(delta, hold - elapsed) : delta;
                    NativePlayerMotor.Step(motor, Vector3.zero, ref velocity, ref age, dt, held, i == 0);
                    elapsed += dt;
                    peak = Mathf.Max(peak, player.transform.localPosition.y);
                }
                Assert.That(NativePlayerMotor.IsGrounded(motor, velocity), Is.True);
                Assert.That(player.transform.localPosition.y, Is.InRange(-.04f, .08f));
                return peak;
            }
            finally { Object.DestroyImmediate(root); }
        }

        static CharacterController OnRamp(Transform root, float slope)
        {
            var ramp = new GameObject("slope", typeof(BoxCollider));
            ramp.transform.SetParent(root, false);
            ramp.GetComponent<BoxCollider>().size = new Vector3(8, .5f, 20);
            ramp.transform.localRotation = Quaternion.Euler(slope, 0, 0);
            var player = new GameObject("player", typeof(CharacterController));
            player.transform.SetParent(root, false);
            var motor = player.GetComponent<CharacterController>();
            NativePlayerMotor.Configure(motor);
            float y = (.25f + motor.radius + motor.skinWidth) / Mathf.Cos(slope * Mathf.Deg2Rad) - motor.radius;
            player.transform.localPosition = Vector3.up * (y + .04f);
            Physics.SyncTransforms();
            motor.Move(Vector3.down * .12f);
            return motor;
        }

        [TestCase(35, true)]
        [TestCase(49, true)]
        [TestCase(51, false)]
        [TestCase(60, false)]
        [TestCase(70, false)]
        public void OnlyWalkableFacesSupportAnotherJump(float slope, bool walkable)
        {
            var root = new GameObject("slope jump regression");
            root.transform.position = Vector3.one * 10000;
            try
            {
                var motor = OnRamp(root.transform, slope);
                Assert.That(NativePlayerMotor.IsGrounded(motor, 0), Is.EqualTo(walkable));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [TestCase(51, 0, 120)]
        [TestCase(60, 0, 60)]
        [TestCase(60, -8, 60)]
        [TestCase(70, -8, 30)]
        [TestCase(85, -8, 60)]
        public void SteepContactSlidesWithoutLandingEvenWhenPushingUphill(float slope, float input, int fps)
        {
            var root = new GameObject("steep contact regression");
            root.transform.position = Vector3.one * 10000;
            try
            {
                var motor = OnRamp(root.transform, slope);
                var start = motor.transform.position;
                float velocity = 0, age = 0;
                for (int i = 0; i < fps / 2; i++)
                {
                    var flags = NativePlayerMotor.Step(motor, Vector3.forward * input, ref velocity, ref age, 1f / fps, false, false);
                    Assert.That(flags & CollisionFlags.Below, Is.EqualTo(CollisionFlags.None));
                }
                var delta = motor.transform.position - start;
                Assert.That(delta.y, Is.LessThan(-.5f));
                Assert.That(delta.z, Is.GreaterThan(.1f));
                Assert.That(velocity, Is.LessThan(0));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void SteepMeshReleasesThePlayerOntoWalkableGround()
        {
            var root = new GameObject("mesh slide regression");
            root.transform.SetPositionAndRotation(Vector3.one * 10000, Quaternion.Euler(0, 35, 0));
            var mesh = new Mesh();
            try
            {
                mesh.vertices = new[] {
                    new Vector3(-4, 0, -5), new Vector3(-4, 0, 5),
                    new Vector3(4, 0, 5), new Vector3(4, 0, -5)
                };
                mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
                var slope = new GameObject("mesh").AddComponent<MeshCollider>();
                slope.transform.SetParent(root.transform, false);
                slope.transform.localRotation = Quaternion.Euler(60, 0, 0);
                slope.sharedMesh = mesh;
                var floor = new GameObject("floor").AddComponent<BoxCollider>();
                floor.transform.SetParent(root.transform, false);
                floor.transform.localPosition = Vector3.down * 2.5f;
                floor.size = new Vector3(20, 1, 20);
                var motor = new GameObject("player").AddComponent<CharacterController>();
                motor.transform.SetParent(root.transform, false);
                motor.transform.localPosition = Vector3.up;
                NativePlayerMotor.Configure(motor);
                Physics.SyncTransforms();
                float velocity = 0, age = 0;
                for (int i = 0; i < 120; i++)
                    NativePlayerMotor.Step(motor, Vector3.zero, ref velocity, ref age, 1f / 60, false, false);
                Assert.That(motor.transform.localPosition.y, Is.EqualTo(-2).Within(.05f));
                Assert.That(motor.transform.localPosition.z, Is.GreaterThan(1));
                Assert.That(NativePlayerMotor.IsGrounded(motor, velocity), Is.True);
                Assert.That(velocity, Is.Zero);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void DescendingSlopeRetainsSupportAndWallIsNotGround()
        {
            var root = new GameObject("slope regression");
            root.transform.position = Vector3.one * 10000;
            try
            {
                var ramp = new GameObject("ramp", typeof(BoxCollider)); ramp.transform.SetParent(root.transform);
                ramp.transform.localPosition = Vector3.zero;
                ramp.GetComponent<BoxCollider>().size = new Vector3(8, .5f, 30); ramp.transform.rotation = Quaternion.Euler(15, 0, 0);
                var player = new GameObject("player", typeof(CharacterController)); player.transform.SetParent(root.transform);
                player.transform.localPosition = new Vector3(0, 2, -4);
                var motor = player.GetComponent<CharacterController>(); NativePlayerMotor.Configure(motor); Physics.SyncTransforms();
                float velocity = 0;
                for (int i = 0; i < 240; i++)
                {
                    bool grounded = NativePlayerMotor.IsGrounded(motor, velocity);
                    velocity = grounded ? 0 : Mathf.Max(-10, velocity - 10 / 60f);
                    NativePlayerMotor.Move(motor, Vector3.forward * 3, ref velocity, 1f / 60, grounded);
                    if (i > 90) Assert.That(NativePlayerMotor.IsGrounded(motor, velocity), Is.True, "Slope contact frame " + i);
                }
                NativePlayerMotor.Teleport(motor, root.transform.TransformPoint(new Vector3(20, 2, 0)));
                var wall = new GameObject("wall", typeof(BoxCollider)); wall.transform.SetParent(root.transform);
                wall.transform.localPosition = new Vector3(20.7f, 3, 0); wall.GetComponent<BoxCollider>().size = new Vector3(1, 10, 10);
                Physics.SyncTransforms();
                Assert.That(NativePlayerMotor.IsGrounded(motor, 0), Is.False);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void EveryTutorialInstructionUsesItsRussianTranslation()
        {
            var root = new GameObject("localization regression");
            try
            {
                var tutorial = root.AddComponent<TutorialController>();
                tutorial.ApplyPreferences(FFOne.UI.SettingsPreferences.Defaults());
                typeof(TutorialController).GetProperty("Russian").SetValue(tutorial, true);
                var localize = typeof(TutorialController).GetMethod("LocalizeLiteral", BindingFlags.NonPublic | BindingFlags.Instance);
                foreach (var text in TutorialStages.All.Select(s => s.Instruction).Where(s => !string.IsNullOrEmpty(s)).Distinct())
                    Assert.That((string)localize.Invoke(tutorial, new object[] { text }), Is.Not.EqualTo(text), text);
                Assert.That(LocalizationCatalog.Lookup("tutorial.instruction.look_right", "ru"), Does.Contain("вправо"));
                Assert.That(LocalizationCatalog.Lookup("tutorial.instruction.look_up", "ru"), Does.Contain("вверх"));
            }
            finally { Object.DestroyImmediate(root); }
        }
    }
}
