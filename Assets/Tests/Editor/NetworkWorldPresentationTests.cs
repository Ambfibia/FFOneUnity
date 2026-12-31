using ContentPaths = FFOne.Content.ContentPaths;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using FFOne.Creation;
using FFOne.Network;
using FFOne.Tutorial;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace FFOne.Tests
{
    public sealed class NetworkWorldPresentationTests
    {
        GameObject owner, previousCamera, light;
        RenderTexture target;

        [UnityTest]
        public IEnumerator TutorialDexterKeepsHisOwnNanoAcrossCostumesAndSkip()
        {
            yield return new EnterPlayMode();
            yield return ExerciseTutorialLair();
        }

        IEnumerator ExerciseTutorialLair()
        {
            var scenario = SceneManager.CreateScene("Tutorial lair");
            Assert.True(SceneManager.SetActiveScene(scenario));
            var initialization = Content.ContentAssets.InitializeAsync();
            while (!initialization.IsCompleted) yield return null;
            initialization.GetAwaiter().GetResult();
            owner = new GameObject("Tutorial lair test");
            var tutorial = owner.AddComponent<TutorialController>();
            tutorial.enabled = false;
            var cameraRoot = new GameObject("Tutorial camera");
            cameraRoot.transform.SetParent(owner.transform, false);
            var camera = cameraRoot.AddComponent<Camera>();
            target = new RenderTexture(1280, 720, 24);
            target.Create();
            camera.targetTexture = target;
            camera.fieldOfView = 42;
            var world = new GameObject("Tutorial world");
            world.transform.SetParent(owner.transform, false);
            var tiles = new GameObject("Tutorial streamer");
            tiles.transform.SetParent(world.transform, false);
            tiles.SetActive(false);
            var stream = tiles.AddComponent<WorldStreamer>();
            TutorialController.SelectTutorialScenes(stream);
            stream.View = camera;
            stream.Anchor = TutorialController.ToWorld(596.12f, -133, 985.67f);
            var focus = TutorialController.ToWorld(587, -132.19f, 984);
            camera.transform.position = focus + TutorialScenery.Rotation * new Vector3(4.3f, .55f, .8f);
            camera.transform.LookAt(focus);
            var projection = cameraRoot.AddComponent<WorldCameraProjection>();
            projection.Configure(stream, true);
            tiles.SetActive(true);
            float deadline = Time.realtimeSinceStartup + 120;
            while (!stream.IsReady)
            {
                Assert.That(stream.LastError, Is.Null.Or.Empty);
                Assert.Less(Time.realtimeSinceStartup, deadline);
                yield return null;
            }
            Assert.That(stream.TilePresented("map_11_00"), Is.True);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var content = Content.ContentAssets.Load<TutorialContent>("Tutorial/Content");
            var type = typeof(TutorialController);
            type.GetField("worldRoot", flags).SetValue(tutorial, world);
            type.GetField("content", flags).SetValue(tutorial, content);
            type.GetProperty(nameof(tutorial.ViewCamera)).SetValue(tutorial, camera);
            type.GetField("sound", flags).SetValue(tutorial, Content.GameAudio.AddSource(cameraRoot));
            var actor = tutorial.SpawnActor(3000, 2673, TutorialController.ToWorld(587, -134.24f, 984), WorldCoordinates.FromServerHeading(262));
            Assert.That(Mathf.Abs(Mathf.DeltaAngle(actor.transform.eulerAngles.y, 262)), Is.LessThan(.1f));
            yield return CheckResident(actor);
            SaveFrame("tutorial-dexter");
            Assert.IsNull(tutorial.NanoTransform);

            var prefab = content.Cinematics.Single(s => s.Scene == TutorialScene.InfectionB);
            var stage = Object.Instantiate(prefab, TutorialController.ToWorld(prefab.transform.position),
                TutorialScenery.Rotation * prefab.transform.rotation, owner.transform);
            var costume = stage.Cast.Single(m => m.NpcType == 2902);
            tutorial.PrepareCast(costume);
            costume.Mark.gameObject.SetActive(true);
            tutorial.UpdateCast(costume);
            yield return CheckResident(costume.Mark.gameObject);
            costume.Mark.gameObject.SetActive(false);
            yield return null;
            Assert.That(owner.GetComponentsInChildren<WorldNanoCompanion>(), Is.Empty);
            costume.ExitPose = new Pose(costume.SkipMark.position, costume.SkipMark.rotation);
            tutorial.ReleaseCast(costume, true, true);
            Object.Destroy(stage.gameObject);
            yield return CheckResident(tutorial.Actor(3000));
            Assert.That(owner.GetComponentsInChildren<WorldNanoCompanion>().Length, Is.EqualTo(1));
            tutorial.RemoveActor(3000);
            yield return null;
            Assert.That(owner.GetComponentsInChildren<WorldNanoCompanion>(), Is.Empty);

            // Look back at the large Fusion growth beside the entrance.
            camera.transform.position = stream.Anchor + TutorialScenery.Rotation * new Vector3(-2, 1.65f, -1.5f);
            var spore = TutorialController.ToWorld(604, -129.75f, 988.4f);
            camera.transform.LookAt(spore);
            yield return new WaitForSecondsRealtime(.5f);
            if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
                yield return CheckSporeLight(stream, camera, spore);

            var boss = tutorial.SpawnActor(3001, 2678, TutorialController.ToWorld(587, -134.24f, 984),
                WorldCoordinates.FromServerHeading(262));
            camera.transform.position = focus + TutorialScenery.Rotation * new Vector3(4.3f, .55f, .8f);
            camera.transform.LookAt(focus);
            yield return new WaitForSecondsRealtime(.5f);
            var lamp = boss.GetComponentInChildren<WorldLightRange>().GetComponent<Light>();
            Assert.True(lamp.isActiveAndEnabled);
            Assert.That(lamp.color.g, Is.GreaterThan(lamp.color.r));
            Assert.That(lamp.color.r, Is.GreaterThan(lamp.color.b));
            var binding = content.Actors.Single(a => a.NpcType == 2678).Textures.Single();
            var body = boss.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Single(renderer => renderer.sharedMaterial.name == binding.Material);
            var block = new MaterialPropertyBlock();
            body.GetPropertyBlock(block, 0);
            Assert.AreEqual(binding.Texture, block.GetTexture("_MainTex"));
            Assert.AreEqual(1, block.GetFloat("_FusionBoss"));
            SaveFrame("tutorial-fusion-buttercup");

            stream.Anchor = TutorialController.ToWorld(907.65f, 10.43f, 715.58f);
            yield return null;
            yield return null;
            Assert.That(projection.Darkness, Is.Zero);
            Assert.False(lamp.enabled);
            camera.targetTexture = null;
            tutorial.Stop();

            IEnumerator CheckResident(GameObject dexter)
            {
                var nano = dexter.GetComponent<WorldNanoCompanion>();
                Assert.That(nano, Is.Not.Null);
                float until = Time.realtimeSinceStartup + 30;
                while (!nano.Model)
                {
                    Assert.Less(Time.realtimeSinceStartup, until);
                    yield return null;
                }
                yield return null;
                Assert.That(nano.NanoId, Is.EqualTo(22));
                Assert.That(nano.Model.transform.IsChildOf(dexter.transform), Is.True);
                var authoredScale = nano.Model.transform.localScale;
                nano.SetSummonedScale(.5f);
                Assert.AreEqual(authoredScale, nano.Model.transform.localScale);
                var lamp = nano.Model.GetComponentInChildren<Light>();
                Assert.True(lamp && lamp.isActiveAndEnabled);
                Assert.AreEqual(WorldNanoCompanion.NanoLightColor(0), lamp.color);
                Assert.Less(Vector3.Distance(lamp.transform.position, dexter.transform.position), lamp.range);
            }
        }

        IEnumerator CheckSporeLight(WorldStreamer stream, Camera camera, Vector3 spore)
        {
            var lamps = stream.PresentedScenes.SelectMany(scene => scene.GetRootGameObjects())
                .SelectMany(root => root.GetComponentsInChildren<WorldLightRange>())
                .Select(range => range.GetComponent<Light>()).ToArray();
            Assert.IsNotEmpty(lamps);
            Assert.True(lamps.All(lamp => lamp.color.g > lamp.color.r && lamp.color.r > lamp.color.b));
            var nearest = lamps.OrderBy(lamp => (lamp.transform.position - spore).sqrMagnitude).First();
            var shell = nearest.GetComponentInParent<Renderer>();
            // Read the light on the next frame, after LateUpdate has sampled
            // the shell. The four authored clips have different pulse shapes.
            float dim = 0, bright = 0;
            bool off = false;
            float deadline = Time.realtimeSinceStartup + 12;
            while (Time.realtimeSinceStartup < deadline && (dim == 0 || bright == 0 || !off))
            {
                float glow = shell.sharedMaterial.GetVector("_Emission").x;
                yield return null;
                if (!off && glow <= .05f && !nearest.enabled)
                {
                    off = true;
                    Assert.AreEqual(LightShadows.None, nearest.shadows);
                    Assert.IsTrue(shell.enabled);
                    SaveFrame("tutorial-spores-off");
                }
                if (glow < .15f && dim == 0 && nearest.enabled)
                {
                    dim = nearest.intensity;
                    SaveFrame("tutorial-spores-dim");
                }
                if (glow > .85f && dim > 0 && bright == 0)
                {
                    bright = nearest.intensity;
                    SaveFrame("tutorial-spores-bright");
                }
            }
            Assert.True(off, "The pulse must reach a dark phase without disabling the spore mesh.");
            Assert.That(dim, Is.Positive);
            Assert.That(bright, Is.GreaterThan(dim * 2));
            while (nearest.intensity < bright * .8f && Time.realtimeSinceStartup < deadline) yield return null;
            var active = lamps.Where(lamp => lamp.isActiveAndEnabled).ToArray();
            var closest = active.OrderByDescending(lamp => Vector3.Distance(lamp.transform.position, stream.Anchor) < lamp.range)
                .ThenBy(lamp => (lamp.transform.position - stream.Anchor).sqrMagnitude).First();
            Assert.AreEqual(LightShadows.Soft, closest.shadows);
            Assert.That(active.Count(lamp => lamp.shadows != LightShadows.None), Is.EqualTo(1));
            camera.Render();
            var lit = SaveFrame("tutorial-spores", true);
            foreach (var lamp in active) lamp.enabled = false;
            camera.Render();
            var dark = SaveFrame("tutorial-spores-unlit", true);
            foreach (var lamp in active) lamp.enabled = true;
            // The floor beneath the stalk must also brighten, independently of
            // the cap's emissive texture, which is present in both frames.
            int brighter = 0;
            for (int i = 0; i < target.width * target.height / 3; i++)
                if (lit[i].g > dark[i].g + 10 && lit[i].g > lit[i].b) brighter++;
            Assert.That(brighter, Is.GreaterThan(1000));
        }

        [UnityTest]
        public IEnumerator CaveCompanionsLightThePlayerAndConversationKeepsTheWeaponHolstered()
        {
            yield return new EnterPlayMode();
            yield return ExerciseCave();
        }

        IEnumerator ExerciseCave()
        {
            var scenario = SceneManager.CreateScene("Cave presentation");
            Assert.True(SceneManager.SetActiveScene(scenario));
            var initialization = Content.ContentAssets.InitializeAsync();
            while (!initialization.IsCompleted) yield return null;
            initialization.GetAwaiter().GetResult();
            var catalog = new CreationCatalog();
            int Item(string category) => (int)catalog.Choices(category, 1)[0]["value"];
            var character = CreationCatalog.Preview(new CharacterCreation {
                Style = new CharacterStyle { Gender = 1, FaceStyle = Item("face"), HairStyle = Item("hair") },
                UpperBodyId = Item("shirt"), LowerBodyId = Item("pants"), FootId = Item("shoes")
            });
            character.Equipment[0] = new EquipmentItem { ItemType = 0, ItemId = 328, Option = 1 };
            var entry = new WorldEntry();
            void Set(string name, int value) => typeof(WorldEntry).GetProperty(name).SetValue(entry, value);
            // Spring Chicken Cave, warp 272.
            Set("MapNumber", 130); Set("X", 749808); Set("Y", 653852); Set("Z", -7500); Set("Angle", 35);
            owner = new GameObject("Cave world");
            var world = owner.AddComponent<NetworkWorldController>();
            var sceneWorld = new GameObject("World");
            sceneWorld.SetActive(false);
            sceneWorld.transform.SetParent(owner.transform, false);
            world.Begin(character, entry, sceneWorld.AddComponent<WorldStreamer>());
            target = new RenderTexture(1280, 720, 24);
            target.Create();
            world.View.targetTexture = target;
            float deadline = Time.realtimeSinceStartup + 120;
            while (!world.IsReady)
            {
                Assert.That(world.LastError, Is.Null.Or.Empty);
                Assert.Less(Time.realtimeSinceStartup, deadline);
                yield return null;
            }
            world.MovementEnabled = true;
            var avatar = world.Player.GetComponent<Content.NativeAvatarPreview>();
            world.ConversationNpcId = 1;
            yield return null;
            Assert.False(avatar.WeaponHolstered);
            world.Preferences["display"]["hide_idle_weapon"] = true;
            yield return null;
            Assert.True(avatar.WeaponHolstered);
            world.PlayAttack();
            Assert.True(avatar.WeaponHolstered);
            world.ConversationNpcId = null;
            yield return null;
            Assert.True(avatar.WeaponHolstered);
            world.PlayAttack();
            Assert.False(avatar.WeaponHolstered);
            world.ConversationNpcId = 1;
            yield return null;
            Assert.True(avatar.WeaponHolstered);
            world.ConversationNpcId = null;
            Assert.That(world.View.GetComponent<WorldCameraProjection>().Darkness, Is.EqualTo(1));
            yield return new WaitForSecondsRealtime(1.6f);
            SaveFrame("cave");
            world.StartReplication(entry);
            var nano = world.LocalNano;
            foreach (var (id, style) in new[] { (2, 0), (1, 1), (3, 2) })
            {
                nano.SetNano(id);
                deadline = Time.realtimeSinceStartup + 30;
                while (!nano.Model)
                {
                    Assert.Less(Time.realtimeSinceStartup, deadline);
                    yield return null;
                }
                yield return new WaitForSecondsRealtime(1.6f);
                var lamp = nano.Model.GetComponentInChildren<Light>();
                Assert.That(lamp && lamp.enabled, Is.True);
                Assert.That(lamp.color, Is.EqualTo(WorldNanoCompanion.NanoLightColor(style)));
                Assert.That(lamp.shadows, Is.EqualTo(LightShadows.Soft));
                SaveFrame("cave-nano-" + id);
                if (id == 2 && SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
                    CheckPlayerShadow(world.View, world.Player, nano.Model.transform);
                if (id == 2)
                {
                    var model = nano.Model;
                    var fullSize = model.transform.localScale;
                    foreach (int percent in new[] { 50, 75, 100 })
                    {
                        world.Preferences["display"]["nano_scale"] = percent;
                        world.ApplyGraphics();
                        // Reapplying unrelated options must not compound the scale.
                        world.ApplyGraphics();
                        yield return null;
                        Assert.AreSame(model, nano.Model);
                        Assert.AreEqual(fullSize * (percent / 100f), model.transform.localScale);
                        Assert.IsTrue(lamp.isActiveAndEnabled);
                        if (percent == 50) SaveFrame("cave-nano-2-half");
                    }
                }
                nano.SetNano(0);
                Assert.False(lamp.isActiveAndEnabled);
            }
            world.View.targetTexture = null;
            world.Stop();
        }

        void CheckPlayerShadow(Camera camera, Transform player, Transform nano)
        {
            // Hold the view, pose and light fixed. Only the player's casters
            // change between these renders. Sample the floor beyond the feet.
            var origin = player.position;
            var pose = new Pose(camera.transform.position, camera.transform.rotation);
            var previous = nano.position;
            var casters = player.GetComponentsInChildren<Renderer>()
                .Where(r => r.enabled && r.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.Off)
                .Select(r => (renderer: r, mode: r.shadowCastingMode)).ToArray();
            Assert.IsNotEmpty(casters);
            try
            {
                camera.transform.position = origin + new Vector3(0, 3.75f, -3.4f);
                camera.transform.LookAt(origin + Vector3.up * .5f);
                nano.position = origin + new Vector3(1, 1.4f, 0);
                camera.Render();
                var shadow = SaveFrame("cave-player-shadow", true);
                foreach (var caster in casters)
                    caster.renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                camera.Render();
                var exposed = SaveFrame("cave-without-player-shadow", true);
                int darker = 0;
                for (int y = 0; y < target.height; y++)
                for (int x = 0; x < target.width / 2 - 85; x++)
                {
                    int i = y * target.width + x;
                    if (exposed[i].b > shadow[i].b + 10) darker++;
                }
                Assert.That(darker, Is.GreaterThan(500), "The player's shadow should reach the ground opposite the Nano.");
            }
            finally
            {
                foreach (var caster in casters) caster.renderer.shadowCastingMode = caster.mode;
                nano.position = previous;
                camera.transform.SetPositionAndRotation(pose.position, pose.rotation);
            }
        }

        Color32[] SaveFrame(string name, bool readPixels = false)
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) return null;
            var previous = RenderTexture.active;
            var picture = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            try
            {
                RenderTexture.active = target;
                picture.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                picture.Apply();
                Directory.CreateDirectory(ContentPaths.FilePath("Logs/MigrationPreview"));
                File.WriteAllBytes(ContentPaths.FilePath("Logs/MigrationPreview/" + name + ".png"), picture.EncodeToPNG());
                return readPixels ? picture.GetPixels32() : null;
            }
            finally { RenderTexture.active = previous; Object.Destroy(picture); }
        }

        [Test]
        public void CastBufferGrowsAndIgnoresOldHitsAfterShorterQuery()
        {
            var owner = new GameObject("Cast buffer test");
            try
            {
                const int layer = 30;
                var origin = new Vector3(-10000, 8000, -10000);
                for (int i = 1; i <= 40; i++)
                {
                    var go = new GameObject("Target");
                    go.layer = layer;
                    go.transform.SetParent(owner.transform);
                    go.transform.position = origin + Vector3.forward * i * 2;
                    go.AddComponent<BoxCollider>();
                }
                Physics.SyncTransforms();
                var hits = new WorldCastBuffer();
                var ray = new Ray(origin, Vector3.forward);
                var ordered = hits.Ray(ray, 90, QueryTriggerInteraction.Collide, sorted: true);
                Assert.AreEqual(40, ordered.Length);
                for (int i = 1; i < ordered.Length; i++) Assert.Less(ordered[i - 1].distance, ordered[i].distance);
                Assert.AreEqual(2, hits.Ray(ray, 5, QueryTriggerInteraction.Collide).Length);
                Assert.AreEqual(40, new WorldCastBuffer().Sphere(origin, .1f, Vector3.forward, 90).Length);
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [UnityTest]
        public IEnumerator VehicleImpactsUseTheMovingPlayerCapsuleEvenWhenCoasting()
        {
            yield return new EnterPlayMode();
            // Create the captured catalog and dismount callback after the domain reload.
            yield return ExerciseVehicleImpacts();
        }

        IEnumerator ExerciseVehicleImpacts()
        {
            var scenario = SceneManager.CreateScene("Vehicle impacts");
            Assert.True(SceneManager.SetActiveScene(scenario));
            var initialization = Content.ContentAssets.InitializeAsync();
            while (!initialization.IsCompleted) yield return null;
            initialization.GetAwaiter().GetResult();
            var catalog = new CreationCatalog();
            int Item(string category) => (int)catalog.Choices(category, 1)[0]["value"];
            var character = CreationCatalog.Preview(new CharacterCreation {
                Style = new CharacterStyle { Gender = 1, FaceStyle = Item("face"), HairStyle = Item("hair") },
                UpperBodyId = Item("shirt"), LowerBodyId = Item("pants"), FootId = Item("shoes")
            });
            var entry = new WorldEntry();
            void Set(string name, int value) => typeof(WorldEntry).GetProperty(name).SetValue(entry, value);
            // A flat test course clear of the streamed terrain, facing +Z.
            Set("X", 632032); Set("Y", 187177); Set("Z", 30000); Set("Angle", -180);
            owner = new GameObject("Vehicle world");
            var world = owner.AddComponent<NetworkWorldController>();
            var tiles = new GameObject("World");
            tiles.SetActive(false);
            tiles.transform.SetParent(owner.transform, false);
            world.Begin(character, entry, tiles.AddComponent<WorldStreamer>());
            float deadline = Time.realtimeSinceStartup + 120;
            while (!world.IsReady)
            {
                Assert.That(world.LastError, Is.Null.Or.Empty);
                Assert.Less(Time.realtimeSinceStartup, deadline);
                yield return null;
            }
            var floor = owner.AddComponent<BoxCollider>();
            floor.center = world.Player.position + Vector3.down;
            floor.size = new Vector3(12, 2, 12);
            var wall = owner.AddComponent<BoxCollider>();
            wall.center = world.Player.position + new Vector3(0, 2, 3.5f);
            wall.size = new Vector3(12, 4, 1);
            Physics.SyncTransforms();
            var profiles = new MotionProfiles();
            world.ApplyMotionProfiles(profiles);
            world.VehicleDismountRequested += () => world.SetPersonalVehicle(0);
            foreach (VehicleCollisionReaction mode in System.Enum.GetValues(typeof(VehicleCollisionReaction)))
            {
                profiles.For(1).Set(MotionField.CollisionReaction, (int)mode);
                world.SetPersonalVehicle(0);
                world.SetServerPosition(entry.X, entry.Y, entry.Z);
                world.SetPersonalVehicle(1);
                float origin = world.Player.position.z;
                Vector3 speed = default;
                for (int frame = 0; frame < 60; frame++)
                {
                    float pedal = world.Player.position.z - origin < 2 ? 1 : 0;
                    speed = world.AcceptVehicleMotorStep(0, pedal, 1f / 60);
                    if (speed.z <= 0) break;
                }
                Assert.That(world.Player.position.z - origin, Is.InRange(2.6f, 2.8f), mode.ToString());
                Assert.AreEqual(mode != VehicleCollisionReaction.Dismount, world.PersonalVehicleMounted);
                if (mode is VehicleCollisionReaction.Reflect or VehicleCollisionReaction.ReflectAndTurn)
                {
                    Assert.Less(speed.z, -1);
                    Assert.That(world.Player.forward.z, Is.EqualTo(mode == VehicleCollisionReaction.Reflect ? 1 : -1).Within(.001f));
                    Assert.Less(world.AcceptVehicleMotorStep(0, 0, 1f / 60).z, -1);
                }
                else Assert.AreEqual(Vector3.zero, speed);
            }
            world.Stop();
        }

        [UnityTest]
        public IEnumerator DetachedCameraObservesLiveAndFrozenTrafficOnRoute70()
        {
            yield return new EnterPlayMode();
            yield return ExerciseTrafficCamera();
        }

        IEnumerator ExerciseTrafficCamera()
        {
            Assert.True(SceneManager.SetActiveScene(SceneManager.CreateScene("Traffic camera")));
            var initialization = Content.ContentAssets.InitializeAsync();
            while (!initialization.IsCompleted) yield return null;
            initialization.GetAwaiter().GetResult();
            var catalog = new CreationCatalog();
            int Item(string category) => (int)catalog.Choices(category, 1)[0]["value"];
            var character = CreationCatalog.Preview(new CharacterCreation {
                Style = new CharacterStyle { Gender = 1, FaceStyle = Item("face"), HairStyle = Item("hair"), EyeColor = 1 },
                UpperBodyId = Item("shirt"), LowerBodyId = Item("pants"), FootId = Item("shoes")
            });
            var entry = new WorldEntry { PlayerId = 7, X = 334630, Y = 332950, Z = -5715, Angle = -180, UserLevel = 30 };
            owner = new GameObject("Traffic camera test");
            var world = owner.AddComponent<NetworkWorldController>();
            var tiles = new GameObject("World");
            tiles.SetActive(false);
            tiles.transform.SetParent(owner.transform, false);
            world.ConfigureCamera(new UI.SettingsPreferences(), entry.UserLevel);
            world.Begin(character, entry, tiles.AddComponent<WorldStreamer>());
            world.InputBlocked = true;
            world.StartReplication(entry);
            world.Replicas.Receive(new ProtocolFrame(ProtocolWorld.NpcEnter,
                ProtocolTravel.Words(3034, 2921, 1, 0, 334990, 333162, -5524, 0, 0)));
            var car = world.Replicas.FindNpc(3034);
            float deadline = Time.realtimeSinceStartup + 120;
            while (!world.IsReady || car.LoadingModel)
            {
                Assert.That(world.LastError, Is.Null.Or.Empty);
                Assert.Less(Time.realtimeSinceStartup, deadline);
                yield return null;
            }
            Assert.IsEmpty(world.Replicas.ContentFailures);
            world.MovementEnabled = true;
            target = new RenderTexture(1280, 720, 24);
            target.Create();
            world.View.targetTexture = target;
            var eye = world.View.transform;
            Assert.True(world.TryEnterDetachedCamera(false));
            var road = WorldCoordinates.FromServer(334990, 332962, -5723);
            eye.position = road + new Vector3(5, 2, -6);
            eye.LookAt(road + new Vector3(-1, 1, 0));
            var shot = eye.position;
            var before = world.Player.position;
            typeof(NetworkWorldController).GetField("autoRun", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(world, true);
            void Move(int y) => world.Replicas.Receive(new ProtocolFrame(ProtocolWorld.NpcMove,
                ProtocolTravel.Words(3034, 334990, y, -5524, 800, 0)));
            Move(332962);
            do
            {
                yield return null;
                Assert.Less(Time.realtimeSinceStartup, deadline);
                Assert.That(car.transform.position.y, Is.EqualTo(road.y).Within(.1f));
            } while (car.HasPath);
            Assert.That(world.Player.position.z, Is.GreaterThan(before.z));
            Assert.AreEqual(shot, eye.position);
            SaveFrame("free-camera-route70");
            world.ExitDetachedCamera();
            Assert.True(world.TryEnterDetachedCamera(true));
            before = world.Player.position;
            var parked = car.transform.position;
            Move(332662);
            NetworkWorldController.FlyCamera(eye, new Vector2(6, -4), Vector3.left, true, .05f);
            yield return null;
            yield return null;
            Assert.AreNotEqual(shot, eye.position);
            Assert.AreEqual(before, world.Player.position);
            Assert.AreEqual(parked, car.transform.position);
            SaveFrame("photo-camera-route70");
            world.ExitDetachedCamera();
            Assert.That(car.transform.position.z, Is.EqualTo(3326.62f).Within(.01f));
            Assert.That(car.transform.position.y, Is.EqualTo(road.y).Within(.1f));
            world.View.targetTexture = null;
            world.Stop();
        }

        [UnityTest]
        public IEnumerator ImportedOverworldLoadsAtServerPositionAndRestoresPresentation()
        {
            yield return new EnterPlayMode();
            // Keep the user's editor scenes intact. This scene lives only in Play Mode.
            var scenario = SceneManager.CreateScene("Network world presentation");
            Assert.True(SceneManager.SetActiveScene(scenario));
            var initialization = Content.ContentAssets.InitializeAsync();
            while (!initialization.IsCompleted) yield return null;
            initialization.GetAwaiter().GetResult();
            var catalog = new CreationCatalog();
            int Item(string category) => (int)catalog.Choices(category, 1)[0]["value"];
            var character = CreationCatalog.Preview(new CharacterCreation {
                Style = new CharacterStyle { Gender = 1, FaceStyle = Item("face"), HairStyle = Item("hair"), EyeColor = 1 },
                UpperBodyId = Item("shirt"), LowerBodyId = Item("pants"), FootId = Item("shoes")
            });
            var entry = new WorldEntry();
            void Set(string name, int value) => typeof(WorldEntry).GetProperty(name).SetValue(entry, value);
            // Current RustyFusion's authoritative post-tutorial snapshot, captured by the isolated live smoke.
            Set("MapNumber", 0); Set("X", 632032); Set("Y", 187177); Set("Z", -5500); Set("Angle", -45);
            light = new GameObject("World acceptance light", typeof(Light));
            light.GetComponent<Light>().type = LightType.Directional;
            light.transform.rotation = Quaternion.LookRotation(new Vector3(.89370085f, -.30901706f, -.32528046f));
            previousCamera = new GameObject("Previous presentation", typeof(Camera), typeof(AudioListener));
            var previous = previousCamera.GetComponent<Camera>();
            previous.enabled = true;
            owner = new GameObject("World acceptance");
            var world = owner.AddComponent<NetworkWorldController>();
            var sceneWorld = new GameObject("World");
            sceneWorld.SetActive(false);
            sceneWorld.transform.SetParent(owner.transform, false);
            world.Begin(character, entry, sceneWorld.AddComponent<WorldStreamer>());
            Assert.That(previous.enabled, Is.False);
            Assert.That(world.Player.position, Is.EqualTo(WorldCoordinates.FromServer(entry.X, entry.Y, entry.Z)));
            Assert.That(world.Player.eulerAngles.y, Is.EqualTo(135).Within(.001f));
            Assert.That(world.MovementEnabled, Is.False, "Loading must not emit gameplay movement before server acknowledgement.");
            float deadline = Time.realtimeSinceStartup + 120;
            while (!world.IsReady)
            {
                Assert.That(world.LastError, Is.Null.Or.Empty);
                Assert.That(Time.realtimeSinceStartup, Is.LessThan(deadline), "Native tile admission timed out.");
                yield return null;
            }
            Assert.That(world.Stream.ResidentTiles, Is.InRange(1, WorldStreamer.MaximumRoots));
            Assert.That(world.Stream.ColliderCount, Is.GreaterThan(0));
            yield return null;
            var sky = world.View.GetComponent<Skybox>();
            Assert.AreEqual(1f, sky.material.GetFloat("_FusionStarScale"), "Future sky at the server spawn");
            Assert.AreEqual(scenario, SceneManager.GetActiveScene());
            TutorialPlayerEquipment.Equip(world.Player);
            Assert.That(world.Player.GetComponent<TutorialPlayerEquipment>(), Is.Not.Null, "Mecanim rig must expose the exact temporary weapon socket.");
            if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
            {
                target = new RenderTexture(1264, 681, 24); target.Create(); world.View.targetTexture = target;
                yield return null; yield return null;
                SaveFrame("network-world");
                world.View.targetTexture = null;
            }
            // At this corner two cells enter while two old ones are still in the
            // unload band. Keeping both old ones would require ten resident roots.
            foreach (float x in new[] { 5876f, 5888f, 5900f })
            {
                world.Stream.Anchor = new Vector3(x, 0, 5888);
                deadline = Time.realtimeSinceStartup + 120;
                do
                {
                    yield return null;
                    Assert.That(world.LastError, Is.Null.Or.Empty);
                    Assert.Less(Time.realtimeSinceStartup, deadline, $"Blocked streaming at X={x}");
                    Assert.LessOrEqual(world.Stream.MaximumObservedRoots, WorldStreamer.MaximumRoots);
                } while (!world.IsReady);
                Assert.IsTrue(world.Stream.CanMove);
            }
            CollectionAssert.Contains(world.Stream.LoadedTileIds, "map_12_12");
            yield return null;
            Assert.AreEqual(.5f, sky.material.GetFloat("_FusionStarScale"), "Past sky after streaming");
            Assert.AreEqual(scenario, SceneManager.GetActiveScene());
            world.SetServerPosition(-100, -100, 0);
            Assert.That(world.LastError, Does.Contain("no imported world"));
            Assert.That(world.MovementEnabled, Is.False);
            world.Stop();
            Assert.That(previous.enabled, Is.True);
            yield return null;
            Assert.IsFalse(sceneWorld.activeSelf);
            Assert.AreEqual(0, sceneWorld.GetComponent<WorldStreamer>().ResidentTiles);
        }

        [UnityTearDown]
        public IEnumerator Cleanup()
        {
            if (owner) Object.Destroy(owner);
            if (previousCamera) Object.Destroy(previousCamera);
            if (light) Object.Destroy(light);
            if (target) { target.Release(); Object.Destroy(target); }
            yield return null;
            if (Application.isPlaying) yield return new ExitPlayMode();
        }
    }
}
