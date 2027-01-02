using System.Linq;
using System.Reflection;
using FFOne.Content;
using FFOne.Editor;
using FFOne.Tutorial;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;

namespace FFOne.Tests
{
    // Physics queries use the default physics scene. Keep the fixture's colliders
    // in a separate additive scene so the player and other open scenes aren't owned.
    internal sealed class GroundingTestCell : System.IDisposable
    {
        readonly Scene scene;
        readonly string path;

        internal GroundingTestCell(string source = "Tools/Validation/Fixtures/AuthoredCell.unity")
        {
            var active = SceneManager.GetActiveScene();
            // Unity cannot create a second unsaved scene alongside an untitled scene.
            path = AssetDatabase.GenerateUniqueAssetPath("Assets/Tests/Editor/GroundingTestCell.unity");
            System.IO.File.Copy(source, path);
            try
            {
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                if (SceneManager.GetActiveScene() != active) SceneManager.SetActiveScene(active);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal GameObject PlacePrefab(GameObject prefab) => (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);

        internal void AddRoot(GameObject root) => SceneManager.MoveGameObjectToScene(root, scene);

        internal Transform AddTerrain(string id)
        {
            var surface = EnvironmentCellBinding.Read(id, source =>
            {
                var terrain = source.RequireTerrain(out _);
                return (terrain.terrainData, terrain.transform.position);
            });
            return AddTerrain(surface.terrainData, surface.position);
        }

        internal Transform AddTerrain(TerrainData data, Vector3 position)
        {
            var terrain = Terrain.CreateTerrainGameObject(data);
            AddRoot(terrain);
            terrain.transform.position = position;
            return terrain.transform;
        }

        internal void Present(WorldStreamer stream)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var tiles = (System.Collections.IDictionary)typeof(WorldStreamer).GetField("tiles", flags).GetValue(stream);
            var type = typeof(WorldStreamer).GetNestedType("Tile", BindingFlags.NonPublic);
            var tile = System.Activator.CreateInstance(type, true);
            type.GetField("Scene", flags).SetValue(tile, scene);
            type.GetField("Roots", flags).SetValue(tile, scene.GetRootGameObjects());
            tiles.Add(scene.name, tile);
            // These EditMode cells skip OnEnable and the streamer's LoadPipeline coroutine.
            var poisonRequest = typeof(WorldStreamer).GetField("poisonRequest", flags);
            using var poison = ContentAssets.AcquireAsync<Texture2D>(SurfaceInfection.PoisonTexture);
            Assert.IsNotNull(poison.asset);
            poisonRequest.SetValue(stream, poison);
            try { typeof(WorldStreamer).GetMethod("PrepareTerrain", flags).Invoke(stream, new[] { tile }); }
            finally { poisonRequest.SetValue(stream, null); }
            // This synchronous fixture has no player loop to resume a time-sliced scan.
            var frame = typeof(WorldStreamer).GetField("preparationFrame", flags);
            var deadline = typeof(WorldStreamer).GetField("preparationDeadline", flags);
            var previousFrame = frame.GetValue(stream);
            var previousDeadline = deadline.GetValue(stream);
            try
            {
                frame.SetValue(stream, Time.frameCount);
                deadline.SetValue(stream, double.PositiveInfinity);
                var scan = (Awaitable)typeof(WorldStreamer).GetMethod("MeasureGeometryAsync", flags)
                    .Invoke(stream, new[] { tile, System.Threading.CancellationToken.None });
                var awaiter = scan.GetAwaiter();
                Assert.IsTrue(awaiter.IsCompleted);
                awaiter.GetResult();
            }
            finally
            {
                frame.SetValue(stream, previousFrame);
                deadline.SetValue(stream, previousDeadline);
            }
            typeof(WorldStreamer).GetMethod("Present", flags).Invoke(stream, new[] { tile });
            Physics.SyncTransforms();
            Assert.AreEqual(scene, stream.PresentedScenes.Single());
            Assert.IsFalse(stream.Owns(stream.transform));
        }

        public void Dispose()
        {
            if (scene.IsValid()) EditorSceneManager.CloseScene(scene, true);
            AssetDatabase.DeleteAsset(path);
        }
    }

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
            var data = new TerrainData { heightmapResolution = 33, size = new Vector3(8, 1, 8) };
            try
            {
                var stream = root.AddComponent<WorldStreamer>();
                using var cell = new GroundingTestCell();
                data.terrainLayers = new[] { AssetDatabase.LoadAssetAtPath<TerrainLayer>(
                    "Assets/Environment/Terrain/Layers/PoisonTile_02_8x8.terrainlayer") };
                var terrain = cell.AddTerrain(data, new Vector3(-4, -2, -4));
                mesh.vertices = new[] { new Vector3(-2, 0, -2), new Vector3(-2, 0, 2), new Vector3(2, 0, 2), new Vector3(2, 0, -2) };
                mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
                var water = new GameObject("Pool").AddComponent<MeshCollider>();
                water.gameObject.layer = LayerMask.NameToLayer("Water");
                cell.AddRoot(water.gameObject);
                water.sharedMesh = mesh;
                cell.Present(stream);
                Assert.IsTrue(stream.Owns(water));
                Assert.IsTrue(stream.Owns(terrain.GetComponent<TerrainCollider>()));
                Assert.AreEqual(2, stream.ColliderCount);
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
                cell.AddRoot(walkway.gameObject);
                walkway.center = Vector3.down * .5f;
                Assert.That(Contact(), Is.EqualTo(NativePlayerMotor.Surface.Other), "A solid deck above water");
                motor.transform.localPosition = Vector3.right * .63f;
                Assert.That(Contact(), Is.EqualTo(NativePlayerMotor.Surface.Other), "Feet still supported at the edge");
                walkway.enabled = false;
                bool Infected() => NativePlayerMotor.IsPoisoned(Contact(), motor.transform.position, stream);
                Assert.That(Infected(), Is.False);
                water.gameObject.layer = LayerMask.NameToLayer("FusionMatter");
                Assert.That(Contact(), Is.EqualTo(NativePlayerMotor.Surface.FusionMatter));
                Assert.That(NativePlayerMotor.IsWater(Contact()), Is.True);
                motor.transform.localPosition = Vector3.right * 2.13f;
                Assert.That(Contact(), Is.EqualTo(NativePlayerMotor.Surface.FusionMatter), "Water supports the capsule at the bank");
                Assert.That(Infected(), Is.True);
                motor.transform.localPosition = Vector3.zero;
                terrain.position = new Vector3(-4, -.3f, -4);
                water.gameObject.layer = LayerMask.NameToLayer("Water");
                Assert.False(Infected(), "Clean water covers infected ground");
                Assert.False(stream.SurfaceAt(Vector3.zero).ExposedAt(Vector3.zero));
                water.enabled = false;
                terrain.position = new Vector3(-4, -.2f, -4);
                Assert.That(Contact(), Is.EqualTo(NativePlayerMotor.Surface.Terrain));
                walkway.enabled = true;
                motor.transform.localPosition = Vector3.zero;
                Assert.That(Contact(), Is.EqualTo(NativePlayerMotor.Surface.Other));
                Assert.That(Infected(), Is.True, "A thin prop must not suppress terrain at the feet");
                terrain.position = new Vector3(-4, -.5f, -4);
                Assert.That(Infected(), Is.False, "A bridge half a metre above terrain is safe");
                terrain.position = new Vector3(-4, .2f, -4);
                Assert.That(Infected(), Is.True, "The terrain may clip into the capsule on a slope");
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(data);
            }
        }

