using FFOne.Content;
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
        public void TallNanoIdlesStayInsideTheSquarePortrait()
        {
            var catalog = GameplayUiCatalog.Load();
            var baked = new Mesh();
            try
            {
                foreach (int id in new[] { 6, 55, 60, 67, 68 })
                {
                    string resource = catalog.Nano(id).NanoModelResource;
                    var model = Object.Instantiate(NativeModelAssets.Load(resource));
                    try
                    {
                        var animation = model.GetComponentInChildren<Animation>();
                        var position = GameplayNanoRenderStage.FitPortrait(model, animation, model.GetComponentsInChildren<Renderer>(true));
                        var toCamera = Matrix4x4.TRS(model.transform.position + position,
                            Quaternion.LookRotation(Quaternion.Euler(-10, 0, 0) * Vector3.back), Vector3.one).inverse;
                        var skins = model.GetComponentsInChildren<SkinnedMeshRenderer>();
                        float maxSlope = 0;
                        foreach (AnimationState idle in animation)
                        {
                            if (!idle.name.StartsWith("stand", System.StringComparison.OrdinalIgnoreCase)) continue;
                            for (int i = 0; i < 16; i++)
                            {
                                idle.clip.SampleAnimation(model, idle.length * i / 16);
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
                        Assert.That(maxSlope, Is.InRange(.01f, Mathf.Tan(22.5f * Mathf.Deg2Rad)), resource);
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
}
