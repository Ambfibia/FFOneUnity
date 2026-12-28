using System;
using System.IO;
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
                var children = preview.GetRootGameObjects().Single(r => r.name == "Authored Cell")
                    .GetComponentsInChildren<Transform>(true);
                Assert.That(children.Any(t=>t.name=="Original Imported Object"),Is.False);
                var marker=children.Single(t=>t.name=="Hand placed marker");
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
            string before = EnvironmentWorldWorkspace.Hash(EnvironmentWorldWorkspace.WorldPath);
            Assert.Throws<FileNotFoundException>(() => EnvironmentWorldWorkspace.Open("map_99_99"));
            Assert.IsFalse(File.Exists(EnvironmentWorldWorkspace.ScenePath("map_99_99")));
            Assert.That(EnvironmentWorldWorkspace.Hash(EnvironmentWorldWorkspace.WorldPath),Is.EqualTo(before));
        }
        [Test]
        public void WholeWorldHas170DistinctPublishedAuthoringScenes()
        {
            var catalog=AssetDatabase.LoadAssetAtPath<WorldCatalog>(EnvironmentWorldWorkspace.WorldPath);
            Assert.That(catalog.Tiles.Length,Is.EqualTo(170));
            Assert.That(catalog.Tiles.Select(t=>t.SceneAddress).Distinct().Count(),Is.EqualTo(170));
            foreach(var tile in catalog.Tiles)
            {
                var definition=AssetDatabase.LoadAssetAtPath<WorldCellDefinition>(EnvironmentWorldWorkspace.DefinitionPath(tile.Id));
                Assert.That(definition,Is.Not.Null,tile.Id);
                Assert.That(tile.SceneAddress,Is.EqualTo("ffone/"+AssetDatabase.AssetPathToGUID(EnvironmentWorldWorkspace.ScenePath(tile.Id))),tile.Id);
                Assert.That(definition.SceneAddress,Is.EqualTo(tile.SceneAddress));
                Assert.That(definition.TileId, Is.EqualTo(tile.Id));
                Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(EnvironmentWorldWorkspace.ScenePath(tile.Id)), Is.Not.Null);
            }
        }
        [Test]
        public void EntryDistrictHasNineExplicitSceneAddressesAndLocalBounds()
        {
            var catalog=AssetDatabase.LoadAssetAtPath<WorldCatalog>(EnvironmentWorldWorkspace.WorldPath);
            var ids=EnvironmentWorldWorkspace.Neighbors("map_12_01");Assert.That(ids.Length,Is.EqualTo(9));
            foreach(string id in ids)
            {
                var cell=AssetDatabase.LoadAssetAtPath<WorldCellDefinition>(EnvironmentWorldWorkspace.DefinitionPath(id));
                Assert.That(cell,Is.Not.Null,id);
                Assert.That(cell.SceneAddress,Is.EqualTo("ffone/"+AssetDatabase.AssetPathToGUID(EnvironmentWorldWorkspace.ScenePath(id))));
                Assert.That(catalog.Tiles.Single(t=>t.Id==id).SceneAddress,Is.EqualTo(cell.SceneAddress));
                Assert.That(cell.Maximum.x-cell.Minimum.x,Is.EqualTo(512));
                Assert.That(cell.Maximum.z-cell.Minimum.z,Is.EqualTo(512));
            }
        }
    }
}
