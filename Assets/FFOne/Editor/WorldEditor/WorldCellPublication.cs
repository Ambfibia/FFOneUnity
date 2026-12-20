using System;
using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.World;
using UnityEditor;
using UnityEngine;

namespace FFOne.Editor
{
    public static class WorldCellPublication
    {
        public static string[] Calculate(WorldCellDefinition definition)
        {
            return EnvironmentCellBinding.Read(definition.TileId, cell =>
            {
                if (cell.Definition != definition)
                    throw new InvalidDataException("Unexpected cell definition: " + definition.TileId);
                string document = NativeData.Read("map/tiles/" + definition.TileId + "/behaviour");
                var ids = WorldSourceBindings.FindUnpublishedModels(document, cell.Bindings.Select(b => b.LegacyId));
                // Removing a whole binding must not silently exempt a required gameplay target.
                if (definition.SourceBindingsVersion == 1)
                {
                    var missing = ids.Except(definition.UnpublishedModelIds).ToArray();
                    if (missing.Length != 0)
                        throw new InvalidDataException($"Missing scene bindings in {definition.TileId}: {string.Join(", ", missing)}");
                }
                return ids.OrderBy(id => id, StringComparer.Ordinal).ToArray();
            });
        }

        public static void Prepare(WorldCellDefinition definition)
        {
            Apply(definition, Calculate(definition));
            WorldMotionPublication.Prepare(definition);
        }

        static void Apply(WorldCellDefinition definition, string[] ids)
        {
            if (definition.SourceBindingsVersion == 1 && definition.UnpublishedModelIds != null &&
                definition.UnpublishedModelIds.SequenceEqual(ids)) return;
            definition.UnpublishedModelIds = ids;
            definition.SourceBindingsVersion = 1;
            EditorUtility.SetDirty(definition);
        }

        [MenuItem("FFOne/World/Publish Cell Source Bindings")]
        public static void RebuildAll()
        {
            // Check every saved scene before changing any definition.
            var plans = AssetDatabase.FindAssets("t:WorldCellDefinition", new[] { "Assets/FFOne/Worlds" })
                .Select(guid => AssetDatabase.LoadAssetAtPath<WorldCellDefinition>(AssetDatabase.GUIDToAssetPath(guid)))
                .OrderBy(d => d.TileId, StringComparer.Ordinal)
                .Select((d, index) =>
                {
                    if (index > 0 && index % 8 == 0) EditorUtility.UnloadUnusedAssetsImmediate();
                    return (Definition: d, Ids: Calculate(d));
                }).ToArray();
            WorldMotionPublication.PrepareDirectory();
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var plan in plans)
                {
                    Apply(plan.Definition, plan.Ids);
                    WorldMotionPublication.Prepare(plan.Definition);
                    AssetDatabase.SaveAssetIfDirty(plan.Definition);
                }
            }
            finally { AssetDatabase.StopAssetEditing(); }
            Debug.Log("CELL SOURCE BINDINGS PUBLISHED: " + plans.Length + " cells; " + plans.Sum(p => p.Ids.Length) + " missing IDs.");
        }
    }
}
