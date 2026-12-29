using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FFOne.Editor
{
    internal static class PlacementHierarchy
    {
        internal const string UndoPrefix = "Разместить на карте · ";

        internal static GameObject Place(Scene scene, string tileId, EnvironmentLibrary.Entry entry,
            GameObject prefab, Vector3 position)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Для расстановки выйдите из Play Mode.");
            if (!scene.IsValid() || !scene.isLoaded || scene.path != EnvironmentWorldWorkspace.ScenePath(tileId))
                throw new InvalidOperationException($"Откройте сцену выбранного участка {tileId}.");
            if (!float.IsFinite(position.x) || !float.IsFinite(position.y) || !float.IsFinite(position.z))
                throw new ArgumentException("Укажите точку на поверхности участка.");
            if (entry == null || !prefab || !PrefabUtility.IsPartOfPrefabAsset(prefab) || prefab.transform.parent ||
                AssetDatabase.GetAssetPath(prefab) != AssetDatabase.GUIDToAssetPath(PlacementLibrary.PrefabGuid(entry)))
                throw new InvalidOperationException("Префаб не соответствует выбранному объекту библиотеки.");

            EnvironmentCellBinding.Validate(scene, tileId);
            // Catalog categories are search filters. All authored cells keep visual prefab roots
            // directly under Environment, including assemblies with their own child colliders.
            string branch = entry.Category == "Technical/Collision" ? "Collision" : "Environment";
            Transform parent = null;
            foreach (var root in scene.GetRootGameObjects())
            {
                if (root.name != branch) continue;
                if (parent || PrefabUtility.IsPartOfPrefabInstance(root))
                    throw new InvalidDataException($"Проверьте ветку {branch} в корне {tileId}. Нужен один контейнер сцены.");
                parent = root.transform;
            }

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            string action = UndoPrefix + entry.Name;
            Undo.SetCurrentGroupName(action);
            try
            {
                if (!parent)
                {
                    var container = ObjectFactory.CreateGameObject(scene, HideFlags.None, branch);
                    Undo.RegisterCreatedObjectUndo(container, action);
                    parent = container.transform;
                }

                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
                if (!instance) throw new InvalidOperationException($"Не удалось разместить {entry.Name}.");
                Undo.RegisterCreatedObjectUndo(instance, action);
                Undo.RegisterCompleteObjectUndo(instance.transform, action);
                instance.transform.position = position;
                PrefabUtility.RecordPrefabInstancePropertyModifications(instance.transform);
                // Unity also records selection changes in Undo. Keep selection in the placement group.
                Selection.activeGameObject = instance;
                if (!scene.isDirty) EditorSceneManager.MarkSceneDirty(scene);
                Undo.SetCurrentGroupName(action);
                Undo.CollapseUndoOperations(group);
                return instance;
            }
            catch
            {
                Undo.RevertAllDownToGroup(group);
                throw;
            }
            finally { Undo.IncrementCurrentGroup(); }
        }
    }
}
