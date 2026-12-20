using ContentPaths = FFOne.Content.ContentPaths;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.World;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

namespace FFOne.Editor
{
    public static class EnvironmentCompoundBuilder
    {
        public const string MetadataRoot = "Assets/Editor/EnvironmentHierarchy";
        public const string PrefabRoot = EnvironmentAssetRules.Root + "/Assemblies";
        public sealed class Pose { public float[] Position, Rotation, Scale; }
        public sealed class Part { public string SourceNode, Role, Name; public Pose[] Chain; }
        public sealed class Group { public string SourceRoot, Name; public Pose[] RootChain; public Part[] Parts; }
        public sealed class Document { public int Version; public string Tile; public Group[] Groups; }
        public static Matrix4x4 Matrix(Pose[] chain)
        {
            var result = Matrix4x4.identity;
            foreach (var p in chain)
            {
                var rotation = new Quaternion(p.Rotation[0], p.Rotation[1], p.Rotation[2], p.Rotation[3]);
                // Three shipped nodes have an empty quaternion; the native importer treats it as identity.
                if (Quaternion.Dot(rotation, rotation) < 1e-10f) rotation = Quaternion.identity;
                result *= Matrix4x4.TRS(new Vector3(p.Position[0], p.Position[1], p.Position[2]),
                    rotation,
                    new Vector3(p.Scale[0], p.Scale[1], p.Scale[2]));
            }
            return result;
        }
        public static Document Read(string tile)
        {
            string path = MetadataRoot + "/" + tile + ".json";
            if (!File.Exists(ContentPaths.FilePath(path))) return null;
            var doc = JsonConvert.DeserializeObject<Document>(File.ReadAllText(ContentPaths.FilePath(path)));
            if (doc.Version != 1 || doc.Tile != tile) throw new InvalidDataException("Invalid environment hierarchy: " + path);
            return doc;
        }
        public static Matrix4x4 ApplyAcceptedTransforms(Matrix4x4 root, Matrix4x4[] sourceLocal, Matrix4x4[] acceptedWorld, out Matrix4x4[] local)
        {
            local = sourceLocal;
            bool changed = false;
            for (int p = 0; p < local.Length; p++)
            {
                var original = root * local[p];
                for (int i = 0; i < 16; i++) changed |= Mathf.Abs(original[i] - acceptedWorld[p][i]) > .002f;
            }
            if (!changed) return root;
            // Accepted native repairs take precedence over bad scale/height in the shipped map.
            Vector3 offset = acceptedWorld[0].GetColumn(3) - (root * local[0]).GetColumn(3);
            bool sameOffset = true;
            for (int p = 1; p < local.Length; p++)
                sameOffset &= Vector3.Distance(acceptedWorld[p].GetColumn(3) - (root * local[p]).GetColumn(3), offset) < .002f;
            if (sameOffset) root.SetColumn(3, root.GetColumn(3) + new Vector4(offset.x, offset.y, offset.z, 0));
            var inverse = root.inverse;
            local = acceptedWorld.Select(w => inverse * w).ToArray();
            return root;
        }
        [MenuItem("FFOne/World/Refresh Compound Prefab Usage")]
        public static void RefreshUsage()
        {
            var library = EnvironmentLibraryBuilder.Load();
            var counts = new Dictionary<string, int>();
            foreach (var tile in WholeWorldMigration.Catalog.Tiles)
            {
                EnvironmentCellBinding.Read(tile.Id, cell =>
                {
                    foreach (var instance in cell.GetComponentsInChildren<EnvironmentCompound>(true))
                    {
                        var prefab = PrefabUtility.GetCorrespondingObjectFromSource(instance);
                        if (!prefab) continue;
                        string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(prefab));
                        counts.TryGetValue(guid, out int count);
                        counts[guid] = count + 1;
                    }
                    return true;
                });
            }
            foreach (var entry in library.CompoundEntries)
            {
                counts.TryGetValue(entry.PrefabGuid, out int count);
                entry.SourcePlacements = count;
            }
            EditorUtility.SetDirty(library);
            AssetDatabase.SaveAssetIfDirty(library);
        }

        public static void Connect(GameObject root, GameObject prefab, string sourceRoot, Transform[] children, string[] names, Matrix4x4[] matrices)
        {
            PrefabUtility.ConvertToPrefabInstance(root, prefab, new ConvertToPrefabInstanceSettings {
                objectMatchMode = ObjectMatchMode.ByHierarchy, componentsNotMatchedBecomesOverride = true,
                gameObjectsNotMatchedBecomesOverride = true, recordPropertyOverridesOfMatches = true,
                changeRootNameToAssetName = false }, InteractionMode.AutomatedAction);
            var component = root.GetComponent<EnvironmentCompound>(); component.SourceRoot = sourceRoot;
            PrefabUtility.RecordPrefabInstancePropertyModifications(component);
            for (int i = 0; i < children.Length; i++)
            {
                if (!children[i] || component.Parts[i].Target != children[i]) throw new InvalidOperationException("Compound conversion changed part identity.");
                children[i].name = names[i];
                PrefabUtility.RecordPrefabInstancePropertyModifications(children[i].gameObject);
                PrefabUtility.RecordPrefabInstancePropertyModifications(children[i]);
                for (int j = 0; j < 16; j++) if (Mathf.Abs(children[i].localToWorldMatrix[j] - matrices[i][j]) > .002f)
                    throw new InvalidOperationException("Compound conversion changed a world Transform: " + names[i]);
            }
        }
    }
}
