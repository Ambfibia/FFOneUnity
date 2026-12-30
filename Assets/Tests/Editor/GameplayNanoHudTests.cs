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
