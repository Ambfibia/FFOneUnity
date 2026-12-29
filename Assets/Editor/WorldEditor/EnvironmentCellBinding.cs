using System;
using System.IO;
using System.Linq;
using FFOne.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FFOne.Editor
{
    public static class EnvironmentCellBinding
    {
        // Inspect the saved scene in isolation, including prefab overrides. Never
        // close, save or switch the designer's currently open scenes.
        public static T Read<T>(string tile, Func<Scene, T> inspect)
        {
            string path = EnvironmentWorldWorkspace.ScenePath(tile);
            var active = SceneManager.GetSceneByPath(path);
            if (active.IsValid() && active.isDirty)
                throw new InvalidOperationException("Save the cell before publication: " + tile);
            var scene = EnvironmentWorldWorkspace.OpenPreview(tile);
            try
            {
                return inspect(Validate(scene, tile));
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        public static void ReadAll(Action<Scene> inspect)
        {
            int count = 0;
            foreach (string tile in EnvironmentWorldWorkspace.TileIds())
            {
                Read(tile, cell =>
                {
                    inspect(cell);
                    return true;
                });
                if (++count % 8 == 0) EditorUtility.UnloadUnusedAssetsImmediate();
            }
        }

        public static Scene Validate(Scene scene, string tile)
        {
            if (!scene.IsValid() || !scene.isLoaded || scene.name != tile ||
                scene.path != EnvironmentWorldWorkspace.ScenePath(tile))
                throw new InvalidDataException("Invalid cell scene or path: " + tile);
            var roots = scene.GetRootGameObjects();
            if (!roots.Any(root => root.activeSelf))
                throw new InvalidDataException("Cell has no active roots: " + tile);
            // A new scene can be inspected before it has a surface or a streaming entry.
            if (scene.GetComponentInChildren<Terrain>(true) || scene.GetComponentInChildren<TerrainCollider>(true) ||
                WorldTileReference.TryParse(tile, out var grid) && WorldTileReference.Published(grid.x, grid.y))
                scene.RequireTerrain(out _);
            WorldCellPublication.ValidateObjects(scene);

            foreach (var transform in scene.GetComponentsInChildren<Transform>(true))
            {
                if (GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(transform.gameObject) != 0)
                    throw new InvalidDataException($"Missing script in {tile} on {transform.name}");
                if (PrefabUtility.IsPrefabAssetMissing(transform.gameObject))
                    throw new InvalidDataException($"Missing prefab in {tile}: {transform.name}");
            }
            foreach (var collider in scene.GetComponentsInChildren<MeshCollider>(true))
                if (!collider.sharedMesh)
                    throw new InvalidDataException($"Missing collision mesh in {tile}: {collider.name}");
            return scene;
        }
    }
}