        [TestCase(30)]
        [TestCase(60)]
        [TestCase(120)]
        public void ForwardRunStopsOnlyAfterASecondAgainstAWallAndNeedsNewDirectionOrLook(int fps)
        {
            var root = new GameObject("Wall run");
            try
            {
                root.transform.position = Vector3.up * 1000;
                var floor = root.AddComponent<BoxCollider>();
                floor.center = Vector3.down;
                floor.size = new Vector3(8, 2, 8);
                var wall = root.AddComponent<BoxCollider>();
                wall.center = new Vector3(0, 2, 1);
                wall.size = new Vector3(8, 4, 1);
                var motor = new GameObject("runner").AddComponent<CharacterController>();
                motor.transform.SetParent(root.transform, false);
                NativePlayerMotor.Configure(motor);
                Physics.SyncTransforms();
                float vertical = 0, age = 0, dt = 1f / fps;
                var velocity = Vector3.forward * NativePlayerMotor.RunSpeed;
                var view = new Vector2(30, 10);
                var run = new NativePlayerMotor.WallRun();
                NativePlayerMotor.Step(motor, velocity, ref vertical, ref age, .1f, false, false);
                bool Step()
                {
                    var before = motor.transform.position;
                    var flags = NativePlayerMotor.Step(motor, velocity, ref vertical, ref age, dt, false, false);
                    return run.Check(true, flags, velocity * dt, motor.transform.position - before, dt, view);
                }
                for (int i = 0; i < fps / 2; i++) Assert.False(Step());
                Assert.False(run.Check(true, CollisionFlags.Sides, velocity * dt, Vector3.right * dt * 3, dt, view));
                for (int i = 1; i < fps; i++) Assert.False(Step(), "Frame " + i);
                Assert.True(Step());
                Assert.False(run.SuppressForward(0, 0, false, view));
                Assert.True(run.SuppressForward(0, 1, false, view));
                var stopped = run;
                Assert.False(run.SuppressForward(1, 1, false, view));
                Assert.False(run.SuppressForward(0, 1, false, view));
                run = stopped;
                Assert.False(run.SuppressForward(0, 0, true, view), "Simultaneous forward and back");
                Assert.False(run.SuppressForward(0, 1, false, view));
                run = stopped;
                Assert.False(run.SuppressForward(0, 1, false, view + Vector2.right));
                run = stopped;
                Assert.False(run.SuppressForward(0, 1, false, view + Vector2.up));
            }
            finally { Object.DestroyImmediate(root); }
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
        public void RetroJumpPeaksAndLandsAtTheSameHeightRegardlessOfRelease()
        {
            foreach (float delta in new[] { 1f / 120, 1f / 60, 1f / 50, 1f / 30, .1f })
            {
                float tap = JumpHeight(.05f, delta);
                float held = JumpHeight(1, delta);
                Assert.That(tap, Is.EqualTo(1.66f).Within(.06f), "Tap apex at " + delta);
                Assert.That(held, Is.EqualTo(tap).Within(.01f), "Held apex at " + delta);
            }
            Assert.That(JumpHeight(.1f, .1f), Is.EqualTo(1.66f).Within(.06f), "One full frame held at 10 Hz");
        }

        [Test]
        public void RetroJumpUsesUnscaledLaunchAndConstantGravityThroughTheApex()
        {
            Assert.That(NativePlayerMotor.JumpSpeed, Is.EqualTo(5.68f));
            Assert.That(NativePlayerMotor.AdvanceJump(4, .02f), Is.EqualTo(3.8f).Within(.0001f));
            Assert.That(NativePlayerMotor.AdvanceJump(.6f, .05f), Is.EqualTo(.1f).Within(.0001f));
            Assert.That(NativePlayerMotor.AdvanceJump(.1f, .02f), Is.EqualTo(-.1f).Within(.0001f));
            Assert.That(NativePlayerMotor.AdvanceJump(-9.9f, .02f), Is.EqualTo(-10));
            Assert.That(UI.GameplayUiController.AdminJumpHeight(568), Is.EqualTo(1.66f).Within(.01f));
        }

        [Test]
        public void OnlyAnExpiredPadImpulseBrakesOnRelease()
        {
            const float dt = 1f / 60;
            float first = World.WorldJumpPad.Advance(8, 2.5f, false, dt);
            float second = World.WorldJumpPad.Advance(first, 2.5f + dt, false, dt);
            Assert.That(first, Is.InRange(3f, 4f));
            Assert.That(second, Is.InRange(1f, 2f));
            Assert.That(World.WorldJumpPad.Advance(8, 2.5f, false, 0), Is.EqualTo(8));
        }

        [TestCase(30)]
        [TestCase(60)]
        [TestCase(120)]
        public void DescendingFromAPadAlwaysUsesNormalGravityAndTerminalSpeed(int fps)
        {
            float velocity = 0, dt = 1f / fps;
            for (int i = 0; i < 2 * fps; i++)
            {
                float next = NativePlayerMotor.AdvanceJump(velocity, dt);
                Assert.That(WorldJumpPad.Advance(velocity, 3 + i * dt, true, dt), Is.EqualTo(next));
                Assert.That(WorldJumpPad.Advance(velocity, 3 + i * dt, false, dt), Is.EqualTo(next));
                velocity = next;
            }
            Assert.That(velocity, Is.EqualTo(-NativePlayerMotor.Gravity));
        }

        [Test]
        public void WalkUsesStickMagnitudeAndFreeFacingPreservesWorldDirection()
        {
            Assert.That(NativePlayerMotor.Gait(0, 0, true).walking, Is.False);
            Assert.That(NativePlayerMotor.Gait(0, 1, true).walking, Is.True);
            Assert.That(NativePlayerMotor.Gait(.3f, .4f, false).walking, Is.True);
            Assert.That(NativePlayerMotor.Gait(.5f, .5f, false).walking, Is.True);
            Assert.That(NativePlayerMotor.Gait(.6f, .6f, false).walking, Is.False);
            foreach (var axes in new[] { Vector2.left, Vector2.down, Vector2.right, new Vector2(.35f, -.75f) })
            {
                float side = axes.x, forward = axes.y;
                float heading = NativePlayerMotor.FaceMovement(37, ref side, ref forward);
                var expected = Quaternion.Euler(0, 37, 0) * new Vector3(axes.x, 0, axes.y).normalized;
                Assert.That(Vector3.Distance(Quaternion.Euler(0, heading, 0) * Vector3.forward, expected), Is.LessThan(.0001f));
                Assert.That(new Vector2(side, forward), Is.EqualTo(Vector2.up));
            }
        }

        [Test]
        public void StickGaitUsesPhysicalTravelWithTheRadialDeadZone()
        {
            var map = GameplayInput.Map;
            bool enabled = map.enabled;
            var pad = InputSystem.AddDevice<Gamepad>();
            try
            {
                map.Enable();
                void Move(Vector2 position)
                {
                    InputSystem.QueueStateEvent(pad, new GamepadState { leftStick = position });
                    InputSystem.Update();
                }
                Move(Vector2.zero);
                Move(Vector2.up * .01f);
                Assert.That(GameplayInput.Movement().forward, Is.Zero);
                foreach (float amount in new[] { .5f, .7f, .8f, .81f, 1f })
                {
                    Move(Vector2.up * amount);
                    var move = GameplayInput.Movement();
                    Assert.True(move.stick);
                    var gait = NativePlayerMotor.Gait(move.side, move.forward, false);
                    Assert.That(gait.walking, Is.EqualTo(amount <= .8f));
                    Assert.That(gait.walkScale, Is.EqualTo(1));
                    if (amount <= .7f) Assert.Zero(gait.runBlend);
                }
            }
            finally
            {
                if (!enabled) map.Disable();
                InputSystem.RemoveDevice(pad);
            }
        }

        [Test]
        public void StickRampsContinuouslyFromWalkToRunAndAltKeepsKeyboardAtWalkSpeed()
        {
            float Speed(float side, float forward, bool alt = false)
            {
                var gait = NativePlayerMotor.Gait(side, forward, alt);
                return NativePlayerMotor.GroundSpeed(forward, gait.runBlend) * gait.walkScale;
            }
            Assert.That(Speed(0, .25f), Is.EqualTo(.85f).Within(.0001f));
            Assert.True(NativePlayerMotor.Gait(0, .8f, false).walking);
            Assert.False(NativePlayerMotor.Gait(0, .801f, false).walking);
            Assert.That(Speed(0, .5f), Is.EqualTo(NativePlayerMotor.WalkSpeed));
            Assert.That(Speed(0, .7f), Is.EqualTo(NativePlayerMotor.WalkSpeed));
            Assert.That(Speed(0, .8f), Is.EqualTo(NativePlayerMotor.WalkRunCrossover(1)));
            Assert.That(Speed(.36f, .48f), Is.EqualTo(Speed(0, .6f)).Within(.0001f));
            Assert.That(Speed(0, .6f), Is.EqualTo(1.7f).Within(.0001f));
            Assert.That(Speed(0, -.6f), Is.EqualTo(1.7f).Within(.0001f));
            Assert.That(Speed(0, -1), Is.EqualTo(4));
            Assert.That(Speed(0, 1), Is.EqualTo(NativePlayerMotor.RunSpeed));
            Assert.That(Speed(1, 1, true), Is.EqualTo(NativePlayerMotor.WalkSpeed));
            Assert.That(Speed(0, -1, true), Is.EqualTo(NativePlayerMotor.WalkSpeed));
            float previous = Speed(0, 0);
            for (int i = 1; i <= 100; i++)
            {
                float speed = Speed(0, i / 100f);
                Assert.That(speed - previous, Is.InRange(0f, .25f));
                previous = speed;
            }
        }

        [Test]
        public void MotionSettingsConvertCentimetresToMetresAndClampImportedValues()
        {
            var options = new Newtonsoft.Json.Linq.JObject();
            Assert.That(NativePlayerMotor.ConfiguredWalkSpeed(options), Is.EqualTo(1.7f).Within(.0001f));
            Assert.That(NativePlayerMotor.ConfiguredUphillPenalty(options), Is.EqualTo(7.2f).Within(.0001f));
            Assert.That(NativePlayerMotor.ConfiguredRollbackAcceleration(options), Is.EqualTo(5f));
            options["movement"] = new Newtonsoft.Json.Linq.JObject
            {
                ["walk_speed"] = 150, ["uphill_penalty"] = 960, ["rollback_acceleration"] = 340
            };
            float speed = NativePlayerMotor.ConfiguredWalkSpeed(options);
            Assert.That(NativePlayerMotor.GroundSpeed(1, 0, speed), Is.EqualTo(1.5f));
            Assert.That(NativePlayerMotor.GroundSpeed(1, .5f, speed), Is.EqualTo(4.75f));
            Assert.That(NativePlayerMotor.GroundSpeed(1, 1, speed), Is.EqualTo(8f));
            Assert.That(NativePlayerMotor.ConfiguredUphillPenalty(options), Is.EqualTo(9.6f).Within(.0001f));
            Assert.That(NativePlayerMotor.ConfiguredRollbackAcceleration(options), Is.EqualTo(3.4f).Within(.0001f));
            options["movement"]["walk_speed"] = -1;
            options["movement"]["uphill_penalty"] = -40;
            options["movement"]["rollback_acceleration"] = 2500;
            Assert.That(NativePlayerMotor.ConfiguredWalkSpeed(options), Is.EqualTo(1f));
            Assert.That(NativePlayerMotor.ConfiguredUphillPenalty(options), Is.Zero);
            Assert.That(NativePlayerMotor.ConfiguredRollbackAcceleration(options), Is.EqualTo(20f));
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
                NativePlayerMotor.Step(motor, Vector3.zero, ref vertical, ref age, 1f / 60, false, false);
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
                float velocity = NativePlayerMotor.JumpSpeed, peak = 0, age = 0;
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

        [Test]
        public void FootPlacementReceivesOnlyAppliedSlopeSpeedChanges()
        {
            var root = new GameObject("Walking speed on a ramp");
            root.transform.position = Vector3.one * 10000;
            try
            {
                var motor = OnRamp(root.transform, 20);
                var world = root.AddComponent<NetworkWorldController>();
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(NetworkWorldController).GetField("motor", flags).SetValue(world, motor);
                var movement = typeof(NetworkWorldController).GetMethod("HorizontalMovement", flags);
                var profiles = new MotionProfiles();
                world.ApplyMotionProfiles(profiles);
                var profile = profiles.For(0);

                void Check(float side, float forward, float scale, bool grounded = true)
                {
                    object[] args = { side, forward, .016f, false, grounded, 0f, false };
                    var velocity = (Vector3)movement.Invoke(world, args);
                    Assert.AreEqual(scale != 1, args[3]);
                    Assert.That(velocity.magnitude, Is.EqualTo(world.WalkSpeed * scale).Within(.002f));
                }

                Check(0, 1, 1);
                profile.Set(MotionField.WalkUphill, 45);
                profile.Set(MotionField.WalkDownhill, 22.5f);
                Check(0, -1, .8f);
                Check(0, 1, 1.1f);
                Check(1, 0, 1);
                Check(0, -1, 1, grounded: false);
                profile.Set(MotionField.WalkUphillAngle, 25);
                profile.Set(MotionField.WalkDownhill, 0);
                Check(0, -1, 1);
                Check(0, 1, 1);
            }
            finally { Object.DestroyImmediate(root); }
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
                var localize = typeof(TutorialController).GetMethod("Localized", BindingFlags.NonPublic | BindingFlags.Instance);
                foreach (var key in TutorialStages.All.Select(s => s.InstructionKey).Where(s => !string.IsNullOrEmpty(s)).Distinct())
                {
                    string english = LocalizationCatalog.Lookup(key, "en");
                    string russian = (string)localize.Invoke(tutorial, new object[] { key });
                    Assert.That(english, Is.Not.EqualTo(key), key);
                    Assert.That(russian, Is.Not.EqualTo(english).And.Not.EqualTo(key), key);
                    Assert.That(LocalizedText.Source(russian)?.Key, Is.EqualTo(key));
                }
                Assert.That(LocalizationCatalog.Lookup("tutorial.instruction.look_right", "ru"), Does.Contain("вправо"));
                Assert.That(LocalizationCatalog.Lookup("tutorial.instruction.look_up", "ru"), Does.Contain("вверх"));
            }
            finally { Object.DestroyImmediate(root); }
        }
    }
}
