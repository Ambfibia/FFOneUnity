using System;
using System.IO;
using System.Linq;
using FFOne.Editor;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.VFX;
using UnityEngine.SceneManagement;

namespace FFOne.Tests
{
    public sealed class WorldCellAuthoringTests
    {
        [Test]
        public void ReimportAndReopenPreserveAuthoredTransformsNamesDeletionsAndAdditions()
        {
            const string id="map_98_98";
            string folder=EnvironmentWorldWorkspace.Folder(id),path=EnvironmentWorldWorkspace.ScenePath(id);
            Assert.That(Directory.Exists(folder),Is.False,"Fixture directory must not contain user work");
            // Import a saved fixture twice without saving or replacing the open scenes.
            const string fixture = "Tools/Validation/Fixtures/AuthoredCell.unity";
            Scene preview = default;
            try
            {
                EnvironmentWorldWorkspace.EnsureFolder(folder);
                File.Copy(fixture, path);
                string before = EnvironmentWorldWorkspace.Hash(fixture);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                string guid = AssetDatabase.AssetPathToGUID(path);
                Assert.That(guid, Is.Not.Empty);
                preview = EnvironmentWorldWorkspace.OpenPreview(id);
                Assert.That(preview.isLoaded, Is.True);
                EditorSceneManager.ClosePreviewScene(preview);
                preview = default;
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                preview = EnvironmentWorldWorkspace.OpenPreview(id);
                Assert.That(preview.isDirty, Is.False);
                var children = EnvironmentCellBinding.Validate(preview, id).GetComponentsInChildren<Transform>(true);
                Assert.That(children.Any(t=>t.name=="Original Imported Object"),Is.False);
                var marker=children.Single(t=>t.name=="Hand placed marker");
                Assert.That(marker.parent.name, Is.EqualTo("Authored Cell"));
                Assert.That(marker.localPosition,Is.EqualTo(new Vector3(12.25f,3,-15.75f)));
                Assert.That(Quaternion.Angle(marker.localRotation,Quaternion.Euler(5,37,0)),Is.LessThan(.001f));
                Assert.That(marker.gameObject.activeSelf,Is.False);
                Assert.That(EnvironmentWorldWorkspace.Hash(path),Is.EqualTo(before));
                Assert.That(AssetDatabase.AssetPathToGUID(path),Is.EqualTo(guid));
            }
            finally
            {
                if (preview.IsValid()) EditorSceneManager.ClosePreviewScene(preview);
                AssetDatabase.DeleteAsset(folder);
            }
        }
        [Test]
        public void MissingSceneIsNeverReconstructedFromAnImport()
        {
            var authored = EnvironmentWorldWorkspace.AuthoredTileIds();
            var published = EnvironmentWorldWorkspace.TileIds();
            Assert.Throws<FileNotFoundException>(() => EnvironmentWorldWorkspace.Open("map_99_99"));
            Assert.IsFalse(File.Exists(EnvironmentWorldWorkspace.ScenePath("map_99_99")));
            CollectionAssert.AreEqual(authored, EnvironmentWorldWorkspace.AuthoredTileIds());
            CollectionAssert.AreEqual(published, EnvironmentWorldWorkspace.TileIds());
        }
        [Test]
        public void WholeWorldHas170DistinctPublishedAuthoringScenes()
        {
            var cells = WorldTileReference.All();
            Assert.That(cells, Has.Length.EqualTo(170));
            Assert.That(cells.Select(t => t.Id), Is.Unique);
            Assert.That(cells.Select(t => t.SceneAddress), Is.Unique);
            for (int x = 0; x < 3; x++)
            for (int z = 0; z < 3; z++)
                Assert.That(cells.Select(t => t.SceneAddress), Does.Contain($"map/tiles/map_{x:00}_{z:00}/unity"));
            foreach (var tile in cells)
            {
                string path = EnvironmentWorldWorkspace.ScenePath(tile.Id);
                Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(path), Is.Not.Null, tile.Id);
                Assert.That(tile.SceneAddress, Is.EqualTo($"map/tiles/{tile.Id}/unity"), tile.Id);
                Assert.That(tile.Id, Is.EqualTo($"map_{tile.X:00}_{tile.Z:00}"));
                Assert.That(tile.Minimum.x, Is.EqualTo(tile.X * 512), tile.Id);
                Assert.That(tile.Minimum.z, Is.EqualTo(tile.Z * 512), tile.Id);
                Assert.That(tile.Maximum.x - tile.Minimum.x, Is.EqualTo(512), tile.Id);
                Assert.That(tile.Maximum.z - tile.Minimum.z, Is.EqualTo(512), tile.Id);
            }
        }

