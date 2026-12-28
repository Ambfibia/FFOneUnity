using System.Linq;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class WorldStreamingTests
    {
        [Test]
        public void WaterfallSprayAndFlowKeepVertexColourAndOpacity()
        {
            const string root = "Assets/Environment/Water/Waterfalls/Waterfall/";
            foreach (string part in new[] { "E01_F", "E02_F", "E05_F_Part01", "E05_F_Part02", "E06_F_Part01", "E06_F_Part02" })
            {
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(root + "Models/Waterfall_" + part + ".glb");
                Assert.That(model, Is.Not.Null, part);
                var mesh = model.GetComponentInChildren<MeshFilter>(true).sharedMesh;
                const UnityEngine.Rendering.VertexAttribute colour = UnityEngine.Rendering.VertexAttribute.Color;
                Assert.That(mesh.GetVertexAttributeDimension(colour), Is.EqualTo(4), part);
            }
            foreach (string name in new[] { "E01F", "E02", "E02F" })
            {
                var material = AssetDatabase.LoadAssetAtPath<Material>(root + "Materials/Waterfall_" + name + ".mat");
                Assert.That(material.GetFloat("_VertexColorAD"), Is.EqualTo(1), name);
            }
        }

        [Test]
        public void PastSkyUsesMatchingCloudEdges()
        {
            var sky = AssetDatabase.LoadAssetAtPath<Material>("Assets/Environment/Sky/Materials/PastSkybox.mat");
            Assert.That(sky, Is.Not.Null);
            // The source names the sides from outside the cube. Unity views them from inside.
            var faces = new[] { ("Front", "front"), ("Left", "right"), ("Back", "back"),
                ("Right", "left"), ("Up", "top"), ("Down", "bottom") };
            foreach (var (side, image) in faces)
            {
                string slot = "_" + side + "Tex";
                var texture = sky.GetTexture(slot);
                Assert.That(texture, Is.Not.Null, slot);
                Assert.That(texture.name, Is.EqualTo(image), slot);
                Assert.That(texture.wrapModeU, Is.EqualTo(TextureWrapMode.Clamp), slot);
                Assert.That(texture.wrapModeV, Is.EqualTo(TextureWrapMode.Clamp), slot);
                Assert.That(sky.GetTextureScale(slot), Is.EqualTo(side == "Up" ? -Vector2.one : Vector2.one), slot);
                Assert.That(sky.GetTextureOffset(slot), Is.EqualTo(side == "Up" ? Vector2.one : Vector2.zero), slot);
            }
        }

        [Test]
        public void EnergyFenceDrawsOnceAfterCutoutEdgesWithoutModifyingSource()
        {
            var source = AssetDatabase.LoadAssetAtPath<Material>(
                "Assets/Environment/Infrastructure/Fences/FenceEf_MTSM/Materials/FenceEf_MTSM_04.mat");
            var cell = new WorldMaterialState.CellTextures();
            try
            {
                var fence = cell.Filter(source);
                Assert.That(fence.renderQueue, Is.EqualTo(3011));
                Assert.That(fence.GetFloat("_LateDstBlend"), Is.EqualTo(1));
                Assert.That(fence.GetFloat("_ZWrite"), Is.Zero);
                Assert.That(fence.GetShaderPassEnabled("UniversalForwardOnly"), Is.False);
                Assert.That(fence.GetShaderPassEnabled("FFCharacterOutline"), Is.True);
                Assert.That(source.GetFloat("_LateDstBlend"), Is.EqualTo(10));
            }
            finally
            {
                cell.Release();
            }
        }

        [TestCase(0, 10, true, false)]
        [TestCase(1, 10, true, true)]
        [TestCase(0, 1, false, true)]
        [TestCase(1, 1, false, true)]
        public void WorldPassesMatchShaderDiscardRules(int cutout, int destination, bool forward, bool late)
        {
            var source = new Material(Shader.Find("FFOne/NativeWorld"));
            var cell = new WorldMaterialState.CellTextures();
            try
            {
                source.SetFloat("_DepthCutout", cutout);
                source.SetFloat("_LateDstBlend", destination);
                var prepared = cell.Filter(source);
                Assert.That(cell.Filter(source), Is.SameAs(prepared));
                Assert.That(prepared.GetShaderPassEnabled("UniversalForwardOnly"), Is.EqualTo(forward));
                Assert.That(prepared.GetShaderPassEnabled("FFCharacterOutline"), Is.EqualTo(late));
                Assert.That(source.GetShaderPassEnabled("UniversalForwardOnly"), Is.True);
                Assert.That(source.GetShaderPassEnabled("FFCharacterOutline"), Is.True);
            }
            finally
            {
                cell.Release();
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void MovingViewMatchesFullCatalogIncludingOverflowAndTeleports()
        {
            var tiles = Enumerable.Range(0, 36).Select(i => new WorldTileReference
            {
                X = i % 6, Z = i / 6,
                Minimum = new Vector3(i % 6 * 512, 0, i / 6 * 512),
                Maximum = new Vector3(i % 6 * 512 + 512, 0, i / 6 * 512 + 512)
            }).ToArray();
            tiles[35].OverflowCenters = new[] { new Vector2(560, 0), new Vector2(1100, 1090) };
            var plan = new WorldTilePlan();
            foreach (float x in new[] { 0, 63.99f, 64, 64.01f, 127, 512, 1030, 1090, 3010, 0 })
            {
                var position = new Vector3(x, -70, x > 512 ? x : 0);
                foreach (float radius in new[] { 356, 496, 510, 356 })
                {
                    var expected = tiles.Select(t => (Tile: t, Distance: t.DistanceSquared(position)))
                        .Where(t => t.Distance < radius * radius)
                        .OrderBy(t => t.Distance).ThenBy(t => t.Tile.Z).ThenBy(t => t.Tile.X)
                        .Where((t, index) => index < WorldStreamer.MaximumRoots ||
                            t.Distance < WorldStreamer.LoadDistance * WorldStreamer.LoadDistance);
                    plan.Refresh(tiles, position, 0, radius);
                    CollectionAssert.AreEqual(expected.ToArray(), plan.Required, $"x={x}, radius={radius}");
                }
            }
            var replacement = new[] { tiles[35] };
            plan.Refresh(replacement, Vector3.zero, 0);
            Assert.IsEmpty(plan.Required);
        }

        [Test]
        public void SiblingPartsShareRangeOnlyWithinTheirTileAndKeepIndividualCpuLimits()
        {
            var root = new GameObject("Range test");
            var material = new Material(Shader.Find("FFOne/NativeWorld"));
            try
            {
                var tile = new GameObject("Tile");
                var other = new GameObject("Other tile");
                tile.transform.SetParent(root.transform);
                other.transform.SetParent(root.transform);
                Renderer Part(GameObject parent, int index, float end)
                {
                    var model = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    model.name = $"Part [prefab:shared:{index}]";
                    model.transform.SetParent(parent.transform);
                    model.transform.position = new Vector3(1000 + index, 10, 1000);
                    model.transform.localScale = Vector3.one * 14;
                    var renderer = model.GetComponent<Renderer>();
                    renderer.sharedMaterial = material;
                    WorldObjectRange.Attach(model, end);
                    return renderer;
                }

                var first = Part(tile, 0, 0);
                var second = Part(tile, 1, 120);
                var separate = Part(other, 0, 0);
                WorldObjectRange.FinalizeTile(tile);
                WorldObjectRange.FinalizeTile(other);
                var driver = tile.GetComponent<WorldObjectRange>();
                var neighbor = other.GetComponent<WorldObjectRange>();
                var block = new MaterialPropertyBlock();
                first.GetPropertyBlock(block);
                Vector4 range = block.GetVector("_FFObjectRange");
                Assert.AreEqual(WorldObjectRange.DefaultHorizon, range.w);
                second.GetPropertyBlock(block);
                Assert.AreEqual(range, block.GetVector("_FFObjectRange"));
                var center = new Vector3(range.x, range.y, range.z);
                driver.UpdateResidency(center + Vector3.right * 120, true);
                Assert.IsFalse(first.forceRenderingOff);
                Assert.IsTrue(second.forceRenderingOff);
                var far = center + Vector3.right * range.w;
                driver.UpdateResidency(far, true);
                neighbor.UpdateResidency(far, true);
                Assert.IsTrue(first.forceRenderingOff);
                driver.SetHorizon(512, 5);
                driver.UpdateResidency(far, false);
                Assert.IsFalse(first.forceRenderingOff);
                Assert.IsTrue(second.forceRenderingOff);
                Assert.IsTrue(separate.forceRenderingOff);

                WorldObjectRange.MarkDynamic(first.transform);
                driver.UpdateResidency(far + Vector3.right * 500, true);
                Assert.IsFalse(first.forceRenderingOff);
                Assert.IsFalse(second.forceRenderingOff);
                second.GetPropertyBlock(block);
                Assert.AreEqual(Vector4.zero, block.GetVector("_FFObjectRange"));
                Assert.IsTrue(separate.forceRenderingOff);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(material);
            }
        }
    }
}
