using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FFOne.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FFOne.Editor
{
    public static class EnvironmentWorldWorkspace
    {
        public const string OverviewScene = "Assets/Scenes/Development/WorldOverview.unity";
        public const string DistrictScene = "Assets/Scenes/Development/WorldDistrict.unity";
        public const string WorldRoot = "Assets/World";
        public const string TilesRoot = WorldRoot + "/Tiles";
        public const string WorldPath = WorldRoot + "/WorldDefinition.asset";

        public static string Folder(string tile)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(tile,"^map_[0-9]{2}_[0-9]{2}$")) throw new ArgumentException("Invalid cell ID");
            return TilesRoot + "/" + tile;
        }
        public static string ScenePath(string tile) => Folder(tile)+"/"+tile+".unity";
        public static string DefinitionPath(string tile) => Folder(tile)+"/CellDefinition.asset";
        [MenuItem("FFOne/World/World Editor")]
        public static void OpenDefault() => EnvironmentWorldWorkspaceWindow.Open();
        public static void EnsureFolder(string path)
        {
            path=path.Replace('\\','/');
            if(AssetDatabase.IsValidFolder(path))return;
            EnsureFolder(Path.GetDirectoryName(path));
            AssetDatabase.CreateFolder(Path.GetDirectoryName(path).Replace('\\','/'),Path.GetFileName(path));
        }
        public static string Hash(string path)
        {
            using var sha=SHA256.Create(); using var stream=File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
        }
        // Existing scenes are authoritative, including deletions, names, overrides and bindings.
        static string RequireScenePath(string tile)
        {
            string path = ScenePath(tile);
            if (!File.Exists(path))
                throw new FileNotFoundException("Missing authored cell. Restore its scene before opening.", path);
            return path;
        }

        public static Scene OpenPreview(string tile)
        {
            return EditorSceneManager.OpenPreviewScene(RequireScenePath(tile));
        }

        public static void Open(string tile)
        {
            string path = RequireScenePath(tile);
            var scene=SceneManager.GetSceneByPath(path);
            if(!scene.IsValid() || !scene.isLoaded)scene=EditorSceneManager.OpenScene(path,OpenSceneMode.Additive);
            SceneManager.SetActiveScene(scene);
        }
        public static string[] Neighbors(string tile)
        {
            var catalog=AssetDatabase.LoadAssetAtPath<WorldCatalog>(WorldPath);var center=catalog.Tiles.Single(t=>t.Id==tile);
            return catalog.Tiles.Where(t=>Math.Abs(t.X-center.X)<=1 && Math.Abs(t.Z-center.Z)<=1).OrderBy(t=>t.Z).ThenBy(t=>t.X).Select(t=>t.Id).ToArray();
        }
        public static void OpenNeighborhood(string tile) { foreach(string id in Neighbors(tile))Open(id);Open(tile); }
        public static void Publish(string tile)
        {
            var definition=AssetDatabase.LoadAssetAtPath<WorldCellDefinition>(DefinitionPath(tile));
            if(!definition || !File.Exists(ScenePath(tile)))throw new InvalidOperationException("Create and validate a runtime cell first: "+tile);
            var open=SceneManager.GetSceneByPath(ScenePath(tile));
            if(open.IsValid() && open.isDirty)throw new InvalidOperationException("Save cell scene before publishing: "+tile);
            WorldCellPublication.Prepare(definition);
            AssetDatabase.SaveAssetIfDirty(definition);
            var catalog=AssetDatabase.LoadAssetAtPath<WorldCatalog>(WorldPath);
            catalog.Tiles.Single(t=>t.Id==tile).SceneAddress=definition.SceneAddress;
            EditorUtility.SetDirty(catalog);AssetDatabase.SaveAssetIfDirty(catalog);
        }
    }
}
