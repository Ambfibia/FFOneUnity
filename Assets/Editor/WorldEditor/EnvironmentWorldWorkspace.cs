using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FFOne.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace FFOne.Editor
{
    public static class EnvironmentWorldWorkspace
    {
        public const string OverviewScene = "Assets/Scenes/Development/WorldOverview.unity";
        public const string DistrictScene = "Assets/Scenes/Development/WorldDistrict.unity";
        public const string WorldRoot = "Assets/World";
        public const string TilesRoot = WorldRoot + "/Tiles";

        public static string Folder(string tile)
        {
            if (!WorldTileReference.TryParse(tile, out _)) throw new ArgumentException("Invalid cell ID");
            return TilesRoot + "/" + tile;
        }
        public static string ScenePath(string tile) => Folder(tile)+"/"+tile+".unity";

        public static string[] TileIds() => WorldTileReference.All().Select(tile => tile.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray();

        // Artists can open a saved scene before publishing it. Fixtures and backup
        // scenes outside the grid or outside a tile's own folder are not world cells.
        internal static WorldTileReference[] AuthoredTiles()
        {
            var axis = Enumerable.Range(0, WorldTileReference.GridSize);
            return (from x in axis
                    from z in axis
                    where AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath(WorldTileReference.IdAt(x, z))) != null
                    select WorldTileReference.At(x, z)).ToArray();
        }

        public static string[] AuthoredTileIds() => AuthoredTiles().Select(tile => tile.Id).ToArray();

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
            var tiles = AuthoredTiles();
            var center = tiles.Single(t => t.Id == tile);
            return tiles.Where(t=>Math.Abs(t.X-center.X)<=1 && Math.Abs(t.Z-center.Z)<=1).OrderBy(t=>t.Z).ThenBy(t=>t.X).Select(t=>t.Id).ToArray();
        }
        public static void OpenNeighborhood(string tile) { foreach(string id in Neighbors(tile))Open(id);Open(tile); }
        public static void Publish(string tile)
        {
            string path = RequireScenePath(tile);
            if (!WorldTileReference.TryParse(tile, out var grid) ||
                grid.x >= WorldTileReference.GridSize || grid.y >= WorldTileReference.GridSize ||
                !AssetDatabase.LoadAssetAtPath<SceneAsset>(path))
                throw new InvalidDataException("Expected an imported world scene inside the grid: " + path);
            var counts = WorldCellPublication.Prepare(tile);
            ContentLayoutSetup.PublishWorldScene(WorldTileReference.At(grid.x, grid.y), counts.colliders == 0);
        }
    }
}
