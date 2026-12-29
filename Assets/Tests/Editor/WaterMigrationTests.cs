using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Editor;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FFOne.Tests
{
    public sealed class WaterMigrationTests
    {
        sealed class Inventory
        {
            public int Water, FusionMatter, VisibleWater, VisibleFusionMatter, CollisionOnly;
        }

        [Test]
        public void TutorialAndOverworldKeepLinkedAndCollisionOnlyWater()
        {
            var totals = new Inventory();
            InspectTile("map_01_01", totals);
            InspectTile("map_05_04", totals);
            Assert.That(totals.VisibleWater, Is.Positive);
            Assert.That(totals.VisibleFusionMatter, Is.Positive);
            Assert.That(totals.CollisionOnly, Is.Positive);
        }

        [Test, Explicit("Opens all authored tiles and checks water prefab dependencies.")]
        public void AllWaterGeometryRemainsEditableAndLinked()
        {
            var totals = new Inventory();
            int count = 0;
            foreach (string tile in EnvironmentWorldWorkspace.AuthoredTileIds())
            {
                InspectTile(tile, totals);
                if (++count % 8 == 0) EditorUtility.UnloadUnusedAssetsImmediate();
            }
            // These are the minimums for the migrated content. New procedural
            // surfaces use their own generated collider and do not replace them.
            Assert.That(count, Is.GreaterThanOrEqualTo(170));
            Assert.That(totals.Water, Is.GreaterThanOrEqualTo(86));
            Assert.That(totals.FusionMatter, Is.GreaterThanOrEqualTo(65));
            Assert.That(totals.VisibleWater, Is.GreaterThanOrEqualTo(77));
            Assert.That(totals.VisibleFusionMatter, Is.GreaterThanOrEqualTo(64));
            Assert.That(totals.CollisionOnly, Is.GreaterThanOrEqualTo(10));
            Assert.That(totals.VisibleWater + totals.VisibleFusionMatter + totals.CollisionOnly,
                Is.EqualTo(totals.Water + totals.FusionMatter));
            int prefabs = 0;
            foreach (string path in WaterPrefabs())
            {
                var root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Assert.IsTrue(root, path);
                CheckRenderers(root.GetComponentsInChildren<MeshRenderer>(true), path);
                foreach (var shape in root.GetComponentsInChildren<WaterShape>(true))
                    if (shape.Shape == WaterShape.Kind.Authored && shape.TryGetComponent<MeshFilter>(out var filter))
                        CheckMesh(filter.sharedMesh, path);
                if (++prefabs % 100 == 0) EditorUtility.UnloadUnusedAssetsImmediate();
            }
            Assert.That(prefabs, Is.GreaterThanOrEqualTo(141));
            Debug.Log($"Water migration: {count} tiles, {prefabs} prefabs checked, {totals.VisibleWater} visible water, " +
                $"{totals.VisibleFusionMatter} visible Fusion Matter, {totals.CollisionOnly} collision only.");
        }

        static IEnumerable<string> WaterPrefabs()
        {
            // Find native water renderers independently of the component being
            // checked. Include all water props as some falls use a world shader.
            var materials = new HashSet<string>();
            foreach (string id in AssetDatabase.FindAssets("t:Material", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(id);
                if (path.EndsWith(".mat", StringComparison.Ordinal) && AssetDatabase.GetDependencies(path, false)
                    .Any(p => p is "Assets/Rendering/Shaders/NativeWater.shader" or "Assets/Rendering/Shaders/WaterFlow.shader"))
                    materials.Add(path);
            }
            foreach (string id in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(id);
                if (!path.EndsWith(".prefab", StringComparison.Ordinal)) continue;
                if (path.StartsWith("Assets/Environment/Water/", StringComparison.Ordinal) ||
                    AssetDatabase.GetDependencies(path, false).Any(p => materials.Contains(p) || p == "Assets/Runtime/World/WaterShape.cs"))
                    yield return path;
            }
        }

        static void InspectTile(string id, Inventory totals)
        {
            string path = EnvironmentWorldWorkspace.ScenePath(id);
            var scene = SceneManager.GetSceneByPath(path);
            bool opened = !scene.IsValid();
            if (opened) scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            else if (!scene.isLoaded || scene.isDirty) Assert.Ignore("Save or close the editing scene first: " + id);
            try
            {
                CheckRenderers(scene.GetComponentsInChildren<MeshRenderer>(true), id);
                var links = new HashSet<MeshCollider>();
                foreach (var shape in scene.GetComponentsInChildren<WaterShape>(true))
                {
                    if (shape.Shape != WaterShape.Kind.Authored) continue;
                    var collider = shape.SurfaceCollider;
                    if (!collider) continue;
                    string context = id + "/" + shape.name;
                    Assert.AreEqual(scene, collider.gameObject.scene, context);
                    Assert.IsTrue(links.Add(collider), "Duplicate water binding: " + context);
                    int layer = collider.gameObject.layer;
                    Assert.IsTrue(layer is SurfaceInfection.WaterLayer or SurfaceInfection.FusionMatterLayer, context);
                    bool toxic = layer == SurfaceInfection.FusionMatterLayer;
                    if (toxic) totals.FusionMatter++;
                    else totals.Water++;
                    CheckMesh(collider.sharedMesh, context);
                    Assert.IsTrue(collider.sharedMesh.HasPreBakeCollisionMesh(collider.convex), context);
                    if (!shape.TryGetComponent<MeshRenderer>(out var renderer))
                    {
                        Assert.AreSame(collider.gameObject, shape.gameObject, context);
                        totals.CollisionOnly++;
                        continue;
                    }
                    var material = renderer.sharedMaterial;
                    Assert.IsTrue(material && material.shader && material.shader.name == "FFOne/NativeWater", context);
                    Assert.AreEqual(toxic, material.GetFloat("_InfectionPulse") > 0, context);
                    var filter = shape.GetComponent<MeshFilter>();
                    var source = PrefabUtility.GetCorrespondingObjectFromSource(filter);
                    Assert.IsTrue(source, context);
                    CheckMesh(source.sharedMesh, context);
                    // The initial mesh is inherited. A later scene edit may
                    // detach a local copy but must never swap in another asset.
                    Assert.IsTrue(source.sharedMesh == filter.sharedMesh ||
                        string.IsNullOrEmpty(AssetDatabase.GetAssetPath(filter.sharedMesh)), context);
                    if (toxic) totals.VisibleFusionMatter++;
                    else totals.VisibleWater++;
                }
                foreach (var collider in scene.GetComponentsInChildren<MeshCollider>(true))
                {
                    if (collider.gameObject.layer is not (SurfaceInfection.WaterLayer or SurfaceInfection.FusionMatterLayer))
                        continue;
                    if (collider.TryGetComponent<WaterShape>(out var owner) && owner.Shape != WaterShape.Kind.Authored)
                    {
                        Assert.IsFalse(links.Contains(collider), id);
                        continue;
                    }
                    Assert.IsTrue(links.Contains(collider), "Missing water binding: " + id + "/" + collider.name);
                }
            }
            finally
            {
                if (opened) EditorSceneManager.CloseScene(scene, true);
            }
        }

        static void CheckRenderers(IEnumerable<MeshRenderer> renderers, string path)
        {
            foreach (var renderer in renderers)
            {
                if (!renderer.sharedMaterials.Any(m => m && m.shader && m.shader.name is "FFOne/NativeWater" or "FFOne/WaterFlow"))
                    continue;
                string context = path + "/" + renderer.name;
                var shapes = renderer.GetComponents<WaterShape>();
                Assert.AreEqual(1, shapes.Length, context);
                Assert.IsTrue(renderer.TryGetComponent<MeshFilter>(out var filter), context);
                if (shapes[0].Shape == WaterShape.Kind.Authored) CheckMesh(filter.sharedMesh, context);
            }
        }

        static void CheckMesh(Mesh mesh, string context)
        {
            Assert.IsTrue(mesh && mesh.vertexCount >= 3 && mesh.subMeshCount > 0 && mesh.GetIndexCount(0) >= 3, context);
            Assert.AreEqual(HideFlags.None, mesh.hideFlags & HideFlags.DontSave, context);
        }
    }
}
