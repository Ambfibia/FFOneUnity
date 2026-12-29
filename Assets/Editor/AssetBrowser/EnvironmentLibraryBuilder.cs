using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Content;
using UnityEditor;
using UnityEngine;

namespace FFOne.Editor
{
    public static class EnvironmentLibraryBuilder
    {
        const string CatalogPath = "Assets/Editor/AssetBrowser/EnvironmentLibrary.asset";
        public static string Status { get; private set; } = "";

        public static EnvironmentLibrary Load() => AssetDatabase.LoadAssetAtPath<EnvironmentLibrary>(CatalogPath);

        public static void Build()
        {
            var catalog = ContentAssets.Load<NativeModelCatalog>("NativeEditable/Index");
            if (!catalog) throw new InvalidDataException("Missing native model catalog.");
            var library = Load();
            if (!library) throw new InvalidDataException("Missing environment library: " + CatalogPath);

            var old = library.Entries.ToDictionary(e => e.Identity, StringComparer.Ordinal);
            var prefabs = new List<(string Identity, string Path, string Guid)>();
            foreach (var binding in catalog.Bindings.Where(b => EnvironmentAssetRules.IsEnvironment(b.OriginalResource)))
            {
                string path = ContentPaths.ResourcePath(binding.EditableResource);
                string guid = string.IsNullOrEmpty(path) ? null : AssetDatabase.AssetPathToGUID(path);
                if (string.IsNullOrEmpty(guid))
                    throw new FileNotFoundException("Missing environment prefab: " + binding.EditableResource);
                prefabs.Add((binding.OriginalResource, path, guid));
            }
            // Whole tree models combine several original resources and have no individual source binding.
            const string treePrefabs = EnvironmentAssetRules.CompleteTrees + "Prefabs";
            foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { treePrefabs }))
                prefabs.Add(("objects/vegetation/trees/complete/" + guid, AssetDatabase.GUIDToAssetPath(guid), guid));

            Undo.RecordObject(library, "Refresh environment library");
            var entries = new List<EnvironmentLibrary.Entry>(prefabs.Count);
            foreach (var prefab in prefabs)
            {
                if (!old.TryGetValue(prefab.Identity, out var entry))
                    entry = new EnvironmentLibrary.Entry { Identity = prefab.Identity };
                entry.PrefabGuid = prefab.Guid;
                entry.Name = Path.GetFileNameWithoutExtension(prefab.Path);
                if (!entry.ManuallyClassified)
                    entry.Category = EnvironmentAssetRules.Classify(entry.Identity, prefab.Path);
                entries.Add(entry);
            }
            library.Entries = entries.OrderBy(e => e.Category).ThenBy(e => e.Name).ThenBy(e => e.Identity).ToArray();
            EnvironmentLibraryGrouping.Rebuild(library);
            EditorUtility.SetDirty(library);
            AssetDatabase.SaveAssetIfDirty(library);
            Status = $"{entries.Count} объектов окружения, {entries.Select(e => e.Category).Distinct().Count()} категорий.";
        }
    }
}
