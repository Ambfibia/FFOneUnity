using System.Collections.Generic;
using System.Linq;
using FFOne.Editor;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;
using UnityEditor;

namespace FFOne.Tests
{
    public sealed class WorldSourceBindingsTests
    {
        [TestCase(true)]
        [TestCase(false)]
        public void WorldPickupsRequireOneGrantAndOneMatchingRecentDeath(bool grantFirst)
        {
            var drops = new FusionMatterDrops();
            var point = new Vector3(3, 5, 6);
            Vector3? first = grantFirst ? null : point;
            Vector3? second = grantFirst ? point : null;
            Assert.IsFalse(drops.Match(4, first, 1, out _));
            Assert.IsFalse(drops.Match(5, second, 1, out _));
            Assert.IsTrue(drops.Match(4, second, 1.1f, out var source));
            Assert.AreEqual(point, source);
            Assert.IsFalse(drops.Match(4, second, 1.2f, out _));
            Assert.IsFalse(drops.Match(4, first, 3, out _));
            drops.Clear();
            Assert.IsFalse(drops.Match(4, second, 3.1f, out _));
        }

        [Test]
        public void RaceSporeGlowFollowsPickupVisibilityAndKeepsItsOwnMaterial([NUnit.Framework.Range(1, 6)] int variant)
        {
            const string path = "Assets/Environment/Interactive/Devices/FusionRing/Prefabs/FusionRing_Assembly_";
            const string document = "{\"id\":\"race-test\",\"triggers\":[{\"kind\":\"ring\",\"node\":\"pod\"}]}";
            var root = new GameObject("Race spore fixture");
            Material instance = null;
            try
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{path}{variant:00}.prefab");
                var model = Object.Instantiate(prefab, root.transform);
                var parts = model.GetComponentsInChildren<MeshRenderer>(true);
                Assert.That(parts, Has.Length.EqualTo(3));
                var plane = parts.Single(r => r.sharedMaterial.GetFloat("_DstBlend") == (float)UnityEngine.Rendering.BlendMode.One);
                var original = plane.sharedMaterial;
                var nodes = new Dictionary<string, List<Transform>> { ["pod"] = new() { model.transform } };
                var runtime = WorldBehaviour.Attach(root, document, new(), nodes, null);
                if (plane.sharedMaterial != original) instance = plane.sharedMaterial;
                Assert.That(runtime.Errors, Is.Empty);
                var ring = WorldBehaviour.RaceRings.Single(r => r.Models.Contains(plane));
                Assert.AreEqual("race-test/pod", ring.Key);
                Assert.IsTrue(parts.All(r => !r.enabled));
                ring.Show(true);
                Assert.IsTrue(parts.All(r => r.enabled));
                var glow = plane.sharedMaterial;
                Assert.AreNotSame(original, glow);
                Assert.AreSame(original.mainTexture, glow.mainTexture);
                Assert.AreEqual((float)UnityEngine.Rendering.CullMode.Off, glow.GetFloat("_Cull"));
                Assert.AreEqual(0f, glow.GetFloat("_ZWrite"));
                Assert.AreEqual(original.GetVector("_Emission"), glow.GetVector("_Emission"));
                var floor = glow.GetVector("_AmbColor") * glow.GetFloat("_AmbientEnabled") * .2f;
                Assert.That(floor.y, Is.GreaterThan(.5f));
                Assert.That(floor.z, Is.GreaterThan(.5f));
                Assert.That(floor.x, Is.LessThan(floor.z));
                ring.Show(false);
                Assert.IsTrue(parts.All(r => !r.enabled), "Collecting a spore must also hide its additive plane.");
            }
            finally
            {
                // Edit-mode fixtures can be destroyed without invoking MonoBehaviour.OnDestroy.
                WorldBehaviour.RaceRings.RemoveAll(r => r.Models.Any(part => part && part.transform.IsChildOf(root.transform)));
                if (instance) Object.DestroyImmediate(instance);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void NanoStationAdditivePanelsPreserveRgbUnderZeroAlpha()
        {
            const string root = "Assets/Characters/NPCs/npc_nano_station";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(root + "/Prefabs/npc_nano_station.prefab");
            var materials = prefab.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials)
                .Distinct().ToArray();
            var shell = materials.Where(m => m.GetFloat("_DstBlend") != (int)UnityEngine.Rendering.BlendMode.One &&
                m.GetFloat("_ZWrite") == 1).ToArray();
            Assert.That(shell.Length, Is.EqualTo(2));
            var panels = materials.Where(m => m.GetFloat("_DstBlend") == (int)UnityEngine.Rendering.BlendMode.One &&
                    m.mainTexture.name.StartsWith("dt_cpch_gm_machine_", System.StringComparison.OrdinalIgnoreCase))
                .ToArray();
            Assert.That(panels.Length, Is.EqualTo(3));
            foreach (var material in panels)
            {
                var path = AssetDatabase.GetAssetPath(material.mainTexture);
                var importer = (TextureImporter)AssetImporter.GetAtPath(path);
                Assert.That(importer.alphaIsTransparency, Is.False, path);
                Assert.That(material.GetFloat("_SrcBlend"), Is.EqualTo((int)UnityEngine.Rendering.BlendMode.One));
                Assert.That(material.renderQueue, Is.GreaterThan(shell.Max(m => m.renderQueue)),
                    "The depth-writing glow must never draw before the shell when the camera tilts.");
            }
            var glow = materials.Where(m => m.GetFloat("_Cull") == 0 && m.GetFloat("_ZWrite") == 0).ToArray();
            Assert.That(glow.Length, Is.EqualTo(6));
            foreach (var material in glow)
            {
                Assert.That(material.GetFloat("_FFLateGlow"), Is.EqualTo(1), material.name);
                Assert.That(material.GetFloat("_OutlineCull"), Is.Zero, material.name);
            }
        }