        static WorldStreamer AssertWorldRoot(Scene scene)
        {
            var stream = scene.GetComponentsInChildren<WorldStreamer>(true).Single();
            Assert.IsNull(stream.transform.parent, scene.name);
            Assert.IsFalse(PrefabUtility.IsPartOfPrefabInstance(stream.gameObject), scene.name);
            Assert.IsTrue(stream.enabled && stream.Optimized, scene.name);
            var water = scene.GetComponentsInChildren<WorldNeighborWater>(true).Single();
            Assert.AreSame(stream.gameObject, water.gameObject, scene.name);
            Assert.IsTrue(water.enabled, scene.name);
            Assert.AreSame(stream, water.Stream, scene.name);
            return stream;
        }

        [Test]
        public void ClientKeepsItsWorldInactiveUntilEntry()
        {
            var scene = EditorSceneManager.OpenPreviewScene(FrontendProject.ScenePath);
            try
            {
                var stream = AssertWorldRoot(scene);
                Assert.AreEqual("World", stream.name);
                Assert.IsFalse(stream.gameObject.activeSelf);
                Assert.IsFalse(stream.NeighborhoodOnly);
                Assert.IsNull(stream.View);
                var client = scene.GetComponentsInChildren<FrontendController>(true).Single();
                using var frontend = new SerializedObject(client);
                Assert.AreSame(stream, frontend.FindProperty("worldStreamer").objectReferenceValue);
                var lobby = scene.GetComponentsInChildren<Camera>(true).Single();
                Assert.AreSame(lobby, frontend.FindProperty("lobbyCamera").objectReferenceValue);
                var listener = lobby.GetComponent<AudioListener>();
                Assert.IsNotNull(listener);
                Assert.AreSame(listener, frontend.FindProperty("lobbyListener").objectReferenceValue);
                Assert.AreEqual(1, stream.transform.childCount);
                Assert.IsNotNull(stream.sun);
                Assert.AreSame(stream.sun.transform, stream.transform.GetChild(0));
                Assert.AreEqual(0, stream.sun.transform.childCount);
                Assert.AreEqual(LightType.Directional, stream.sun.type);
                Assert.AreEqual(CameraLayers.WorldMask, stream.sun.cullingMask);
                Assert.IsFalse(stream.sun.isActiveAndEnabled);
                Assert.IsEmpty(scene.GetComponentsInChildren<VisualEffect>(true));
                Assert.IsEmpty(scene.GetComponentsInChildren<WorldAmbientEffect>(true));
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        const string NativeScene = "Assets/Scenes/Development/NativeWorld.unity";

        [TestCase(EnvironmentWorldWorkspace.DistrictScene, 9)]
        [TestCase(EnvironmentWorldWorkspace.OverviewScene, 161)]
        [TestCase(NativeScene, 161)]
        public void DevelopmentSceneOwnsItsWorldAndCamera(string path, int expected)
        {
            var scene = EditorSceneManager.OpenPreviewScene(path);
            try
            {
                var stream = AssertWorldRoot(scene);
                Assert.IsTrue(stream.gameObject.activeSelf && stream.GetComponent<WorldViewer>());
                Assert.AreEqual(new Vector3(6374.319f, -56.4746f, 668.2039f), stream.Anchor);
                if (path == NativeScene) Assert.IsTrue(stream.GetComponent<WorldBenchmark>());
                else Assert.IsTrue(stream.GetComponent<WorldDistrictSmoke>());

                var camera = scene.GetComponentsInChildren<Camera>(true).Single();
                Assert.AreSame(camera, stream.View);
                Assert.IsFalse(PrefabUtility.IsPartOfPrefabInstance(camera.gameObject));
                Assert.IsTrue(camera.enabled && camera.gameObject.activeSelf);
                Assert.AreEqual(CameraClearFlags.Skybox, camera.clearFlags);
                Assert.IsTrue(camera.GetComponent<Skybox>().enabled);
                var projection = camera.GetComponent<WorldCameraProjection>();
                Assert.IsTrue(projection && projection.enabled);
                using var serialized = new SerializedObject(projection);
                Assert.AreSame(stream, serialized.FindProperty("stream").objectReferenceValue);
                Assert.That(stream.NeighborhoodOnly, Is.EqualTo(expected == 9));
                LifecycleTest.Invoke(stream, "Awake");
                var tiles = stream.AvailableTiles();
                Assert.That(tiles, Has.Length.EqualTo(expected));
                Assert.False(tiles.Any(tile => tile.X < 3 && tile.Z < 3));
                if (stream.NeighborhoodOnly)
                    Assert.That(tiles.Select(tile => tile.Id), Is.EquivalentTo(EnvironmentWorldWorkspace.Neighbors("map_12_01")));
                Assert.That(WorldTileReference.All(), Has.Length.EqualTo(170));
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }
    }
}
