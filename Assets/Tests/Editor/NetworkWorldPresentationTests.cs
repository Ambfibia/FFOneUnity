using ContentPaths = FFOne.Content.ContentPaths;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using FFOne.Creation;
using FFOne.Gameplay;
using FFOne.Network;
using FFOne.Tutorial;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace FFOne.Tests
{
    public sealed class NetworkWorldPresentationTests
    {
        GameObject owner, previousCamera, light;
        RenderTexture target;

        Camera LobbyCamera()
        {
            var camera = Camera.main;
            if (camera && camera.TryGetComponent<AudioListener>(out var listener) && listener.enabled)
                return camera;
            previousCamera = new GameObject("Previous presentation", typeof(Camera), typeof(AudioListener));
            return previousCamera.GetComponent<Camera>();
        }

        [UnityTest]
        public IEnumerator InterruptedDepartureDestroysOnlyTheOldPlayer()
        {
            yield return new EnterPlayMode();
            var initialization = Content.ContentAssets.InitializeAsync();
            while (!initialization.IsCompleted) yield return null;
            initialization.GetAwaiter().GetResult();

            owner = new GameObject("Remote player departure");
            var replicas = owner.AddComponent<NetworkWorldEntities>();
            replicas.Begin(7, null);
            const int id = 52;
            var character = OverworldCharacter();
            var appearance = new byte[76];
            Protocol0104.WriteAppearance(appearance, character.Style);
            var entry = new byte[232];
            Protocol0104.Write32(entry, 0, id);
            appearance.CopyTo(entry, 4);
            Protocol0104.Write64(entry, 4, character.Uid);
            Protocol0104.Write32(entry, 88, 100);
            for (int i = 0; i < character.Equipment.Length; i++)
                ProtocolServices.WriteItem(entry, 112 + i * 12, character.Equipment[i]);

            replicas.Receive(new ProtocolFrame(ProtocolWorld.PlayerEnter, entry));
            foreach (bool disableComponent in new[] { false, true })
            {
                var departing = replicas.FindActor(WorldEntityKind.Player, id);
                float deadline = Time.realtimeSinceStartup + 60;
                while (departing.LoadingModel)
                {
                    Assert.Less(Time.realtimeSinceStartup, deadline);
                    yield return null;
                }
                Assert.IsEmpty(replicas.ContentFailures);
                Assert.IsTrue(departing.Avatar.IsReady);
                float fadeIn = Time.time + .4f;
                while (Time.time < fadeIn) yield return null;

                // The same interruption while still in interest cancels the companion load
                // and resumes the current player instead of retiring the view.
                replicas.Receive(new ProtocolFrame(ProtocolGameplay.NanoActiveBroadcast,
                    ProtocolTravel.Words(id, 1, 55, 0, 0)));
                Assert.IsTrue(departing.Nano.ModelPending);
                departing.enabled = false;
                Assert.IsFalse(departing.Nano.ModelPending);
                yield return null;
                Assert.IsTrue(departing);
                Assert.IsFalse(departing.Nano.Model);
                departing.enabled = true;
                Assert.AreEqual(1, departing.Nano.NanoId);
                Assert.IsTrue(departing.Nano.ModelPending);

                var oldRoot = departing.gameObject;
                replicas.Receive(new ProtocolFrame(ProtocolWorld.PlayerLeave, ProtocolTravel.Words(id, 0)));
                Assert.IsTrue(departing.isActiveAndEnabled);
                Assert.IsEmpty(replicas.Actors);
                replicas.Receive(new ProtocolFrame(ProtocolWorld.PlayerEnter, entry));
                var replacement = replicas.FindActor(WorldEntityKind.Player, id);
                if (disableComponent)
                {
                    departing.enabled = false;
                    departing.enabled = true;
                }
                else
                {
                    oldRoot.SetActive(false);
                    oldRoot.SetActive(true);
                }
                yield return null;
                Assert.IsFalse(oldRoot);
                Assert.IsTrue(replacement && replacement.isActiveAndEnabled);
                Assert.AreSame(replacement, replicas.Actors.Single());
            }
        }

        [UnityTest]
        public IEnumerator DisabledNpcAppliesOnlyTheLatestSnapshotWhenReactivated()
        {
            yield return new EnterPlayMode();
            owner = new GameObject("Paused NPC presentation");
            var replicas = owner.AddComponent<NetworkWorldEntities>();
            replicas.Begin(7, null);
            const int id = 569;
            replicas.Receive(new ProtocolFrame(ProtocolWorld.NpcEnter,
                ProtocolTravel.Words(id, 1386, 100, 0, 130715, 223861, -16066, 0, 0)));
            var actor = replicas.FindNpc(id);
            var surface = actor.gameObject.AddComponent<MeshRenderer>();
            var initial = actor.transform.position;
            void Move(int x) => replicas.Receive(new ProtocolFrame(ProtocolWorld.NpcMove,
                ProtocolTravel.Words(id, x, 223861, -16066, 200, 0)));

            // An in-flight correction would snap in Update even with a zero frame delta.
            Move(135715);
            actor.enabled = false;
            Move(136715);
            Move(137715);
            replicas.Receive(new ProtocolFrame(0x3100013c,
                ProtocolTravel.Words(id, 1, System.BitConverter.SingleToInt32Bits(1.5f))));
            yield return null;
            Assert.IsFalse(actor.LoadingModel);
            Assert.AreEqual(137715, actor.Entity.X);
            Assert.IsTrue(actor.Entity.Hidden);
            Assert.AreEqual(initial, actor.transform.position);
            Assert.AreEqual(Vector3.one, actor.transform.localScale);
            Assert.IsTrue(surface.enabled);

            actor.enabled = true;
            var expected = WorldCoordinates.FromServer(137715, 223861, -16066);
            Assert.AreEqual(expected, actor.transform.position);
            Assert.AreEqual(expected, actor.Destination);
            Assert.AreEqual(Vector3.one * 1.5f, actor.transform.localScale);
            Assert.IsFalse(surface.enabled);
            Assert.IsTrue(actor.LoadingModel);

            actor.gameObject.SetActive(false);
            Move(138715);
            Assert.AreEqual(expected, actor.transform.position);
            actor.gameObject.SetActive(true);
            Assert.AreEqual(WorldCoordinates.FromServer(138715, 223861, -16066), actor.transform.position);
            Assert.AreSame(actor, replicas.FindNpc(id));
            Assert.IsEmpty(replicas.ContentFailures);
        }

        [UnityTest]
        public IEnumerator DestroyingAnNpcDuringLoadRetiresOnlyItsView()
        {
            yield return new EnterPlayMode();
            var root = new GameObject("NPC lifetime");
            try
            {
                var replicas = root.AddComponent<NetworkWorldEntities>();
                replicas.Begin(7, null);
                const int id = 569;
                replicas.Receive(new ProtocolFrame(ProtocolWorld.NpcEnter,
                    ProtocolTravel.Words(id, 1386, 100, 0, 130715, 223861, -16066, 0, 0)));
                var actor = replicas.FindNpc(id);
                Assert.IsTrue(actor && actor.LoadingModel);

                Object.DestroyImmediate(actor.gameObject);
                yield return null;
                Assert.IsEmpty(replicas.Actors);
                Assert.IsNull(replicas.FindNpc(id));
                Assert.IsTrue(replicas.Session.TryGet(WorldEntityKind.Npc, id, out _));
                Assert.IsEmpty(replicas.ContentFailures);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [UnityTest]
        public IEnumerator NpcAndTransportModelsResumeOnceAfterReactivation()
        {
            yield return new EnterPlayMode();
            var initialization = Content.ContentAssets.InitializeAsync();
            while (!initialization.IsCompleted) yield return null;
            initialization.GetAwaiter().GetResult();

            owner = new GameObject("Network model lifetime");
            var replicas = owner.AddComponent<NetworkWorldEntities>();
            replicas.Begin(7, null);
            void EnterNpc(int id, int type) => replicas.Receive(new ProtocolFrame(ProtocolWorld.NpcEnter,
                ProtocolTravel.Words(id, type, 100, 0, 130715, 223861, -16066, 0, 0)));

            EnterNpc(77, 646);
            var retired = replicas.FindNpc(77);
            Assert.IsTrue(retired.LoadingModel);
            EnterNpc(77, 646);
            var human = replicas.FindNpc(77);
            Assert.AreNotSame(retired, human);
            Assert.IsFalse(retired.LoadingModel);

            EnterNpc(569, 1386);
            var recall = replicas.FindNpc(569);
            replicas.Receive(new ProtocolFrame(ProtocolSlider.Enter, ProtocolTravel.Words(3, 23, 1, 334990, 333162, -5723)));
            var bus = replicas.FindActor(WorldEntityKind.Transportation, 23);
            Assert.IsTrue(human.LoadingModel && recall.LoadingModel && bus.LoadingModel);

            human.enabled = false;
            recall.gameObject.SetActive(false);
            bus.gameObject.SetActive(false);
            Assert.IsFalse(replicas.ModelsPending);
            yield return null;
            Assert.IsFalse(human.Avatar.IsReady);
            Assert.IsFalse(recall.GetComponent<RecallPointPresentation>());
            Assert.IsEmpty(bus.GetComponentsInChildren<MeshCollider>(true));

            human.enabled = true;
            recall.gameObject.SetActive(true);
            bus.gameObject.SetActive(true);
            Assert.IsTrue(human.LoadingModel && recall.LoadingModel && bus.LoadingModel);
            owner.SetActive(false);
            Assert.IsFalse(replicas.ModelsPending);
            owner.SetActive(true);
            Assert.IsTrue(human.LoadingModel && recall.LoadingModel && bus.LoadingModel);
            float deadline = Time.realtimeSinceStartup + 60;
            while (replicas.ModelsPending)
            {
                Assert.Less(Time.realtimeSinceStartup, deadline);
                yield return null;
            }

            Assert.IsEmpty(replicas.ContentFailures);
            Assert.IsFalse(replicas.WaitingForAssets);
            Assert.AreSame(human, replicas.FindNpc(77));
            Assert.IsTrue(human.Avatar.IsReady);
            var rig = human.GetComponentsInChildren<Content.NativePlayerAnimator>(true).Single();
            var marker = recall.GetComponents<RecallPointPresentation>().Single();
            var deck = bus.GetComponentsInChildren<MeshCollider>(true).Single();

            owner.SetActive(false);
            owner.SetActive(true);
            Assert.IsFalse(replicas.ModelsPending);
            yield return null;
            Assert.AreSame(rig, human.GetComponentsInChildren<Content.NativePlayerAnimator>(true).Single());
            Assert.AreSame(marker, recall.GetComponents<RecallPointPresentation>().Single());
            Assert.AreSame(deck, bus.GetComponentsInChildren<MeshCollider>(true).Single());
            Assert.IsEmpty(replicas.ContentFailures);
        }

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
            var ranges = stream.PresentedScenes.SelectMany(scene => scene.GetRootGameObjects())
                .SelectMany(root => root.GetComponentsInChildren<WorldLightRange>()).ToArray();
            // Only pulsing spores bind a shell. Steady lamps in adjacent cells also compete for shadows.
            var spores = ranges.Where(range => range.Glow).ToArray();
            Assert.IsNotEmpty(spores);
            foreach (var range in spores)
            {
                var color = range.GetComponent<Light>().color;
                Assert.True(color.g > color.r && color.r > color.b, range.name);
            }
            var pulse = spores.OrderBy(range => (range.transform.position - spore).sqrMagnitude).First();
            var nearest = pulse.GetComponent<Light>();
            var shell = pulse.Glow;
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
            var active = ranges.Select(range => range.GetComponent<Light>()).Where(lamp => lamp.isActiveAndEnabled).ToArray();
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
            var lobby = LobbyCamera();
            world.Begin(character, entry, sceneWorld.AddComponent<WorldStreamer>(), lobby, lobby.GetComponent<AudioListener>());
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
                var properties = new MaterialPropertyBlock();
                var meshes = nano.Model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                Assert.IsNotEmpty(meshes);
                foreach (var mesh in meshes)
                {
                    Assert.AreEqual(UnityEngine.Rendering.ShadowCastingMode.Off, mesh.shadowCastingMode);
                    mesh.GetPropertyBlock(properties, 0);
                    Assert.AreEqual(1f, properties.GetFloat("_SelfLit"), mesh.name);
                    Assert.AreEqual(0f, mesh.sharedMaterial.GetFloat("_SelfLit"), "The original material stays unchanged.");
                }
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
            var lobby = LobbyCamera();
            world.Begin(character, entry, tiles.AddComponent<WorldStreamer>(), lobby, lobby.GetComponent<AudioListener>());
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

        IEnumerator StartRoute70()
        {
            Assert.True(SceneManager.SetActiveScene(SceneManager.CreateScene("Route 70 traffic")));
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
            owner = new GameObject("Traffic test");
            var world = owner.AddComponent<NetworkWorldController>();
            var tiles = new GameObject("World");
            tiles.SetActive(false);
            tiles.transform.SetParent(owner.transform, false);
            world.ConfigureCamera(new UI.SettingsPreferences(), entry.UserLevel);
            var lobby = LobbyCamera();
            world.Begin(character, entry, tiles.AddComponent<WorldStreamer>(), lobby, lobby.GetComponent<AudioListener>());
            world.InputBlocked = true;
            world.StartReplication(entry);
        }

        [UnityTest]
        public IEnumerator PassengerRidesAuthoredBusUntilBlockedByAnOverheadBeam()
        {
            yield return new EnterPlayMode();
            yield return ExercisePassengerRide();
        }

        IEnumerator ExercisePassengerRide()
        {
            yield return StartRoute70();
            var world = owner.GetComponent<NetworkWorldController>();
            const int id = 23, x = 334990, y = 333162, z = -5723;
            void Move(int distance) => world.Replicas.Receive(new ProtocolFrame(ProtocolSlider.Move,
                ProtocolTravel.Words(3, id, x, y - distance, z, 450, 0)));
            world.Replicas.Receive(new ProtocolFrame(ProtocolSlider.Enter, ProtocolTravel.Words(3, id, 1, x, y, z)));
            var bus = world.Replicas.FindActor(WorldEntityKind.Transportation, id);
            float deadline = Time.realtimeSinceStartup + 120;
            while (!world.IsReady || bus.LoadingModel)
            {
                Assert.That(world.LastError, Is.Null.Or.Empty);
                Assert.Less(Time.realtimeSinceStartup, deadline);
                yield return null;
            }
            Assert.IsEmpty(world.Replicas.ContentFailures);
            var roof = bus.GetComponentsInChildren<MeshCollider>().Single();
            Physics.SyncTransforms();
            var bounds = roof.bounds;
            var ray = new Ray(bounds.center + Vector3.up * (bounds.extents.y + 1), Vector3.down);
            Assert.True(roof.Raycast(ray, out var hit, bounds.size.y + 2));
            Assert.Greater(hit.normal.y, .7f);
            var landing = WorldCoordinates.ToServer(hit.point + Vector3.up * .35f);
            world.SetServerPosition(landing.x, landing.y, landing.z);
            var motor = world.Player.GetComponent<CharacterController>();
            motor.Move(Vector3.down * .5f);
            Assert.AreEqual(id, world.SliderId, "Board through the player's actual collider callback.");
            var local = world.SliderLocalPosition;
            world.MovementEnabled = true;
            Move(300);
            do
            {
                yield return null;
                Assert.Less(Time.realtimeSinceStartup, deadline);
                Assert.AreEqual(id, world.SliderId);
                Assert.Less(Vector3.Distance(world.SliderLocalPosition, local), .002f,
                    $"Start {local:F4}, now {world.SliderLocalPosition:F4}, bus {bus.transform.position:F4}, motor {motor.collisionFlags}");
            } while (bus.HasPath);
            Assert.AreEqual((y - 300) * .01f, bus.transform.position.z, .01f);

            target = new RenderTexture(1280, 720, 24);
            target.Create();
            world.View.targetTexture = target;
            yield return null;
            yield return null;
            SaveFrame("slider-passenger");
            world.View.targetTexture = null;

            // The beam clears the roof. Only the passenger hits its side.
            var beam = owner.AddComponent<BoxCollider>();
            beam.center = world.Player.position + new Vector3(0, 1.4f, -1.5f);
            beam.size = new Vector3(8, .6f, .2f);
            Physics.SyncTransforms();
            float stop = beam.bounds.max.z + motor.radius;
            Vector3? released = null;
            void RecordRelease(Vector3 position, float heading)
            {
                if (world.SliderId == 0) released ??= position;
            }
            world.Moved += RecordRelease;
            Move(300 + Mathf.CeilToInt((bounds.size.z + 3) * 100));
            do
            {
                yield return null;
                Assert.Less(Time.realtimeSinceStartup, deadline);
                // The rear of this mesh is lower. The rider can land on it and
                // clear the beam after losing contact with the upper deck.
                if (!released.HasValue) Assert.GreaterOrEqual(world.Player.position.z, stop - .06f);
                var axis = world.Player.TransformPoint(motor.center);
                float halfSegment = motor.height * .5f - motor.radius;
                axis.y = Mathf.Clamp(beam.bounds.center.y, axis.y - halfSegment, axis.y + halfSegment);
                Assert.GreaterOrEqual(Vector3.Distance(beam.ClosestPoint(axis), axis), motor.radius - .06f);
                Assert.False(Physics.GetIgnoreCollision(motor, roof));
            } while (bus.HasPath);
            world.Moved -= RecordRelease;
            Assert.True(released.HasValue, "The upper deck moved out from under the passenger.");
            Assert.AreEqual(stop, released.Value.z, .08f);
            world.Replicas.Receive(new ProtocolFrame(ProtocolSlider.Exit, ProtocolTravel.Words(3, id)));
            yield return null;
            Assert.Zero(world.SliderId);
            world.Stop();
        }

        IEnumerator ExerciseTrafficCamera()
        {
            yield return StartRoute70();
            var world = owner.GetComponent<NetworkWorldController>();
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

        static Network.CharacterInfo OverworldCharacter()
        {
            var catalog = new CreationCatalog();
            int Item(string category) => (int)catalog.Choices(category, 1)[0]["value"];
            return CreationCatalog.Preview(new CharacterCreation {
                Style = new CharacterStyle { Gender = 1, FaceStyle = Item("face"), HairStyle = Item("hair"), EyeColor = 1 },
                UpperBodyId = Item("shirt"), LowerBodyId = Item("pants"), FootId = Item("shoes")
            });
        }

        [UnityTest]
        public IEnumerator RideRequestedBeforeActivationAttachesOnceWhenTheRigArrives()
        {
            yield return new EnterPlayMode();
            yield return ExerciseRideAttachments();
        }

        IEnumerator ExerciseRideAttachments()
        {
            var initialization = Content.ContentAssets.InitializeAsync();
            while (!initialization.IsCompleted) yield return null;
            initialization.GetAwaiter().GetResult();
            owner = new GameObject("Ride before avatar activation");
            var avatar = owner.AddComponent<Content.NativeAvatarPreview>();
            owner.SetActive(false);
            avatar.SetZiplinePresentation(true);
            owner.SetActive(true);
            avatar.SetZiplinePresentation(true);
            avatar.Apply(OverworldCharacter());
            Assert.True(avatar.IsReady, avatar.LastError);
            yield return WaitForAttachment("Zipline trolley");
            avatar.SetZiplinePresentation(false);
            avatar.SetSkywayPresentation(true);
            avatar.enabled = false;
            avatar.enabled = true;
            yield return WaitForAttachment("Monkey Skyway");
            avatar.SetSkywayPresentation(false);
            Assert.False(avatar.HasTransportPose);

            IEnumerator WaitForAttachment(string name)
            {
                float deadline = Time.realtimeSinceStartup + 20;
                while (!avatar.GetComponentsInChildren<Transform>().Any(node => node.name == name))
                {
                    Assert.Less(Time.realtimeSinceStartup, deadline, name);
                    yield return null;
                }
                yield return null;
                var attachment = avatar.GetComponentsInChildren<Transform>().Single(node => node.name == name);
                Assert.IsTrue(attachment.IsChildOf(avatar.PlayerAnimation.transform));
                Assert.IsNotEmpty(attachment.GetComponentsInChildren<Renderer>());
            }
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
            var character = OverworldCharacter();
            var entry = new WorldEntry();
            void Set(string name, int value) => typeof(WorldEntry).GetProperty(name).SetValue(entry, value);
            // Current RustyFusion's authoritative post-tutorial snapshot, captured by the isolated live smoke.
            Set("MapNumber", 0); Set("X", 632032); Set("Y", 187177); Set("Z", -5500); Set("Angle", -45);
            light = new GameObject("World acceptance light", typeof(Light));
            light.GetComponent<Light>().type = LightType.Directional;
            light.transform.rotation = Quaternion.LookRotation(new Vector3(.89370085f, -.30901706f, -.32528046f));
            var previous = LobbyCamera();
            var listener = previous.GetComponent<AudioListener>();
            owner = new GameObject("World acceptance");
            var preview = new GameObject("Independent preview").AddComponent<Camera>();
            preview.transform.SetParent(owner.transform, false);
            preview.cullingMask = 0;
            preview.targetTexture = new RenderTexture(64, 64, 0);
            var world = owner.AddComponent<NetworkWorldController>();
            var sceneWorld = new GameObject("World");
            sceneWorld.SetActive(false);
            sceneWorld.transform.SetParent(owner.transform, false);
            world.Begin(character, entry, sceneWorld.AddComponent<WorldStreamer>(), previous, listener);
            Assert.That(previous.enabled, Is.False);
            Assert.False(listener.enabled);
            Assert.True(preview.enabled);
            preview.enabled = false;
            Object.Destroy(preview.targetTexture);
            preview.targetTexture = null;
            Assert.That(world.Player.position, Is.EqualTo(WorldCoordinates.FromServer(entry.X, entry.Y, entry.Z)));
            Assert.That(world.Player.eulerAngles.y, Is.EqualTo(135).Within(.001f));
            Assert.That(world.MovementEnabled, Is.False, "Loading must not emit gameplay movement before server acknowledgement.");
            // With no frontend, the camera must consume pending changes on the first active frame.
            world.enabled = false;
            world.View.fieldOfView = 15;
            world.ConfigureCamera(new UI.SettingsPreferences());
            yield return null;
            Assert.That(world.View.fieldOfView, Is.EqualTo(15).Within(.001f));
            world.enabled = true;
            yield return null;
            Assert.That(world.View.fieldOfView, Is.GreaterThan(15));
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
            yield return CheckInputNearUnloadedCell(world);
            yield return CheckLauncherAtCellBoundary(world);
            yield return CheckZiplineAtCellBoundary(world);
            world.SetServerPosition(-100, -100, 0);
            Assert.That(world.LastError, Does.Contain("no imported world"));
            Assert.That(world.MovementEnabled, Is.False);
            world.Stop();
            Assert.That(previous.enabled, Is.True);
            Assert.True(listener.enabled);
            Assert.False(preview.enabled, "An independent camera must keep the state chosen by its owner.");
            previous.enabled = false;
            var tutorial = WorldCameraHandoff.Create("Tutorial camera", owner.transform, previous, listener);
            Assert.False(listener.enabled);
            tutorial.gameObject.SetActive(false);
            Assert.False(previous.enabled);
            Assert.True(listener.enabled);
            previous.enabled = true;
            listener.enabled = false;
            tutorial.gameObject.SetActive(true);
            Assert.False(previous.enabled);
            tutorial.gameObject.SetActive(false);
            Assert.True(previous.enabled);
            Assert.False(listener.enabled);
            listener.enabled = true;
            yield return null;
            Assert.IsFalse(sceneWorld.activeSelf);
            Assert.AreEqual(0, sceneWorld.GetComponent<WorldStreamer>().ResidentTiles);
        }

        static GameObject BoundaryObject(NetworkWorldController world, string name, Vector3 origin)
        {
            var cell = WorldTileReference.Grid(origin);
            var id = WorldTileReference.IdAt(cell.x, cell.y);
            var scene = world.Stream.PresentedScenes.Single(s => WorldTileReference.SceneId(s.name) == id);
            var root = new GameObject(name);
            root.SetActive(false);
            SceneManager.MoveGameObjectToScene(root, scene);
            root.transform.position = origin;
            return root;
        }

        static IEnumerator WaitForContact(NetworkWorldController world, WorldTrigger trigger)
        {
            float deadline = Time.realtimeSinceStartup + 5;
            while (!world.Touching(trigger))
            {
                Assert.Less(Time.realtimeSinceStartup, deadline, trigger.name);
                yield return null;
            }
        }

        static IEnumerator CheckLauncherAtCellBoundary(NetworkWorldController world)
        {
            var north = WorldTileReference.At(12, 13);
            Assert.False(world.Stream.TilePresented(north.Id));
            // The player boards 20 m from the next cell. The muzzle is 5 m
            // farther north, inside the collision margin but still on this side.
            var origin = new Vector3(north.Minimum.x + WorldTileReference.Size / 2, 1000, north.Minimum.z - 20);
            var barrel = BoundaryObject(world, "Boundary launcher", origin);
            var trigger = barrel.AddComponent<WorldSceneLauncher>();
            trigger.InitialRotation = Vector3.up * 180;
            trigger.MinimumPower = trigger.MaximumPower = 30;
            var volume = barrel.AddComponent<SphereCollider>();
            volume.radius = 2;
            volume.isTrigger = true;
            trigger.Volume = volume;
            barrel.SetActive(true);
            try
            {
                Assert.True(world.Stream.Owns(trigger.Volume));
                world.MovementEnabled = false;
                NativePlayerMotor.Teleport(world.Player.GetComponent<CharacterController>(), origin);
                world.Stream.Anchor = origin;
                yield return WaitForContact(world, trigger);
                world.MovementEnabled = true;
                Assert.True(world.HasLauncherTarget);
                Assert.True(world.TryStartLauncher());
                LifecycleTest.Invoke(world, "FireLauncher");
                Assert.True(world.UsingLauncher && !world.AimingLauncher);
                var start = world.Player.position;
                var velocity = world.Velocity;
                Assert.AreEqual(north.Minimum.z - 15, start.z, .01f);
                Assert.False(world.LocalReady);
                LifecycleTest.Invoke(world, "TickLauncherFlight");
                Assert.AreEqual(start, world.Player.position);
                Assert.AreEqual(velocity, world.Velocity, "Gravity advanced during a streaming pause.");
                float deadline = Time.realtimeSinceStartup + 120;
                while (world.Player.position.z <= start.z)
                {
                    Assert.That(world.LastError, Is.Null.Or.Empty);
                    Assert.Less(Time.realtimeSinceStartup, deadline, "Flight never resumed.");
                    yield return null;
                }
                Assert.True(world.Stream.TilePresented(north.Id));
                Assert.True(world.UsingLauncher);
                Assert.Less(world.Velocity.y, velocity.y);
            }
            finally
            {
                world.MovementEnabled = false;
                Object.Destroy(barrel);
            }
        }

        static IEnumerator CheckZiplineAtCellBoundary(NetworkWorldController world)
        {
            // The launcher loaded row 13. Ride from it into the next unloaded row.
            var north = WorldTileReference.At(12, 14);
            Assert.False(world.Stream.TilePresented(north.Id));
            var origin = new Vector3(north.Minimum.x + WorldTileReference.Size / 2, 1000, north.Minimum.z - 17);
            var spawn = WorldCoordinates.ToServer(origin);
            world.SetServerPosition(spawn.x, spawn.y, spawn.z);
            var cable = BoundaryObject(world, "Boundary zipline", origin);
            var trigger = cable.AddComponent<WorldSceneZipline>();
            var volume = cable.AddComponent<SphereCollider>();
            volume.radius = 2;
            volume.isTrigger = true;
            trigger.Volume = volume;
            trigger.From = Vector3.up * 2.2f;
            trigger.To = trigger.From + Vector3.forward * 22;
            trigger.Speed = 20;
            cable.SetActive(true);
            ZiplineMovement last = default;
            void Record(ZiplineMovement movement) => last = movement;
            world.ZiplineMoved += Record;
            try
            {
                Assert.True(world.Stream.Owns(trigger.Volume));
                yield return WaitForContact(world, trigger);
                world.MovementEnabled = true;
                Assert.False(world.AimReady);
                Assert.True(world.HasZiplineTarget);
                Assert.True(world.TryStartZipline());
                Assert.True(last.Started);
                float deadline = Time.realtimeSinceStartup + 120;
                while (world.Ziplining)
                {
                    Assert.That(world.LastError, Is.Null.Or.Empty);
                    Assert.Less(Time.realtimeSinceStartup, deadline, "Zipline never reached its landing.");
                    if (!world.Stream.TilePresented(north.Id))
                    {
                        Assert.LessOrEqual(world.Player.position.z, north.Minimum.z - WorldTilePlan.CollisionMargin);
                        Assert.LessOrEqual(last.Moved, 1);
                    }
                    yield return null;
                }
                Assert.True(world.Stream.TilePresented(north.Id));
                Assert.False(last.Detached);
                Assert.AreEqual(22, last.Moved, .01f);
                Assert.AreEqual(origin.z + last.Moved, last.Position.z, .01f);
            }
            finally
            {
                world.ZiplineMoved -= Record;
                world.MovementEnabled = false;
                Object.Destroy(cable);
            }
        }

        static IEnumerator CheckInputNearUnloadedCell(NetworkWorldController world)
        {
            // EditMode tests can resume in the Editor's input update. Fire1 must
            // press, hold and release in the player's input update instead.
            using var steps = MoveAndAimNearUnloadedCell(world);
            bool done = false;
            System.Exception failure = null;
            void AfterInput()
            {
                if (done || InputState.currentUpdateType != InputUpdateType.Dynamic) return;
                try { done = !steps.MoveNext(); }
                catch (System.Exception error) { failure = error; done = true; }
            }
            InputSystem.onAfterUpdate += AfterInput;
            try
            {
                float deadline = Time.realtimeSinceStartup + 5;
                while (!done && Time.realtimeSinceStartup < deadline) yield return null;
                if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                Assert.True(done, "Timed out waiting for the player's input updates.");
            }
            finally { InputSystem.onAfterUpdate -= AfterInput; }
        }

        static System.Collections.Generic.IEnumerator<object> MoveAndAimNearUnloadedCell(NetworkWorldController world)
        {
            var stream = world.Stream;
            var north = WorldTileReference.At(12, 13);
            Assert.True(WorldTileReference.Published(north.X, north.Z));
            Assert.False(stream.TilePresented(north.Id));

            // Row 13 was outside the previous view. Probe both distances before
            // the next streaming update, above the scenery to keep the step clear.
            var boundary = new Vector3(north.Minimum.x + WorldTileReference.Size / 2, 1000,
                north.Minimum.z - NetworkWorldController.TargetRange);
            var motor = world.Player.GetComponent<CharacterController>();
            var originalPosition = world.Player.position;
            var originalAnchor = stream.Anchor;
            var movementEnabled = world.MovementEnabled;
            var entry = UI.GameplayUiValidationData.Entry();
            ProtocolServices.WriteItem(entry.RawLoadData, 136, new EquipmentItem { ItemType = 0, ItemId = 22, Option = 1 });
            var session = new UI.GameplayUiSession(_ => new UI.GameplayLevelLimits(1000, 10000));
            session.SetWorld(entry);
            using var client = new FusionClient();
            var commands = new GameplayCommands(default, message => Assert.Fail(message));
            using var combat = new PlayerCombat(world, session, entry.UserLevel, client, commands, default);
            // Hold the send queue so the real input path can aim and release offline.
            var pending = new TaskCompletionSource<bool>();
            var sending = commands.SendAsync(() => pending.Task);
            void TickGrenade()
            {
                const UI.GameplayAction action = UI.GameplayAction.Fire1;
                Assert.False(sending.IsCompleted);
                Assert.True(commands.Sending);
                Assert.True(combat.ProcessProjectileInput(null, UI.GameplayInput.Pressed(action), UI.GameplayInput.Held(action),
                    UI.GameplayInput.Released(action), false, out var rocketDepth));
                Assert.IsNull(rocketDepth);
            }
            var fire = UI.GameplayInput.Map.FindAction("Fire1", true);
            bool fireEnabled = fire.enabled;
            var mouse = InputSystem.AddDevice<Mouse>();
            Vector3? reported = null;
            void RecordMovement(Vector3 position, float heading) => reported = position;
            try
            {
                fire.Enable();
                InputState.Change(mouse, new MouseState().WithButton(MouseButton.Left));
                Assert.True(fire.WasPressedThisFrame(), "Fire1 did not receive the initial press.");
                TickGrenade();
                Assert.NotNull(combat.ProjectileWeapon,
                    $"Aiming blocked before the move, HP {session.Snapshot.Hp}, aim ready {world.AimReady}");
                double holdUntil = Time.unscaledTimeAsDouble + .2;
                while (Time.unscaledTimeAsDouble < holdUntil) yield return null;
                Assert.True(fire.IsPressed(), "Fire1 was lost during the hold.");
                Assert.False(fire.WasPressedThisFrame(), "Fire1 restarted during the hold.");
                world.MovementEnabled = true;
                NativePlayerMotor.Teleport(motor, boundary - Vector3.forward);
                stream.Anchor = world.Player.position;
                Assert.False(world.IsReady);
                Assert.False(stream.DestinationReady);
                Assert.True(world.LocalReady);
                Assert.True(world.AimReady);
                Assert.True(stream.CanMoveTo(boundary));
                TickGrenade();
                var arc = world.GetComponentsInChildren<LineRenderer>().SingleOrDefault(line => line.name == "Grenade arc");
                Assert.True(arc && arc.enabled, "A distant pending scene cancelled the held grenade.");
                Assert.AreEqual(LineTextureMode.Tile, arc.textureMode, "Moving the endpoint must not stretch earlier dashes.");
                Assert.AreEqual(world.Player.position + Vector3.up * .8f, arc.GetPosition(0));
                Assert.That(arc.positionCount, Is.InRange(2, GrenadeAimArc.PointCount));
                Assert.AreNotEqual(arc.GetPosition(arc.positionCount - 2), arc.GetPosition(arc.positionCount - 1));
                InputState.Change(mouse, new MouseState());
                TickGrenade();
                Assert.False(arc.enabled);
                Assert.That(combat.QueuedProjectileDirection, Is.TypeOf<Vector3>());

                NativePlayerMotor.Teleport(motor, boundary);
                stream.Anchor = world.Player.position;
                Assert.False(world.AimReady, "The aim ray can reach the unloaded neighbour.");
                Assert.True(world.LocalReady);
                TickGrenade();
                Assert.IsNull(combat.QueuedProjectileDirection, "A shot cannot cross unloaded collision geometry.");
                world.Moved += RecordMovement;
                world.AcceptBuffMotorStep(1, .05f);
                var step = world.Player.position - boundary;
                Assert.Greater(new Vector2(step.x, step.z).magnitude, .1f);
                Assert.AreEqual(world.Player.position, stream.Anchor);
                Assert.AreEqual(world.Player.position, reported);
            }
            finally
            {
                if (!fireEnabled) fire.Disable();
                InputSystem.RemoveDevice(mouse);
                pending.SetResult(true);
                world.Moved -= RecordMovement;
                world.MovementEnabled = movementEnabled;
                NativePlayerMotor.Teleport(motor, originalPosition);
                stream.Anchor = originalAnchor;
            }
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
