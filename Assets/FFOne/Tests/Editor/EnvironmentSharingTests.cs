using ContentPaths = FFOne.Content.ContentPaths;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.Editor;
using Newtonsoft.Json;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class EnvironmentSharingTests
    {
        string identity, directory, previousIndex;
        readonly List<string> createdOverrides = new();
        readonly List<string> publications = new();
        [SetUp] public void Setup()
        {
            previousIndex = File.Exists(ContentPaths.FilePath(EnvironmentSharedAssets.IndexPath)) ? File.ReadAllText(ContentPaths.FilePath(EnvironmentSharedAssets.IndexPath)) : null;
            publications.Clear();
            identity = "objects/test/__EnvironmentSharing_" + Guid.NewGuid().ToString("N");
            directory = "Assets/Resources/" + identity;
            EnvironmentLibraryBuilder.Folder(directory + "/models/a");
            EnvironmentLibraryBuilder.Folder(directory + "/models/b");
            createdOverrides.Clear();
        }
        [TearDown] public void Cleanup()
        {
            var index = AssetDatabase.LoadAssetAtPath<NativeModelCatalog>(ContentPaths.Resolve(GlbPrefabAuthoring.DefaultDestination + "/Index.asset"));
            if (index) { index.Bindings = index.Bindings.Where(b => !b.OriginalResource.StartsWith(identity + "/")).ToArray(); EditorUtility.SetDirty(index); AssetDatabase.SaveAssetIfDirty(index); }
            foreach (string path in publications.Distinct()) AssetDatabase.DeleteAsset(ContentPaths.Resolve(path));
            AssetDatabase.DeleteAsset(ContentPaths.Resolve(GlbPrefabAuthoring.ManifestRoot + "/" + identity));
            AssetDatabase.DeleteAsset(ContentPaths.Resolve(directory));
            foreach (string folder in publications.Select(Path.GetDirectoryName).Distinct())
                if (folder.Replace('\\', '/').EndsWith("/" + identity.Split('/').Last(), StringComparison.Ordinal)) AssetDatabase.DeleteAsset(ContentPaths.Resolve(folder));
            foreach (string path in createdOverrides) AssetDatabase.DeleteAsset(ContentPaths.Resolve(path));
            if (previousIndex != null) File.WriteAllText(ContentPaths.FilePath(EnvironmentSharedAssets.IndexPath), previousIndex);
            EnvironmentSharedAssets.ResetIndex();
        }
        string Fixture(string name, float extent = 1)
        {
            EnvironmentLibraryBuilder.Folder(directory + "/models/" + name);
            string path = directory + "/models/" + name + "/model.glb";
            GlbPrefabAuthoringTests.WriteFixture(path, extent);
            AssetDatabase.ImportAsset(ContentPaths.Resolve(path), ImportAssetOptions.ForceSynchronousImport);
            publications.Add(GlbPrefabAuthoring.Preflight(path).Directory);
            return path;
        }
        // Shared editable overrides are opt-in. The default variant inherits its GLB.
        void ShareOverrides(GameObject[] prefabs)
        {
            EnvironmentSharedAssets.BeginBatch();
            foreach (var prefab in prefabs)
            {
                using var scope = new PrefabUtility.EditPrefabContentsScope(AssetDatabase.GetAssetPath(prefab));
                var skin = scope.prefabContentsRoot.GetComponentInChildren<SkinnedMeshRenderer>();
                skin.sharedMesh = (Mesh)EnvironmentSharedAssets.Acquire(skin.sharedMesh, createdOverrides, out _);
                skin.sharedMaterial = (Material)EnvironmentSharedAssets.Acquire(skin.sharedMaterial, createdOverrides, out _);
            }
            EnvironmentSharedAssets.SaveIndex();
        }

        [Test] public void EqualResourcesShareAcrossModelsAndAuthoredChangesSurviveReimport()
        {
            string a = Fixture("a"), b = Fixture("b");
            var prefabs = GlbPrefabAuthoring.PublishBatch(new[] { a, b });
            ShareOverrides(prefabs);
            var first = prefabs[0].GetComponentInChildren<SkinnedMeshRenderer>();
            var second = prefabs[1].GetComponentInChildren<SkinnedMeshRenderer>();
            Assert.That(first.sharedMesh, Is.SameAs(second.sharedMesh));
            Assert.That(first.sharedMaterial, Is.SameAs(second.sharedMaterial));
            Assert.That(ContentPaths.Legacy(AssetDatabase.GetAssetPath(first.sharedMesh)), Does.StartWith(EnvironmentSharedAssets.Root));
            string meshGuid = AssetDatabase.AssetPathToGUID(ContentPaths.Resolve(ContentPaths.Legacy(AssetDatabase.GetAssetPath(first.sharedMesh))));
            first.sharedMaterial.renderQueue = 2459;
            first.sharedMesh.vertices = new[] { Vector3.zero, Vector3.right * 7, Vector3.up };
            EditorUtility.SetDirty(first.sharedMaterial); EditorUtility.SetDirty(first.sharedMesh); AssetDatabase.SaveAssets();
            var plan = GlbPrefabAuthoring.Preflight(a);
            var manifest = JsonConvert.DeserializeObject<GlbPrefabAuthoring.Manifest>(File.ReadAllText(ContentPaths.FilePath(plan.ManifestPath)));
            manifest.SourceDependencyHash = "previous importer revision";
            File.WriteAllText(ContentPaths.FilePath(plan.ManifestPath), JsonConvert.SerializeObject(manifest));
            foreach (string source in new[] { a, b }) AssetDatabase.ImportAsset(ContentPaths.Resolve(source), ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            GlbPrefabAuthoring.PublishBatch(new[] { a, b });
            Assert.That(first.sharedMaterial.renderQueue, Is.EqualTo(2459));
            Assert.That(first.sharedMesh.vertices[1].x, Is.EqualTo(7));
            Assert.That(AssetDatabase.AssetPathToGUID(ContentPaths.Resolve(ContentPaths.Legacy(AssetDatabase.GetAssetPath(first.sharedMesh)))), Is.EqualTo(meshGuid));
            Assert.That(GlbPrefabAuthoring.Preflight(a).AlreadyPublished, Is.True);
            var fresh = GlbPrefabAuthoring.Publish(Fixture("c")).GetComponentInChildren<SkinnedMeshRenderer>();
            Assert.That(fresh.sharedMesh, Is.Not.SameAs(first.sharedMesh), "An edited shared mesh must not be reused for unchanged source geometry.");
            Assert.That(Mathf.Abs(fresh.sharedMesh.vertices[1].x), Is.EqualTo(1));
            Assert.That(fresh.sharedMaterial.renderQueue, Is.Not.EqualTo(2459));
            Assert.That(first.sharedMaterial.renderQueue, Is.EqualTo(2459));
        }
        [Test] public void DifferentGeometryKeepsItsMeshWhileMaterialsAreShared()
        {
            var prefabs = GlbPrefabAuthoring.PublishBatch(new[] { Fixture("a"), Fixture("b", 3) });
            ShareOverrides(prefabs);
            var first = prefabs[0].GetComponentInChildren<SkinnedMeshRenderer>();
            var second = prefabs[1].GetComponentInChildren<SkinnedMeshRenderer>();
            Assert.That(first.sharedMesh, Is.Not.SameAs(second.sharedMesh));
            Assert.That(first.sharedMaterial, Is.SameAs(second.sharedMaterial));
        }
        [Test] public void FingerprintIgnoresNamesButKeepsMaterialAndVertexDifferences()
        {
            string source = Fixture("a");
            var material = AssetDatabase.LoadAllAssetsAtPath(ContentPaths.Resolve(source)).OfType<Material>().Single();
            var copy = Object.Instantiate(material);
            try
            {
                copy.name = "Another source name";
                Assert.That(EnvironmentSharedAssets.Fingerprint(copy), Is.EqualTo(EnvironmentSharedAssets.Fingerprint(material)));
                copy.renderQueue += 1;
                Assert.That(EnvironmentSharedAssets.Fingerprint(copy), Is.Not.EqualTo(EnvironmentSharedAssets.Fingerprint(material)));
            }
            finally { Object.DestroyImmediate(copy); }
        }
        [Test] public void FamilyGroupingOnlyStripsTheExporterVariantSuffix()
        {
            Assert.That(EnvironmentLibraryGrouping.FamilyKey("objects/furniture/bench/models/bench_variant_0002/visual"), Is.EqualTo("objects/furniture/bench/models/bench/visual"));
            Assert.That(EnvironmentLibraryGrouping.FamilyKey("objects/collections/building/models/roof_02/visual"), Is.Not.EqualTo(EnvironmentLibraryGrouping.FamilyKey("objects/collections/building/models/door_02/visual")));
        }
    }
}
