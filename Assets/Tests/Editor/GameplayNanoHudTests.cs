using System.Collections;
using System.Collections.Generic;
using System.IO;
using FFOne.Content;
using FFOne.Network;
using FFOne.World;
using UnityEngine.TestTools;
using FFOne.UI;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class GameplayNanoHudTests
    {
        [Test]
        public void SourceNanoBeltArtResolvesWithoutFabricatedButtons()
        {
            var asset = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/UI/Views/Retrobution/GameplayNanoHud.uxml");
            Assert.That(asset, Is.Not.Null);
            var tree = asset.CloneTree();
            Assert.That(tree.Q<Button>(), Is.Null, "The source belt is display-only; gameplay keys are handled elsewhere.");
            foreach (string name in new[] { "nano-belt-background", "nano-battery-background", "weapon-battery-background" })
                Assert.That(RetrobutionImage.Bind(tree.Q<Image>(name)), Is.Not.Null, name);
            for (int i = 0; i < 3; i++)
            {
                Assert.That(tree.Q<Image>($"nano-{i}-key").parent, Is.SameAs(tree.Q("nano-belt")),
                    "Number hints must remain visible when an empty slot hides its portrait.");
                foreach (string suffix in new[] { "back-0", "back-1", "back-2", "front-0", "front-1", "front-2", "style-0", "style-1", "style-2", "key", "skill-back", "stamina-back", "stamina" })
                    Assert.That(RetrobutionImage.Bind(tree.Q<Image>($"nano-{i}-{suffix}")), Is.Not.Null, suffix);
            }
        }

        [Test]
        public void AnimatedCameraRisesOnlyBelowTwentyPercentStamina()
        {
            Assert.That(GameplayNanoRenderStage.StaminaCameraOffset(0, false), Is.EqualTo(.48f));
            Assert.That(GameplayNanoRenderStage.StaminaCameraOffset(.1f, false), Is.EqualTo(.24f));
            Assert.That(GameplayNanoRenderStage.StaminaCameraOffset(.2f, false), Is.Zero);
            Assert.That(GameplayNanoRenderStage.StaminaCameraOffset(.1f, true), Is.Zero);
            Assert.That(GameplayNanoRenderStage.StaminaCameraOffset(null, false), Is.Zero);
        }

        [Test]
        public void AnimatedBeltExtendsTheSquareUpwardWithoutShrinkingTheNano()
        {
            var original = Matrix4x4.Perspective(45, 1, .3f, 1000);
            var belt = GameplayNanoRenderStage.BeltProjection(new Vector2(72, 160), .3f, 1000);
            foreach (var point in new[] { new Vector3(.1f, .2f, -.8f), new Vector3(-.1f, -.25f, -.9f) })
            {
                var before = original.MultiplyPoint(point);
                var after = belt.MultiplyPoint(point);
                Assert.That(after.x, Is.EqualTo(before.x).Within(.0001f));
                Assert.That((1 + after.y) * 80, Is.EqualTo((1 + before.y) * 36).Within(.001f));
            }
        }

        [TestCase("nano_chowder")]
        [TestCase("nano_hex")]
        public void JumpingNanoHasHeadroomAtOriginalCameraDistance(string name)
        {
            var model = Object.Instantiate(NativeModelAssets.Load($"characters/nanos/{name}/{name}"));
            var baked = new Mesh();
            try
            {
                var rotation = Quaternion.LookRotation(Quaternion.Euler(-10, 0, 0) * Vector3.back);
                var eye = GameplayNanoRenderStage.BeltCameraPosition;
                Assert.That(Vector3.Distance(eye, Vector3.up * .3f), Is.EqualTo(.8f).Within(.0001f));
                var view = Matrix4x4.TRS(model.transform.position + eye, rotation, new Vector3(1, 1, -1)).inverse;
                var projection = GameplayNanoRenderStage.BeltProjection(new Vector2(72, 160), .3f, 1000);
                var skins = model.GetComponentsInChildren<SkinnedMeshRenderer>();
                float peak = 0;
                foreach (AnimationState idle in model.GetComponentInChildren<Animation>())
                {
                    if (!idle.name.StartsWith("stand", System.StringComparison.OrdinalIgnoreCase)) continue;
                    for (int i = 0; i < 32; i++)
                    {
                        idle.clip.SampleAnimation(model, idle.length * i / 32);
                        foreach (var skin in skins)
                        {
                            skin.BakeMesh(baked);
                            var matrix = projection * view * skin.localToWorldMatrix;
                            foreach (var vertex in baked.vertices)
                                peak = Mathf.Max(peak, (1 + matrix.MultiplyPoint(vertex).y) * 80);
                        }
                    }
                }
                Assert.That(peak, Is.InRange(73f, 159f), "Jump should clear the old frame without clipping at the new top.");
            }
            finally
            {
                Object.DestroyImmediate(model);
                Object.DestroyImmediate(baked);
            }
        }

        [Test]
        public void BenKeepsHisAuthoredScaleInTheStationPortrait()
        {
            var catalog = GameplayUiCatalog.Load();
            var resource = catalog.Nano(64).NanoModelResource;
            var model = Object.Instantiate(NativeModelAssets.Load(resource));
            try
            {
                var scale = Vector3.one * 1.35f;
                Assert.AreEqual(scale, model.transform.localScale);
                var animation = model.GetComponentInChildren<Animation>();
                var renderers = model.GetComponentsInChildren<Renderer>(true);
                var anchor = model.GetComponentInChildren<NanoPortraitAnchor>();
                Assert.NotNull(anchor);
                var position = GameplayNanoRenderStage.FitPortrait(model, animation, renderers, out var pivot);
                Assert.AreEqual(anchor.transform, pivot);
                Assert.AreEqual(scale, model.transform.localScale);
                var idle = animation["stand1"] ?? animation["Stand1"];
                idle.clip.SampleAnimation(model, 0);
                Assert.AreEqual(scale, model.transform.localScale);
                model.transform.localScale = Vector3.one * 1.5f;
                Assert.AreEqual(position, GameplayNanoRenderStage.FitPortrait(model, animation, renderers, out _),
                    "The portrait camera must not undo changes to the authored model scale.");
            }
            finally { Object.DestroyImmediate(model); }
        }

        [Test]
        public void TallNanoIdlesStayInsideTheSquarePortrait()
        {
            var catalog = GameplayUiCatalog.Load();
            var baked = new Mesh();
            try
            {
                foreach (int id in new[] { 6, 55, 60, 64, 67, 68 })
                {
                    string resource = catalog.Nano(id).NanoModelResource;
                    var model = Object.Instantiate(NativeModelAssets.Load(resource));
                    try
                    {
                        var animation = model.GetComponentInChildren<Animation>();
                        var position = GameplayNanoRenderStage.FitPortrait(model, animation, model.GetComponentsInChildren<Renderer>(true), out var anchor);
                        var skins = model.GetComponentsInChildren<SkinnedMeshRenderer>();
                        float maxSlope = 0;
                        foreach (AnimationState idle in animation)
                        {
                            if (!idle.name.StartsWith("stand", System.StringComparison.OrdinalIgnoreCase)) continue;
                            int samples = id == 64 ? 64 : 16;
                            for (int i = 0; i < samples; i++)
                            {
                                idle.clip.SampleAnimation(model, idle.length * i / samples);
                                var toCamera = Matrix4x4.TRS(anchor.position + position,
                                    Quaternion.LookRotation(Quaternion.Euler(-10, 0, 0) * Vector3.back), Vector3.one).inverse;
                                foreach (var skin in skins)
                                {
                                    skin.BakeMesh(baked);
                                    var matrix = toCamera * skin.localToWorldMatrix;
                                    foreach (var vertex in baked.vertices)
                                    {
                                        var point = matrix.MultiplyPoint3x4(vertex);
                                        maxSlope = Mathf.Max(maxSlope, Mathf.Max(Mathf.Abs(point.x), Mathf.Abs(point.y)) / point.z);
                                    }
                                }
                            }
                        }
                        float frame = Mathf.Tan(22.5f * Mathf.Deg2Rad);
                        Assert.That(maxSlope, Is.InRange(.01f, frame), resource);
                        if (id == 64) Assert.That(maxSlope / frame, Is.InRange(.85f, .98f),
                            "Ben's travelling idle should fill the portrait with a margin.");
                    }
                    finally { Object.DestroyImmediate(model); }
                }
            }
            finally { Object.DestroyImmediate(baked); }
        }

        [Test]
        public void HudCanDisposeNanoStageAfterUnityHasDestroyedIt()
        {
            var owner = new GameObject("Destroyed Nano HUD stage regression");
            var stage = owner.AddComponent<GameplayNanoRenderStage>();
            Object.DestroyImmediate(owner);
            Assert.That(stage == null, Is.True, "The Unity object must already be destroyed.");
            Assert.DoesNotThrow(() => stage.Dispose());
            Assert.DoesNotThrow(() => stage.Dispose());
        }

        [TestCase(true)]
        [TestCase(false)]
        public void EntryIconsMatchEquippedNanosAndActiveEffects(bool animated)
        {
            var catalog = GameplayUiCatalog.Load();
            var state = GameplayUiState.Empty.WithNanos(new[]
            {
                new GameplayNanoState(1, 1, 1, 150),
                new GameplayNanoState(2, 2, 2, 150),
                new GameplayNanoState(64, 64, 1, 100)
            }, new[] { 64, 0, 1 }, 0);
            var expected = new HashSet<string> { catalog.SkillIcon(1), catalog.BuffIcon(1) };
            if (!animated)
            {
                expected.Add(catalog.Nano(1).IconAddress);
                expected.Add(catalog.Nano(64).IconAddress);
            }
            CollectionAssert.AreEquivalent(expected, GameplayHudController.EntryIcons(state, 1, animated));
        }

        [Test]
        public void EntryIconsSkipMissingNanosAndUnknownPowers()
        {
            var state = GameplayUiState.Empty.WithNanos(new[]
            {
                new GameplayNanoState(1, 1, 1, 150),
                new GameplayNanoState(64, 64, int.MaxValue, 100)
            }, new[] { 0, 999, 64 });
            Assert.That(GameplayHudController.EntryIcons(state, 0, true), Is.Empty);
        }

        [Test]
        public void NanoCatalogRetainsSourceStyleStaminaAndSkillIconLinks()
        {
            var catalog = GameplayUiCatalog.Load();
            var nano = catalog.Nano(1);
            Assert.That(nano.NanoStyle, Is.InRange(0, 2));
            Assert.That(nano.NanoMaxStamina, Is.GreaterThan(0));
            Assert.That(nano.NanoModelResource, Is.EqualTo("characters/nanos/nano_buttercup/nano_buttercup"));
            Assert.That(NativeModelAssets.Load(nano.NanoModelResource), Is.Not.Null);
            Assert.That(catalog.SkillIcon(1), Is.Not.Null);
            Assert.That(ContentAssets.Load<Texture2D>(catalog.SkillIcon(1)), Is.Not.Null);
            Assert.That(catalog.SkillIcon(int.MaxValue), Is.Null);
        }
    }

    public sealed class NanoStationPortraitTests
    {
        [Test]
        public void DetachedStationWindowDoesNotAllocatePreviewScenes()
        {
            using var ui = new GameplayUiController(new VisualElement(), GameplayUiValidationData.Session(), "en", null, null);
            int before = UnityEditor.SceneManagement.EditorSceneManager.previewSceneCount;
            ui.OpenNanoStation();
            Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.Nanos));
            Assert.IsTrue(ui.Windows.View.ClassListContains("inventory-at-nano-station"));
            Assert.IsNull(ui.Windows.View.panel);
            ui.Windows.Refresh();
            ui.Windows.Close();
            Assert.That(UnityEditor.SceneManagement.EditorSceneManager.previewSceneCount, Is.EqualTo(before));
        }

        [UnityTest]
        public IEnumerator EquippedBenAppearsInTheStation()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("Needs a graphics device.");
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();

            var panel = Object.Instantiate(AssetDatabase.LoadAssetAtPath<PanelSettings>(ContentPaths.Resolve("Assets/UI/MainPanel.asset")));
            var owner = new GameObject("Nano Station preview");
            var target = new RenderTexture(1280, 720, 0);
            try
            {
                target.Create();
                panel.targetTexture = target;
                panel.scaleMode = PanelScaleMode.ConstantPixelSize;
                panel.scale = 1;
                owner.SetActive(false);
                var rig = new PanelTestRig(owner, panel);
                yield return rig.WaitForRoot();
                var entry = GameplayUiValidationData.Entry();
                // Ben is beyond the original 37 slots. Supply the book extension
                // through the same subset packets that the shard sends on login.
                var pages = new System.Collections.Generic.List<ProtocolFrame>();
                for (int offset = 37; offset <= 64; offset += 10)
                {
                    var bytes = new byte[76];
                    Protocol0104.Write64(bytes, 0, entry.PlayerId);
                    Protocol0104.Write32(bytes, 8, 65);
                    Protocol0104.Write32(bytes, 12, offset);
                    if (offset == 57)
                    {
                        Protocol0104.Write16(bytes, 16 + 7 * 6, 64);
                        Protocol0104.Write16(bytes, 20 + 7 * 6, 100);
                    }
                    pages.Add(new ProtocolFrame(0x31000134, bytes));
                }
                entry.BootstrapPackets = pages;
                Protocol0104.Write16(entry.RawLoadData, 1666, 64);
                var session = GameplayUiValidationData.Session();
                session.SetWorld(entry);
                using var client = new FusionClient();
                using var ui = new GameplayUiController(rig.Root, session, "ru", null, null);
                ui.ConfigureTravel(client, default, entry);
                var station = new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = 640, Id = 10640, Hp = 1 };
                Assert.True(ui.OpenNpcTravel(station, WorldNpcCatalog.Load().Find(station.NpcType)));
                var deadline = Time.realtimeSinceStartup + 10;
                while (rig.Root.Q(className: "npc-conversation-entering") != null && Time.realtimeSinceStartup < deadline)
                    yield return null;
                var service = ui.Windows.View.Q<Button>("npc-use-service");
                using (var submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = service;
                    service.SendEvent(submit);
                }
                Assert.AreEqual(GameplayWindow.Nanos, ui.Windows.Current);
                var portrait = ui.Windows.View.Q<Image>(className: "inventory-nano-portrait-0");
                while (!portrait.image && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.That(portrait.image, Is.InstanceOf<RenderTexture>());
                Assert.That(portrait.worldBound.width, Is.GreaterThan(0));
                yield return null; yield return null;
                var image = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
                var previous = RenderTexture.active;
                try
                {
                    RenderTexture.active = target;
                    image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                    image.Apply();
                    Directory.CreateDirectory("Logs/MigrationPreview");
                    File.WriteAllBytes("Logs/MigrationPreview/station-ben.png", image.EncodeToPNG());
                }
                finally
                {
                    RenderTexture.active = previous;
                    Object.DestroyImmediate(image);
                }
            }
            finally
            {
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(panel);
                target.Release();
                Object.DestroyImmediate(target);
            }
        }

        [UnityTearDown]
        public IEnumerator Cleanup()
        {
            if (Application.isPlaying) yield return new ExitPlayMode();
        }
    }
}
