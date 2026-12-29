using System;
using System.IO;
using System.Linq;
using FFOne.Editor;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class EnvironmentCompoundTests
    {
        string directory;
        [SetUp] public void Setup() { directory = "Assets/__CompoundTest_" + Guid.NewGuid().ToString("N"); EnvironmentWorldWorkspace.EnsureFolder(directory); }
        [TearDown] public void Cleanup() { AssetDatabase.DeleteAsset(directory); }
        [Test] public void ConnectingNestedPartsPreservesObjectReferencesWorldPoseAndOverrides()
        {
            var template = new GameObject("model"); template.AddComponent<BoxCollider>();
            var nested = PrefabUtility.SaveAsPrefabAsset(template, directory + "/part.prefab"); Object.DestroyImmediate(template);
            var original = new GameObject("whole");
            var visual = (GameObject)PrefabUtility.InstantiatePrefab(nested); visual.name = "visual_000"; visual.transform.SetParent(original.transform);
            var collision = new GameObject("collision_001"); collision.transform.SetParent(original.transform); collision.AddComponent<BoxCollider>();
            var definition = original.AddComponent<EnvironmentCompound>();
            definition.Key = "fixture";
            definition.Parts = new[] { new EnvironmentCompound.Part { Role = "visual", Target = visual.transform }, new EnvironmentCompound.Part { Role = "collision", Target = collision.transform } };
            var prefab = PrefabUtility.SaveAsPrefabAsset(original, directory + "/whole.prefab"); Object.DestroyImmediate(original);
            var instance = new GameObject("authored");
            try
            {
                instance.transform.SetPositionAndRotation(new Vector3(1927, -57, 3012), Quaternion.Euler(0, 138, 0));
                var child = (GameObject)PrefabUtility.InstantiatePrefab(nested); child.name = "visual_000"; child.transform.SetParent(instance.transform, false);
                child.transform.localPosition = new Vector3(1, 2, 3); child.GetComponent<BoxCollider>().enabled = false;
                var col = new GameObject("collision_001"); col.transform.SetParent(instance.transform, false); col.AddComponent<BoxCollider>().size = new Vector3(4, 5, 6);
                var parts = new[] { child.transform, col.transform }; var matrices = parts.Select(p => p.localToWorldMatrix).ToArray();
                EnvironmentCompoundBuilder.Connect(instance, prefab, parts, new[] { "source visual", "source collision" }, matrices);
                var compound = instance.GetComponent<EnvironmentCompound>();
                Assert.That(compound.Key, Is.EqualTo("fixture"));
                CollectionAssert.AreEqual(parts, compound.Parts.Select(p => p.Target));
                for (int i = 0; i < parts.Length; i++)
                    for (int j = 0; j < 16; j++)
                        Assert.That(parts[i].localToWorldMatrix[j], Is.EqualTo(matrices[i][j]).Within(.002f));
                Assert.That(child.GetComponent<BoxCollider>().enabled, Is.False);
                Assert.That(col.GetComponent<BoxCollider>().size, Is.EqualTo(new Vector3(4, 5, 6)));
                Assert.That(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(instance), Is.EqualTo(directory + "/whole.prefab"));
                Assert.That(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(child), Is.EqualTo(directory + "/part.prefab"));
            }
            finally { Object.DestroyImmediate(instance); }
        }
        const string Truck = "GarageTruck_SLSY_Assembly_03";

        static string PrefabName(EnvironmentCompound compound) =>
            Path.GetFileNameWithoutExtension(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(compound.gameObject));

        [TestCase(Truck, 5)]
        [TestCase("GreatMachine_CPCH_01_Assembly_02", 56)]
        public void SavedTruckAndMachineBuildingKeepTheirPartsAndCollider(string prefabName, int visualCount)
        {
            EnvironmentCellBinding.Read("map_03_05", cell =>
            {
                var compounds = cell.GetComponentsInChildren<EnvironmentCompound>(true);
                var group = compounds.Single(g => PrefabName(g) == prefabName);
                Assert.That(group.Key, Is.Not.Empty);
                Assert.That(group.Key, Is.EqualTo(PrefabUtility.GetCorrespondingObjectFromSource(group).Key));
                Assert.That(group.Parts.Count(p => p.Role == "visual"), Is.EqualTo(visualCount));
                Assert.True(group.Parts.All(p => p.Target && p.Target.IsChildOf(group.transform)));
                var collision = group.Parts.Single(p => p.Role == "collision").Target.GetComponent<MeshCollider>();
                Assert.True(collision && collision.enabled && collision.sharedMesh);
                if (prefabName == Truck)
                {
                    var cargoPosition = new Vector3(1926.8269f, -53.313084f, 3009.9646f);
                    var cargo = compounds.Single(g => Vector3.Distance(g.transform.position, cargoPosition) < .001f &&
                        PrefabName(g) == "Box_SLSY_00_Assembly_03");
                    var box = cargo.Parts.Single(p => p.Role == "visual").Target;
                    Assert.True(box.IsChildOf(cargo.transform));
                    Assert.False(box.IsChildOf(group.transform));
                    Assert.That(cargo.transform.IsChildOf(group.transform), Is.False, "Nearby cargo belongs to a separate object.");
                    Assert.That(Vector3.Distance(group.transform.position,
                        new Vector3(1927.5951f, -57.0351f, 3012.1658f)), Is.LessThan(.001f));
                }
                return true;
            });
        }
        [Test] public void AcceptedScaleAndHeightRepairsTakePrecedenceOverOriginalBadTransforms()
        {
            var root = Matrix4x4.TRS(new Vector3(100, -69, 200), Quaternion.Euler(0, 135, 0), Vector3.one * 1.22f);
            var local = new[] { Matrix4x4.Scale(Vector3.one * 42.7f), Matrix4x4.Scale(Vector3.one * 52.094f) };
            var corrected = Matrix4x4.TRS(new Vector3(100, -51, 200), Quaternion.Euler(0, 135, 0), Vector3.one * 1.22f);
            var result = EnvironmentCompoundBuilder.ApplyAcceptedTransforms(root, local, new[] { corrected, corrected }, out var parts);
            Assert.That(Vector3.Distance(result.GetColumn(3), corrected.GetColumn(3)), Is.LessThan(.001f));
            for (int p = 0; p < parts.Length; p++)
                for (int i = 0; i < 16; i++) Assert.That(Mathf.Abs((result * parts[p])[i] - corrected[i]), Is.LessThan(.001f));
            Assert.That(parts[0].lossyScale.x, Is.EqualTo(1).Within(.001f));
        }
        [Test] public void EmptyLegacyQuaternionPreservesTranslationAndScaleWithoutLoggingErrors()
        {
            var matrix = EnvironmentCompoundBuilder.Matrix(new[] { new EnvironmentCompoundBuilder.Pose {
                Position = new[] { 1f, 2f, 3f }, Rotation = new float[4], Scale = new[] { 2f, 2f, 2f } } });
            Assert.That(matrix, Is.EqualTo(Matrix4x4.TRS(new Vector3(1, 2, 3), Quaternion.identity, Vector3.one * 2)));
        }
    }
}
