using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using FFOne.Content;
using FFOne.UI;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class NativeUiViewTests
    {
        GameObject owner;
        PanelSettings settings;
        RenderTexture target;

        [Test]
        public void GameplayControlsResolveThroughTheirPublishedAddress()
        {
            const string path = "Assets/UI/Styles/GameplayControls.uss";
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
            Assert.That(sheet, Is.Not.Null);
            var settings = UnityEditor.AddressableAssets.AddressableAssetSettingsDefaultObject.Settings;
            var entry = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(path));
            Assert.That(entry, Is.Not.Null);
            Assert.That(ContentAssets.Load<StyleSheet>(entry.address), Is.SameAs(sheet));
        }

        [Test]
        public void MissingBindingFailsWithTheScreenAndControlName()
        {
            var root = new VisualElement { name = "example-screen" };
            var error = Assert.Throws<InvalidOperationException>(() => FFView.Require<Button>(root, "confirm"));
            Assert.That(error.Message, Does.Contain("example-screen").And.Contain("confirm"));
        }

        [TestCase(600, 600f / 681)]
        [TestCase(681, 1)]
        [TestCase(1080, 1080f / 681)]
        public void OriginalUiScaleDoesNotClampSmallWindows(int height, float expected)
        {
            Assert.That(RetrobutionLayout.Scale(height), Is.EqualTo(expected).Within(.00001));
            Assert.That(RetrobutionLayout.Scale(height, 0), Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator FrontendInputFollowsControllerEnableState()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            settings = Object.Instantiate(AssetDatabase.LoadAssetAtPath<PanelSettings>(ContentPaths.Resolve("Assets/UI/MainPanel.asset")));
            owner = new GameObject("Frontend input lifecycle", typeof(AudioListener));
            owner.SetActive(false);
            var rig = new PanelTestRig(owner, settings);
            yield return rig.WaitForRoot();
            var controller = owner.AddComponent<FrontendController>();
            // Exercise the real startup and form without probing the user's saved servers.
            typeof(FrontendController).GetField("nextServerProbe", BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(controller, float.PositiveInfinity);
            var root = controller.Root;
            SendKey(root, KeyCode.Return);
            yield return null;
            controller.enabled = false;
            float deadline = Time.realtimeSinceStartup + 30;
            while (!controller.LiveFrontendReady && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.True(controller.LiveFrontendReady);
            Assert.False(FFView.RequireClass<Button>(root, "ff-login-registration").enabledInHierarchy);

            for (int i = 0; i < 2; i++)
            {
                controller.enabled = true;
                var registration = FFView.RequireClass<Button>(root, "ff-login-registration");
                Assert.True(registration.enabledInHierarchy);
                using (var submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = registration;
                    registration.SendEvent(submit);
                }
                var dialog = FFView.RequireClass<VisualElement>(root, "ff-frontend-dialog--registration");
                controller.enabled = false;
                Assert.False(registration.enabledInHierarchy);
                SendKey(root, KeyCode.Escape);
                Assert.True(root.Contains(dialog), "An inactive controller must ignore Escape on the live panel.");
                controller.enabled = true;
                SendKey(root, KeyCode.Escape);
                Assert.False(root.Contains(dialog), "Re-enabling must restore the keyboard handler.");
                controller.enabled = false;
            }

            static void SendKey(VisualElement element, KeyCode code)
            {
                using var key = KeyDownEvent.GetPooled(new Event { type = EventType.KeyDown, keyCode = code });
                key.target = element;
                element.SendEvent(key);
            }
        }

        [UnityTest]
        public IEnumerator FrontendRetainsControlsWhenTheCapturePanelChanges()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var main = AssetDatabase.LoadAssetAtPath<PanelSettings>(ContentPaths.Resolve("Assets/UI/MainPanel.asset"));
            owner = new GameObject("Frontend panel lifecycle");
            owner.SetActive(false);
            var rig = new PanelTestRig(owner, main);
            var controller = owner.AddComponent<FrontendController>();
            controller.enabled = false;
            var root = controller.Root;
            var button = new Button();
            root.Add(button);
            yield return rig.WaitForRoot();
            Assert.That(root.parent, Is.SameAs(rig.Root));

            target = new RenderTexture(1280, 720, 24);
            target.Create();
            var renderer = owner.GetComponent<PanelRenderer>();
            var original = renderer.panelSettings;
            settings = controller.CreateCapturePanel(target);
            yield return null;
            Assert.That(button.panel, Is.Not.Null);
            Assert.That(renderer.panelSettings.targetTexture, Is.SameAs(target));
            renderer.enabled = false;
            yield return null;
            renderer.enabled = true;
            yield return null;
            yield return null;
            Assert.That(controller.Root, Is.SameAs(root));
            Assert.That(PanelRenderer.FindPanelRenderer(button), Is.SameAs(renderer));
            Assert.That(button.panel, Is.Not.Null);
            Assert.That(root.parent.childCount, Is.EqualTo(1));
            FrontendController.ReleaseCapturePanel(controller, settings);
            yield return null;
            Assert.False(settings);
            Assert.AreSame(original, renderer.panelSettings);
            Assert.AreSame(renderer, PanelRenderer.FindPanelRenderer(button));
            Assert.True(target, "The smoke owns the render texture separately from the panel.");
        }

        [UnityTest]
        public IEnumerator DestroyingPortraitCameraReleasesItsTexturesAndComposite()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("Needs a graphics device.");
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            settings = Object.Instantiate(AssetDatabase.LoadAssetAtPath<PanelSettings>(ContentPaths.Resolve("Assets/UI/MainPanel.asset")));
            owner = new GameObject("Portrait panel");
            owner.SetActive(false);
            var rig = new PanelTestRig(owner, settings);
            yield return rig.WaitForRoot();
            var image = new Image();
            rig.Root.Add(image);
            using var portrait = new GameplayNpcPortrait(image, () => owner.transform, 64, 64, 1, 0, 0, includeEffects: true);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var view = (Camera)typeof(GameplayNpcPortrait).GetField("camera", flags).GetValue(portrait);
            var material = (Material)typeof(GameplayNpcPortrait).GetField("compositor", flags).GetValue(portrait);
            var source = view.targetTexture;
            var output = image.image;
            Assert.True(source && output && material);
            Assert.AreNotSame(source, output);
            Object.Destroy(view.gameObject);
            yield return null;
            yield return null;
            Assert.False(source || output || material);
            Assert.IsNull(image.image);
            image.RemoveFromHierarchy();
            rig.Root.Add(image);
            Assert.True(image.image, "Reattaching must create a new portrait.");
        }

        [UnityTest]
        public IEnumerator DestroyingOnlyTheNanoStageReleasesItsCameraAndTexture()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            owner = new GameObject("Nano portrait");
            var stage = owner.AddComponent<GameplayNanoRenderStage>();
            var view = new GameObject("Nano camera").AddComponent<Camera>();
            view.transform.SetParent(owner.transform);
            view.enabled = false;
            target = new RenderTexture(16, 16, 0);
            view.targetTexture = target;
            var image = new Image { image = target };
            stage.Bind(0, image, null, 0);
            var slots = (Array)typeof(GameplayNanoRenderStage).GetField("slots", BindingFlags.NonPublic | BindingFlags.Instance)
                .GetValue(stage);
            var slot = slots.GetValue(0);
            slot.GetType().GetField("Texture").SetValue(slot, target);
            slot.GetType().GetField("Camera").SetValue(slot, view);
            Object.Destroy(stage);
            yield return null;
            yield return null;
            Assert.True(owner);
            Assert.False(view || target);
            Assert.IsNull(image.image);
        }

        [UnityTest]
        public IEnumerator SelectionUxmlRetainsStylesCoordinatesAndHitTargetsAtThreeViewports()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            // Allocate closure state after the domain reload; Unity's resumable test iterator
            // does not serialize compiler-generated captured-local display classes.
            yield return ExerciseViews();
        }

        IEnumerator ExerciseViews()
        {
            target = new RenderTexture(1920, 1080, 0); target.Create();
            settings = Object.Instantiate(AssetDatabase.LoadAssetAtPath<PanelSettings>(ContentPaths.Resolve("Assets/UI/MainPanel.asset")));
            settings.targetTexture = target; settings.scaleMode = PanelScaleMode.ConstantPixelSize; settings.scale = 1;
            owner = new GameObject("Native UI acceptance"); owner.SetActive(false);
            var rig = new PanelTestRig(owner, settings);
            yield return rig.WaitForRoot();
            var root = rig.Root;
            var view = FFView.Instantiate("ui/views/CharacterSelection", "character-selection");
            Assert.That(view.styleSheets.count, Is.GreaterThanOrEqualTo(2), "Detaching a view must retain its theme and screen styles.");
            root.Add(view);
            var group = FFView.Require<VisualElement>(view, "selection-group");
            var slot = FFView.Require<TemplateContainer>(group, "roster-slot-1");
            var button = FFView.Require<Button>(slot, "character-slot");
            var preview = FFView.Require<Image>(slot, "slot-preview");
            Assert.That(preview.pickingMode, Is.EqualTo(PickingMode.Ignore));
            int clicks = 0; button.clicked += () => clicks++;
            foreach (var viewport in new[] { new Vector2(1264,681), new Vector2(1280,720), new Vector2(1920,1080) })
            {
                root.style.width = viewport.x; root.style.height = viewport.y;
                var placement = FrontendLayout.Selection(viewport.x, viewport.y);
                float scale = FrontendLayout.CharacterScale(viewport.y);
                group.style.position = Position.Absolute;
                group.style.left = viewport.x / 2 + 30 * scale;
                group.style.top = viewport.y / 2 - 288 * scale;
                group.style.width = placement.width; group.style.height = placement.height;
                group.style.transformOrigin = new TransformOrigin(0,0);
                group.style.scale = new Scale(new Vector3(scale,scale,1));
                yield return null; yield return null;
                Assert.That(button.layout, Is.EqualTo(new Rect(43,43,413,67)), "UXML must retain the source logical rectangle before the parent transform.");
                Assert.That(button.worldBound.width, Is.EqualTo(413 * scale).Within(.1));
                Assert.That(root.panel.Pick(button.worldBound.center), Is.SameAs(button), "Decorative labels/images must not intercept the slot button.");
                for (int i = 0; i < FrontendLayout.SlotY.Length; i++)
                {
                    var row = FFView.Require<TemplateContainer>(group, "roster-slot-" + (i + 1));
                    var rowButton = FFView.Require<Button>(row, "character-slot");
                    Assert.That(row.layout.y + rowButton.layout.y, Is.EqualTo(FrontendLayout.SlotY[i]));
                    Assert.That(root.panel.Pick(rowButton.worldBound.center), Is.SameAs(rowButton));
                }
                Assert.That(button.resolvedStyle.borderTopWidth, Is.Zero);
                using var submit = NavigationSubmitEvent.GetPooled(); submit.target = button; button.SendEvent(submit);
            }
            Assert.That(clicks, Is.EqualTo(3));
            button.SetEnabled(false);
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = button; button.SendEvent(submit); }
            Assert.That(clicks, Is.EqualTo(3), "Disabled controls must reject activation.");

            foreach (var panel in new[] { ("generated-name-panel",672f,365f), ("custom-name-panel",672f,365f), ("appearance-panel",1020f,638f) })
            {
                root.Clear();
                var creation = FFView.Instantiate("ui/views/CharacterCreation", panel.Item1);
                root.Add(creation); yield return null; yield return null;
                Assert.That(creation.resolvedStyle.width, Is.EqualTo(panel.Item2).Within(.1));
                Assert.That(creation.resolvedStyle.height, Is.EqualTo(panel.Item3).Within(.1));
                var wheel = creation.Q("name-wheel-0")?.Q("name-rows");
                if (wheel != null)
                {
                    Assert.That(wheel.resolvedStyle.height, Is.EqualTo(150));
                    Assert.That(wheel.Q("name-row-0").layout.y, Is.EqualTo(-30));
                    Assert.That(wheel.Q("name-row-6").layout.y, Is.EqualTo(150));
                }
                var nameField = creation.Q<TextField>("custom-character-name");
                if (nameField != null)
                {
                    var style = nameField.resolvedStyle;
                    Assert.True(nameField.ClassListContains("ff-input"));
                    Assert.That(style.backgroundImage, Is.EqualTo(default(Background)));
                    Assert.That(style.backgroundColor, Is.EqualTo(Color.black));
                    Assert.That(new[] { style.unitySliceLeft, style.unitySliceRight, style.unitySliceTop, style.unitySliceBottom },
                        Is.All.EqualTo(0));
                    Assert.That(new[] { style.borderLeftWidth, style.borderRightWidth, style.borderTopWidth, style.borderBottomWidth },
                        Is.All.EqualTo(1f));
                    Assert.That(new Color32[] { style.borderLeftColor, style.borderRightColor, style.borderTopColor, style.borderBottomColor },
                        Is.All.EqualTo(new Color32(0, 153, 255, 255)));
                }
                var bodySection = creation.Q("body-section");
                if (bodySection != null)
                {
                    Assert.That(bodySection.resolvedStyle.unitySliceLeft, Is.EqualTo(5));
                    Assert.That(bodySection.resolvedStyle.unitySliceBottom, Is.EqualTo(40));
                    Assert.That(bodySection.resolvedStyle.unitySliceRight, Is.EqualTo(40));
                    Assert.That(bodySection.resolvedStyle.unitySliceTop, Is.EqualTo(5));
                }
            }

            root.Clear();
            var controller = owner.AddComponent<FrontendController>(); controller.enabled = false;
            root = controller.Root;
            Assert.That(root.parent, Is.SameAs(rig.Root));
            root.StretchToParentSize();
            // Exercise real bindings without connecting to a server or changing user preferences.
            void Invoke(string name) => typeof(FrontendController).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(controller, null);
            Invoke("BuildSelection");
            settings.clearColor = true;
            controller.LayoutSelection(target.width, target.height);
            yield return null;
            yield return CheckRosterMusicLabels(root, controller);
            var roster = root.Q("roster-slot-1");
            yield return null;
            foreach (var disk in roster.Query<VisualElement>(className: "selection-disk").ToList())
            {
                Assert.That(disk.resolvedStyle.unitySliceLeft, Is.EqualTo(5));
                Assert.That(disk.resolvedStyle.unitySliceBottom, Is.EqualTo(5));
                Assert.That(disk.resolvedStyle.unitySliceRight, Is.EqualTo(5));
                Assert.That(disk.resolvedStyle.unitySliceTop, Is.EqualTo(5));
                var texture = disk.resolvedStyle.backgroundImage;
                Assert.That(texture.sprite != null || texture.texture != null, Is.True);
            }
            yield return CheckCharacterPrivileges(root, controller);
            root.Q("character-selection").style.display = DisplayStyle.None;
            foreach (string language in new[] { "en", "ru" })
            {
                typeof(FrontendController).GetField("language", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(controller, language);
                Invoke("ToggleWorldMenu");
                yield return null; yield return null;
                var menu = root.Q("quit-root");
                Assert.That(menu, Is.Not.Null);
                var dialog = menu.Q("quit-dialog");
                Assert.That(dialog.worldBound.width, Is.EqualTo(206 * 1080f / 681).Within(.1));
                var cancel = menu.Q<Button>("cancel");
                Assert.That(root.panel.Pick(cancel.worldBound.center), Is.SameAs(cancel));
                Assert.That(menu.Contains(root.panel.Pick(new Vector2(5,5))), Is.True, "Modal must block the world outside its dialog.");
                var backdrop = cancel.Q(className:"retro-background").resolvedStyle.backgroundImage;
                Assert.That(backdrop.texture != null || backdrop.sprite != null, Is.True, "The generated USS must resolve source artwork in Addressables.");
                SavePreview("quit-" + language);
                using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = cancel; cancel.SendEvent(submit); }
                Assert.That(root.Q("quit-root"), Is.Null, "Source cancel action must dismiss the runtime menu.");
                yield return null;
            }
        }

        IEnumerator CheckCharacterPrivileges(VisualElement root, FrontendController controller)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            root.styleSheets.Add(ContentAssets.Load<StyleSheet>("ui/styles/FFTheme"));
            root.styleSheets.Add(ContentAssets.Load<StyleSheet>("ui/styles/Frontend"));
            typeof(FrontendController).GetField("frontendDialogsAsset", flags).SetValue(controller,
                AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(ContentPaths.Resolve("Assets/UI/Views/FrontendDialogs.uxml")));
            var create = root.Q<Button>("create-character");
            void Submit(Button target)
            {
                using var submit = NavigationSubmitEvent.GetPooled();
                submit.target = target;
                target.SendEvent(submit);
            }
            int requestedSlot = 0;
            bool restricted = false;
            controller.CreateCharacterRequested += (slot, playerOnly) => { requestedSlot = slot; restricted = playerOnly; };
            Submit(create);
            Assert.That(requestedSlot, Is.EqualTo(1), "Ordinary accounts go straight to creation.");
            Assert.That(restricted, Is.False);
            controller.Session.GetType().GetProperty("CanChooseCharacterPrivileges").SetValue(controller.Session, true);
            foreach (var language in new[] { "ru", "en" })
            {
                typeof(FrontendController).GetField("language", flags).SetValue(controller, language);
                requestedSlot = 0;
                Submit(create);
                yield return null;
                yield return null;
                yield return null;
                var modal = root.Q(className: "ff-frontend-dialog--privileges");
                Assert.That(requestedSlot, Is.Zero);
                Assert.That(modal.parent, Is.SameAs(UiLayers.For(root).Host(UiLayer.Dialog)));
                Assert.That(modal.worldBound, Is.EqualTo(root.worldBound));
                // The backdrop is the modal itself. Contains only checks descendants.
                Assert.That(root.panel.Pick(new Vector2(5, 5)), Is.SameAs(modal));
                foreach (string role in new[] { "ff-create-as-player", "ff-create-as-admin", "ff-cancel-privileges" })
                {
                    var button = modal.Q<Button>(className: role);
                    Assert.That(root.panel.Pick(button.worldBound.center), Is.SameAs(button));
                    Assert.That(button.text, Is.Not.Empty);
                }
                SavePreview("character-privileges-" + language);
                Submit(modal.Q<Button>(className: "ff-cancel-privileges"));
                Assert.That(requestedSlot, Is.Zero);
                Assert.That(modal.parent, Is.Null);
                Submit(create);
                yield return null;
                Submit(root.Q<Button>(className: language == "ru" ? "ff-create-as-player" : "ff-create-as-admin"));
                Assert.That(requestedSlot, Is.EqualTo(1));
                Assert.That(restricted, Is.EqualTo(language == "ru"));
                Assert.That(root.Q(className: "ff-frontend-dialog--privileges"), Is.Null);
            }
        }

        IEnumerator CheckRosterMusicLabels(VisualElement root, FrontendController controller)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var language = typeof(FrontendController).GetField("language", flags);
            var playMusic = typeof(FrontendController).GetField("playMusic", flags);
            var refresh = typeof(FrontendController).GetMethod("RefreshSelectionControls", flags);
            var button = root.Q<Button>(className: "roster-music-toggle");
            foreach (var (locale, enabled, artwork) in new[] {
                ("en", true, "musicon.png"), ("en", false, "musicoff.png"),
                ("ru", false, "musicon.png"), ("ru", true, "musicoff.png")
            })
            {
                language.SetValue(controller, locale);
                playMusic.SetValue(controller, enabled);
                refresh.Invoke(controller, new object[] { null });
                yield return null;
                Assert.That(root.Q<DropdownField>(className: "ff-character-class"), Is.Null);
                Assert.That(root.Q<DropdownField>(className: "ff-character-personality"), Is.Null);
                if (enabled) SavePreview("roster-selection-" + locale);
                var background = button.resolvedStyle.backgroundImage;
                var asset = background.sprite ? (Object)background.sprite : background.texture;
                Assert.That(AssetDatabase.GetAssetPath(asset), Is.EqualTo(
                    $"Assets/UI/Artwork/{locale}/character/selection/controls/{artwork}"),
                    $"The {locale} roster button must show the current music state (enabled: {enabled}).");
            }
        }

        void SavePreview(string name)
        {
            var previous = RenderTexture.active;
            var image = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0,0,target.width,target.height),0,0); image.Apply();
                Assert.That(image.GetPixels32().Where((_,i) => i % 64 == 0).Select(c => (c.r,c.g,c.b,c.a)).Distinct().Count(), Is.GreaterThan(20));
                Directory.CreateDirectory("Logs/NativeUiPreview");
                File.WriteAllBytes("Logs/NativeUiPreview/" + name + ".png", image.EncodeToPNG());
            }
            finally { RenderTexture.active = previous; Object.DestroyImmediate(image); }
        }

        [UnityTearDown]
        public IEnumerator Cleanup()
        {
            if (owner) Object.DestroyImmediate(owner);
            if (settings) Object.DestroyImmediate(settings);
            if (target) { target.Release(); Object.DestroyImmediate(target); }
            if (Application.isPlaying) yield return new ExitPlayMode();
        }
    }
}
