using System;
using System.IO;
using System.Linq;
using FFOne.World;
using UnityEditor;
using UnityEngine;

using Object = UnityEngine.Object;

namespace FFOne.Editor
{
    public static class EnvironmentAssemblyBuilder
    {
        public static bool NonBlocking(string category) => category.StartsWith("Technical/") || category.StartsWith("Water/") ||
            category == "Vegetation/Grass" || category == "Vegetation/Flowers" || category == "Vegetation/Vines";
        public static GameObject Build(EnvironmentLibrary.Entry entry)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Build environment prefabs outside Play Mode.");
            if (!EnvironmentAssetRules.IsEnvironment(entry.Identity)) throw new InvalidDataException("Characters cannot become environment objects.");
            string modelPath = AssetDatabase.GUIDToAssetPath(entry.PrefabGuid);
            if (string.IsNullOrEmpty(modelPath)) throw new InvalidDataException("Missing prefab: " + entry.Identity);
            string path = string.IsNullOrEmpty(entry.AssemblyGuid)
                ? Path.ChangeExtension(modelPath, null) + "_Placeable.prefab"
                : AssetDatabase.GUIDToAssetPath(entry.AssemblyGuid);
            if (string.IsNullOrEmpty(path)) throw new InvalidDataException("Missing assembly: " + entry.Identity);
            var existing = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (existing)
            {
                var owner = existing.GetComponent<EnvironmentObject>();
                if (!owner || owner.SourceIdentity != entry.Identity) throw new IOException("Placeable prefab path belongs to another object: " + path);
                entry.AssemblyGuid = AssetDatabase.AssetPathToGUID(path); entry.AssemblyStatus = owner.CollisionNotes;
                return existing; // Rebuild does not overwrite collider/material/behaviour edits.
            }
            var source = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            var staging = new GameObject("Environment prefab staging") { hideFlags = HideFlags.HideAndDontSave };
            staging.SetActive(false);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(source);
            instance.transform.SetParent(staging.transform, false);
            try
            {
                var metadata = instance.AddComponent<EnvironmentObject>(); metadata.SourceIdentity = entry.Identity;
                metadata.OriginalAnimations = instance.GetComponentsInChildren<Animation>(true);
                metadata.OriginalStates = metadata.OriginalAnimations.SelectMany(a => a.Cast<AnimationState>().Select(s => s.name)).Distinct().ToArray();
                bool animated = metadata.OriginalAnimations.Length > 0 || instance.GetComponentsInChildren<Animator>(true).Length > 0 || instance.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length > 0;
                if (entry.Category.StartsWith("Review/")) metadata.CollisionNotes = "Уточните категорию объекта перед добавлением коллизии.";
                else if (NonBlocking(entry.Category)) metadata.CollisionNotes = "Объект не перекрывает движение.";
                else if (animated) metadata.CollisionNotes = "Настройте коллизию с учётом анимации объекта.";
                else
                {
                    int count = 0;
                    foreach (var filter in instance.GetComponentsInChildren<MeshFilter>(true))
                    {
                        if (!filter.sharedMesh || filter.sharedMesh.vertexCount == 0 || filter.sharedMesh.subMeshCount == 0) continue;
                        var renderer = filter.GetComponent<Renderer>();
                        if (!renderer || !renderer.enabled || filter.GetComponent<Collider>()) continue;
                        if (Enumerable.Range(0, filter.sharedMesh.subMeshCount).Any(i => filter.sharedMesh.GetTopology(i) != MeshTopology.Triangles)) continue;
                        var collider = filter.gameObject.AddComponent<MeshCollider>();
                        collider.sharedMesh = NativeGltfCollisionImport.ForCollider(filter.sharedMesh);
                        count++;
                    }
                    metadata.CollisionNotes = count == 0
                        ? "Нет статической геометрии для коллизии."
                        : "Для коллизии используется статический MeshCollider по форме модели.";
                }
                var result = PrefabUtility.SaveAsPrefabAsset(instance, path, out bool success);
                if (!success) throw new IOException("Could not save environment prefab: " + path);
                entry.AssemblyGuid = AssetDatabase.AssetPathToGUID(path); entry.AssemblyStatus = metadata.CollisionNotes;
                return result;
            }
            finally { Object.DestroyImmediate(staging); }
        }
    }
}
