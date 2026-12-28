using System;
using System.IO;
using FFOne.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class EnvironmentSharingTests
    {
        [TestCase(1f)]
        [TestCase(3f)]
        public void ExplicitSharedOverridesSurviveSourceReimport(float extent)
        {
            string folder = "Assets/__SharedEnvironment_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(folder));
            try
            {
                string source = folder + "/Source.glb";
                GlbPrefabAuthoringTests.WriteFixture(source);
                AssetDatabase.ImportAsset(source, ImportAssetOptions.ForceSynchronousImport);
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(source);
                var firstMesh = Object.Instantiate(model.GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh);
                var material = Object.Instantiate(model.GetComponentInChildren<SkinnedMeshRenderer>().sharedMaterial);
                AssetDatabase.CreateAsset(firstMesh, folder + "/Mesh.asset");
                AssetDatabase.CreateAsset(material, folder + "/Material.mat");
                var secondMesh = firstMesh;
                if (extent != 1)
                {
                    secondMesh = Object.Instantiate(firstMesh);
                    secondMesh.vertices = new[] { Vector3.zero, Vector3.right * extent, Vector3.up };
                    AssetDatabase.CreateAsset(secondMesh, folder + "/Second.asset");
                }
                void Save(string name, Mesh mesh)
                {
                    var instance = (GameObject)PrefabUtility.InstantiatePrefab(model);
                    try
                    {
                        var renderer = instance.GetComponentInChildren<SkinnedMeshRenderer>();
                        renderer.sharedMesh = mesh;
                        renderer.sharedMaterial = material;
                        PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
                        PrefabUtility.SaveAsPrefabAsset(instance, folder + "/" + name + ".prefab");
                    }
                    finally { Object.DestroyImmediate(instance); }
                }
                Save("A", firstMesh);
                Save("B", secondMesh);
                string meshGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(firstMesh));
                firstMesh.vertices = new[] { Vector3.zero, Vector3.right * 7, Vector3.up };
                material.renderQueue = 2459;
                EditorUtility.SetDirty(firstMesh);
                EditorUtility.SetDirty(material);
                AssetDatabase.SaveAssetIfDirty(firstMesh);
                AssetDatabase.SaveAssetIfDirty(material);
                AssetDatabase.ImportAsset(source, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                SkinnedMeshRenderer Load(string name) => AssetDatabase.LoadAssetAtPath<GameObject>(folder + "/" + name + ".prefab")
                    .GetComponentInChildren<SkinnedMeshRenderer>();
                var first = Load("A");
                var second = Load("B");
                Assert.That(first.sharedMaterial, Is.SameAs(second.sharedMaterial));
                Assert.That(first.sharedMaterial.renderQueue, Is.EqualTo(2459));
                Assert.That(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(first.sharedMesh)), Is.EqualTo(meshGuid));
                Assert.That(first.sharedMesh.vertices[1].x, Is.EqualTo(7));
                Assert.That(first.sharedMesh == second.sharedMesh, Is.EqualTo(extent == 1));
                Assert.That(second.sharedMesh.vertices[1].x, Is.EqualTo(extent == 1 ? 7 : extent));
                var imported = AssetDatabase.LoadAssetAtPath<GameObject>(source).GetComponentInChildren<SkinnedMeshRenderer>();
                Assert.That(imported.sharedMesh, Is.Not.SameAs(first.sharedMesh));
                Assert.That(Mathf.Abs(imported.sharedMesh.vertices[1].x), Is.EqualTo(1));
                Assert.That(imported.sharedMaterial.renderQueue, Is.Not.EqualTo(2459));
            }
            finally
            {
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test] public void FamilyGroupingOnlyStripsTheExporterVariantSuffix()
        {
            Assert.That(EnvironmentLibraryGrouping.FamilyKey("objects/furniture/bench/models/bench_variant_0002/visual"), Is.EqualTo("objects/furniture/bench/models/bench/visual"));
            Assert.That(EnvironmentLibraryGrouping.FamilyKey("objects/collections/building/models/roof_02/visual"), Is.Not.EqualTo(EnvironmentLibraryGrouping.FamilyKey("objects/collections/building/models/door_02/visual")));
        }
    }
}
