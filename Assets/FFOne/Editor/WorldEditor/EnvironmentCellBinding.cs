using System;
using System.IO;
using FFOne.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace FFOne.Editor
{
    public static class EnvironmentCellBinding
    {
        // Inspect the saved scene in isolation, including prefab overrides. Never
        // close, save or switch the designer's currently open scenes.
        public static T Read<T>(string tile, Func<EnvironmentCellBehaviour, T> inspect)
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

        public static EnvironmentCellBehaviour Validate(Scene scene, string tile)
        {
            var roots = scene.GetRootGameObjects();
            var cell = roots.Length == 1 ? roots[0].GetComponent<EnvironmentCellBehaviour>() : null;
            if (!cell || cell.TileId != tile || cell.InitializeOnStart || !cell.Definition ||
                cell.Definition.TileId != tile ||
                AssetDatabase.GetAssetPath(cell.Definition) != EnvironmentWorldWorkspace.DefinitionPath(tile) ||
                cell.Definition.SceneAddress != "ffone/" + AssetDatabase.AssetPathToGUID(scene.path))
                throw new InvalidDataException("Invalid cell ownership or scene address: " + tile);

            foreach (var binding in cell.Bindings)
            {
                if (!binding.Target || !binding.Target.IsChildOf(cell.transform) || string.IsNullOrEmpty(binding.LegacyId))
                    throw new InvalidDataException($"Missing target in {tile}: {binding.LegacyId} ({binding.SourceNode})");
            }
            foreach (var transform in roots[0].GetComponentsInChildren<UnityEngine.Transform>(true))
                if (PrefabUtility.IsPrefabAssetMissing(transform.gameObject))
                    throw new InvalidDataException($"Missing prefab in {tile}: {transform.name}");
            foreach (var collider in roots[0].GetComponentsInChildren<UnityEngine.MeshCollider>(true))
                if (!collider.sharedMesh)
                    throw new InvalidDataException($"Missing collision mesh in {tile}: {collider.name}");
            return cell;
        }
    }
}
