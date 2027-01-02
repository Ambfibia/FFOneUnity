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
    public sealed class PlacementHierarchyTests
    {
        static readonly WorldTileReference Tile = WorldTileReference.At(0, 0);
        static readonly Vector3 Target = new(116.25f, -23.5f, 347.75f);
        Scene scene;
        int undoGroup;

        [SetUp]
        public void OpenCell()
        {
            string path = EnvironmentWorldWorkspace.ScenePath(Tile.Id);
            if (SceneManager.GetSceneByPath(path).IsValid())
                Assert.Ignore("Тестовый участок открыт пользователем.");
            // Exercise the real cell ownership checks. Only this test's additive scene is ever closed.
            scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            Undo.IncrementCurrentGroup();
            undoGroup = Undo.GetCurrentGroup();
            EnvironmentCellBinding.Validate(scene, Tile.Id);
        }

        [TearDown]
        public void CloseWithoutSaving()
        {
            if (!scene.IsValid()) return;
            try { Undo.RevertAllDownToGroup(undoGroup); }
            finally { EditorSceneManager.CloseScene(scene, true); }
        }

        static EnvironmentLibrary.Entry Entry(string category) =>
            EnvironmentLibraryBuilder.Load().Entries.First(e => e.Category == category);

        static GameObject Prefab(EnvironmentLibrary.Entry entry) =>
            AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(PlacementLibrary.PrefabGuid(entry)));

        Transform Branch(string name)
        {
            var root = scene.GetRootGameObjects().SingleOrDefault(candidate => candidate.name == name);
            return root ? root.transform : null;
        }

        [TestCase("Architecture/Columns", "Environment")]
        [TestCase("Technical/Collision", "Collision")]
        public void DropPreservesSceneRootsPrefabAndExistingBranch(string category, string branch)
        {
            var entry = Entry(category);
            var prefab = Prefab(entry);
            var roots = scene.GetRootGameObjects();
            Assert.Greater(roots.Length, 1);
            var parent = Branch(branch);
            var transforms = scene.GetComponentsInChildren<Transform>(true);
            var renderers = scene.GetComponentsInChildren<Renderer>(true);
            var colliders = scene.GetComponentsInChildren<Collider>(true);
            var active = SceneManager.GetActiveScene();
            int count = parent.childCount;
            var instance = PlacementHierarchy.Place(scene, Tile.Id, entry, prefab, Target);
            Assert.AreEqual(active, SceneManager.GetActiveScene());
            Assert.AreEqual(scene, instance.scene);
            CollectionAssert.AreEqual(roots, scene.GetRootGameObjects());
            Assert.AreEqual(parent, instance.transform.parent);
            Assert.AreEqual(instance, Selection.activeGameObject);
            Assert.AreEqual(count + 1, parent.childCount);
            Assert.AreEqual(Target, instance.transform.position);
            Assert.AreEqual(prefab.transform.localScale, instance.transform.localScale);
            Assert.AreEqual(prefab, PrefabUtility.GetCorrespondingObjectFromSource(instance));
            void AssertOnlyPrefabAdded<T>(T[] before) where T : Component
            {
                var added = instance.GetComponentsInChildren<T>(true);
                CollectionAssert.AreEqual(prefab.GetComponentsInChildren<T>(true).Select(c => c.GetType()),
                    added.Select(c => c.GetType()));
                CollectionAssert.AreEquivalent(before.Concat(added), scene.GetComponentsInChildren<T>(true));
            }
            AssertOnlyPrefabAdded(transforms);
            AssertOnlyPrefabAdded(renderers);
            AssertOnlyPrefabAdded(colliders);
            Assert.AreEqual(scene, EnvironmentCellBinding.Validate(scene, Tile.Id));
            Assert.IsTrue(scene.isDirty);
            Undo.RevertAllDownToGroup(undoGroup);
            Assert.AreEqual(count, parent.childCount);
            CollectionAssert.AreEqual(transforms, scene.GetComponentsInChildren<Transform>(true));
            CollectionAssert.AreEqual(renderers, scene.GetComponentsInChildren<Renderer>(true));
            CollectionAssert.AreEqual(colliders, scene.GetComponentsInChildren<Collider>(true));
        }

        [Test]
        public void PlacementHitsTheNativeGroundInTheSelectedScene()
        {
            var terrain = scene.RequireTerrain(out var collider);
            var data = terrain.terrainData;
            var center = terrain.GetPosition() + data.size * .5f;
            var world = new List<PlacementLocation> { new(Tile) };
            Physics.SyncTransforms();
            var ray = new Ray(center + Vector3.up * (data.size.y + 1), Vector3.down);
            Assert.IsTrue(PlacementWindow.FindSurface(ray, world, scene, out var hit));
            Assert.AreSame(collider, hit.collider);
            Assert.That(hit.point.y, Is.EqualTo(terrain.GetPosition().y + data.GetInterpolatedHeight(.5f, .5f)).Within(.01f));

            collider.enabled = false;
            Assert.Throws<System.IO.InvalidDataException>(() => EnvironmentCellBinding.Validate(scene, Tile.Id));
        }

        [Test]
        public void WorldUsesNearestHitCellAndInstanceStaysOnItsOwnMap()
        {
            var neighborTile = WorldTileReference.At(0, 1);
            string path = EnvironmentWorldWorkspace.ScenePath(neighborTile.Id);
            if (SceneManager.GetSceneByPath(path).IsValid()) Assert.Ignore("Соседний участок открыт пользователем.");
            var neighbor = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            try
            {
                var world = new List<PlacementLocation>
                {
                    new(Tile),
                    new(neighborTile)
                };
                var origin = new Vector3(10, 30000, 50);
                var ray = new Ray(origin, Vector3.down);
                void Surface(Scene owner, int distance, bool trigger = false)
                {
                    var target = ObjectFactory.CreateGameObject(owner, HideFlags.None, "Test surface");
                    target.transform.position = ray.GetPoint(distance);
                    target.AddComponent<BoxCollider>().isTrigger = trigger;
                }
                EnvironmentCellBinding.Validate(neighbor, neighborTile.Id);
                Surface(scene, 1, true);
                Surface(neighbor, 4);
                Surface(scene, 8);
                Physics.SyncTransforms();
                Assert.True(PlacementWindow.FindSurface(ray, world, default, out var hit));
                Assert.AreEqual(neighbor, hit.collider.gameObject.scene);
                Assert.True(PlacementWindow.FindSurface(ray, world, scene, out hit));
                Assert.AreEqual(scene, hit.collider.gameObject.scene);
                Assert.AreEqual(7.5f, hit.distance, .01f);
                Assert.False(PlacementWindow.FindSurface(new Ray(origin, Vector3.up), world, default, out _));
                world.Clear();
                Assert.False(PlacementWindow.FindSurface(ray, world, default, out _));
            }
            finally { EditorSceneManager.CloseScene(neighbor, true); }
        }

        [Test]
        public void RecreatedContainerAndPrefabShareAnUndoGroup()
        {
            int rootCount = scene.rootCount;
            var previous = Branch("Environment");
            previous.name = "Previous environment";
            var entry = Entry("Architecture/Columns");
            var instance = PlacementHierarchy.Place(scene, Tile.Id, entry, Prefab(entry), Target);
            Assert.AreEqual(Branch("Environment"), instance.transform.parent);
            Assert.AreEqual(rootCount + 1, scene.rootCount);
            // Undo only the placement, leaving the previous branch and any older editor history alone.
            Undo.PerformUndo();
            Assert.IsFalse(instance);
            Assert.IsFalse(Branch("Environment"));
            Assert.AreEqual(rootCount, scene.rootCount);
            Assert.IsTrue(previous);
            Undo.PerformRedo();
            Assert.AreEqual(Target, Branch("Environment").GetChild(0).position);
        }

        [Test]
        public void RejectsWrongTileOrAssetWithoutTouchingScene()
        {
            var entry = Entry("Architecture/Columns");
            var prefab = Prefab(entry);
            bool originalDirty = scene.isDirty;
            Assert.Throws<InvalidOperationException>(() =>
                PlacementHierarchy.Place(scene, "map_12_01", entry, prefab, Target));
            Assert.Throws<InvalidOperationException>(() =>
                PlacementHierarchy.Place(scene, Tile.Id, Entry("Technical/Collision"), prefab, Target));
            Assert.AreEqual(originalDirty, scene.isDirty);
        }
    }
}