        [Test]
        public void BarrierSurfacesJoinAcrossSlopesAndCornersButNotSeparateFloors()
        {
            var a = new WorldBarrierField.Panel(Vector3.zero, Vector3.right, 25);
            var b = new WorldBarrierField.Panel(new Vector3(40, 4, 0), Vector3.left, 25);
            var c = new WorldBarrierField.Panel(new Vector3(60, 6, 20), Vector3.forward, 25);
            var lower = new WorldBarrierField.Panel(new Vector3(-30, -185, 0), Vector3.right, 25);
            var panels = new List<WorldBarrierField.Panel> { a, b, c, lower };

            Assert.IsTrue(WorldBarrierField.FindEnd(a, a.Right, panels, out var fromA, out var neighbour));
            Assert.AreEqual(b.Emitter, neighbour.Emitter);
            Assert.IsTrue(WorldBarrierField.FindEnd(b, b.Right, panels, out var fromB, out _));
            Assert.AreEqual(new Vector3(20, 2, 0), fromA);
            Assert.AreEqual(fromA, fromB);
            Assert.IsTrue(WorldBarrierField.FindEnd(b, -b.Right, panels, out var corner, out _));
            Assert.IsTrue(WorldBarrierField.FindEnd(c, -c.Right, panels, out var reverse, out _));
            Assert.AreEqual(new Vector3(60, 5, 0), corner);
            Assert.AreEqual(corner, reverse);
            Assert.IsFalse(WorldBarrierField.FindEnd(a, -a.Right, panels, out var open, out var absent));
            Assert.AreEqual(Vector4.zero, absent.Emitter);
            Assert.AreEqual(Vector3.left * 25, open);
        }

