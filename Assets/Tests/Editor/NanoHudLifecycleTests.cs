using System.Reflection;
using FFOne.Content;
using FFOne.UI;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class NanoHudLifecycleTests
    {
        sealed class ClosedHost : VisualElement
        {
            public override VisualElement contentContainer => null;
        }

        static VisualElement HudView()
        {
            var template = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/UI/Views/Retrobution/GameplayNanoHud.uxml");
            return FFView.InstantiateRoot<VisualElement>(template);
        }

        static int StageCount => Resources.FindObjectsOfTypeAll<GameplayNanoRenderStage>().Length;

        [Test]
        public void FailedHudConstructionLeavesNoStageOrViewAndCanBeRetried()
        {
            int before = StageCount;
            var parent = new VisualElement();
            var catalog = new GameplayUiCatalog();
            var broken = HudView();
            broken.Q<Label>("weapon-battery-count").RemoveFromHierarchy();
            var error = Assert.Throws<System.InvalidOperationException>(() => new GameplayNanoHudController(parent, broken, catalog));
            StringAssert.Contains("weapon-battery-count", error.Message);
            Assert.AreEqual(before, StageCount);
            Assert.Zero(parent.childCount);

            var view = HudView();
            Assert.Throws<System.InvalidOperationException>(() => new GameplayNanoHudController(new ClosedHost(), view, catalog));
            Assert.IsNull(view.parent);
            Assert.AreEqual(before, StageCount);

            for (int i = 0; i < 2; i++)
            {
                using (var hud = new GameplayNanoHudController(parent, HudView(), catalog))
                {
                    Assert.AreEqual(before + 1, StageCount);
                    Assert.AreSame(parent, hud.View.parent);
                }
                Assert.AreEqual(before, StageCount);
                Assert.Zero(parent.childCount);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void DestroyingPreviewReleasesNanoTextureAndPendingModel(bool closeScene)
        {
            var stage = GameplayNanoRenderStage.CreateJournalStage();
            var scene = stage.gameObject.scene;
            var target = new Image();
            var texture = new RenderTexture(16, 16, 0);
            try
            {
                stage.Bind(0, target, "characters/nanos/nano_buttercup/nano_buttercup", 0);
                var slots = (System.Array)typeof(GameplayNanoRenderStage)
                    .GetField("slots", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(stage);
                var slot = slots.GetValue(0);
                var request = (NativeModelAssets.Request)slot.GetType().GetField("Request").GetValue(slot);
                Assert.NotNull(request);
                // Simulate an existing portrait and a second model awaiting its prefab on the same stage.
                stage.Bind(1, target, null, 0);
                slot = slots.GetValue(1);
                slot.GetType().GetField("Texture").SetValue(slot, texture);
                target.image = texture;
                if (closeScene) UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
                else Object.DestroyImmediate(stage.gameObject);
                Assert.False(texture);
                Assert.IsNull(target.image);
                Assert.True((bool)typeof(NativeModelAssets.Request)
                    .GetField("disposed", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(request));
            }
            finally
            {
                if (scene.IsValid()) UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
                if (texture) { texture.Release(); Object.DestroyImmediate(texture); }
            }
        }

        [Test]
        public void PausedStageReleasesPendingRequestAndLoadsOnlyLatestBindingOnResume()
        {
            var owner = new GameObject("Nano stage");
            var stage = owner.AddComponent<GameplayNanoRenderStage>();
            try
            {
                var slots = (System.Array)typeof(GameplayNanoRenderStage)
                    .GetField("slots", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(stage);
                var slot = slots.GetValue(0);
                NativeModelAssets.Request Request() =>
                    (NativeModelAssets.Request)slot.GetType().GetField("Request").GetValue(slot);
                var target = new Image();
                stage.Bind(0, target, "characters/nanos/first", 0);
                var first = Request();
                Assert.NotNull(first);
                stage.enabled = false;
                LifecycleTest.Invoke(stage, "OnDisable");
                Assert.IsNull(Request());
                Assert.True((bool)typeof(NativeModelAssets.Request)
                    .GetField("disposed", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(first));
                stage.Bind(0, target, "characters/nanos/second", 0);
                Assert.IsNull(Request());
                stage.enabled = true;
                LifecycleTest.Invoke(stage, "OnEnable");
                var latest = Request();
                Assert.NotNull(latest);
                Assert.AreNotSame(first, latest);
                Assert.AreEqual("characters/nanos/second", slot.GetType().GetField("Resource").GetValue(slot));
                stage.Bind(0, target, "characters/nanos/second", .1f);
                Assert.AreSame(latest, Request());
            }
            finally { stage.Dispose(); }
        }
    }
}