        [TestCase("map_01_01")]
        [TestCase("map_02_04")]
        public void BarrierSurfacesKeepBlueGeneratorAndCombineWavesOnOneField(string tile)
        {
            const string key = "prefab:test:CustomAssetBundle-b4f543c102ded400fbc6f1da25d9679a#";
            var root = new GameObject("Barrier fixture");
            var nodes = new Dictionary<string, List<Transform>>();
            MeshRenderer Add(int id, string guid)
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
                var model = Object.Instantiate(prefab, root.transform).transform;
                model.localScale = Vector3.one * 0.1363362f;
                nodes.Add(key + id, new List<Transform> { model });
                return model.GetComponentInChildren<MeshRenderer>(true);
            }
            try
            {
                var body = Add(4959, "6c043132614b1ce479b2b7255049a8ad");
                var glow = Add(5531, "432aecc22ada2f747ad68723b3ebb55f");
                var field = Add(5516, "b1bb31441ab710743b40361c2b7e6798");
                const string wave = "110a6eaf767524644b4c2f5bf9f6cdc0";
                var unrelated = Add(5582, wave);
                int[] oldSurfaces = { 4890, 5514, 5515, 5517, 5518, 5519, 5520, 5521, 5529, 5530, 5645, 5646 };
                var waves = oldSurfaces.Select(id => Add(id, wave)).ToArray();
                var bodyBounds = body.bounds;
                var glowBounds = glow.bounds;
                const string emitter = "{\"effectName\":\"EPbarrier\",\"enabled\":true}";
                string document = "{\"id\":\"" + tile + "\",\"effectEmitters\":[" + emitter + "," + emitter + "]}";
                var runtime = WorldBehaviour.Attach(root, document, new(), nodes, null);

                Assert.That(runtime.Errors, Is.Empty);
                Assert.That(runtime.EffectRecords, Is.EqualTo(2));
                Assert.IsFalse(root.GetComponentsInChildren<Transform>().Any(t => t.name == "Effect EPbarrier"));
                Assert.That(waves.All(r => !r.enabled), Is.True);
                Assert.IsTrue(unrelated.enabled);
                Assert.IsTrue(body.enabled && glow.enabled);
                Assert.AreEqual(bodyBounds, body.bounds);
                Assert.AreEqual(glowBounds, glow.bounds);
                Assert.That(glow.sharedMaterial.GetVector("_Emission").z, Is.GreaterThan(0.9f));
                Assert.IsTrue(field.enabled);
                Assert.AreEqual("FFOne/InfectedZoneBarrier", field.sharedMaterial.shader.name);
                Assert.IsFalse(ShaderUtil.ShaderHasError(field.sharedMaterial.shader));
                Assert.AreEqual("InfectedZoneBarrier_Albedo", field.sharedMaterial.mainTexture.name);
                var properties = new MaterialPropertyBlock();
                field.GetPropertyBlock(properties);
                Assert.That(properties.GetVector("_Emitter").w, Is.EqualTo(16.465f).Within(.02f));
                Assert.That(field.bounds.size.x, Is.EqualTo(32.93f).Within(0.03f));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        const string Document = "{\"id\":\"fixture\",\"billboards\":[{\"node\":\"billboard-node\",\"models\":[\"published\",\"not-exported\"],\"worldMatrix\":[[1,0,0,0],[0,1,0,0],[0,0,1,0],[0,0,0,1]]}]}";
        static IEnumerable<string> AuthoredCells()
        {
            return System.IO.Directory.GetFiles(EnvironmentWorldWorkspace.TilesRoot, "CellDefinition.asset",
                System.IO.SearchOption.AllDirectories).Select(path => path.Replace('\\', '/')).OrderBy(path => path);
        }

        [TestCaseSource(nameof(AuthoredCells))]
        public void PublishedOmissionsMatchEveryAuthoredCell(string path)
        {
            var definition = AssetDatabase.LoadAssetAtPath<WorldCellDefinition>(path);
            Assert.AreEqual(1, definition.SourceBindingsVersion, definition.TileId);
            Assert.That(definition.UnpublishedModelIds, Is.EqualTo(WorldCellPublication.Calculate(definition)), definition.TileId);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void UnpublishedSourceGeometryIsReportedButAuthoredTargetDeletionRemainsAnError(bool keepAuthoredTarget)
        {
            var root=new GameObject("Source binding fixture");
            try
            {
                var definition = ScriptableObject.CreateInstance<WorldCellDefinition>();
                definition.UnpublishedModelIds = WorldSourceBindings.FindUnpublishedModels(Document, new[] { "published" }).ToArray();
                var omissions = new HashSet<string>(definition.UnpublishedModelIds);
                Object.DestroyImmediate(definition);
                Assert.That(omissions,Is.EquivalentTo(new[]{"not-exported"}));
                var bindings=new Dictionary<string,List<Transform>>();
                if(keepAuthoredTarget)
                {
                    var target=new GameObject("Authored target");target.transform.SetParent(root.transform);
                    bindings.Add("published",new List<Transform>{target.transform});
                }
                var behaviour=WorldBehaviour.Attach(root,Document,bindings,new Dictionary<string,List<Transform>>(),null,omissions);
                Assert.That(behaviour.Ready,Is.True);
                Assert.That(behaviour.SourceCoverageGaps,Is.EqualTo(1));
                Assert.That(behaviour.SourceCoverageNotes.Count,Is.EqualTo(1));
                Assert.That(behaviour.SourceCoverageNotes[0],Does.Contain("not-exported"));
                Assert.That(behaviour.Errors.Count,Is.EqualTo(keepAuthoredTarget ? 0 : 1));
                if(!keepAuthoredTarget)Assert.That(behaviour.Errors[0],Does.Contain("Missing model published"));
            }
            finally{Object.DestroyImmediate(root);}
        }
    }
}
