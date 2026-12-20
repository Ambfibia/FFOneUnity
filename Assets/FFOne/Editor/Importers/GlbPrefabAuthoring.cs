using ContentPaths = FFOne.Content.ContentPaths;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using FFOne.Content;

namespace FFOne.Editor
{
    // Existing authored prefabs keep their edits. New variants inherit their
    // hierarchy, skin, materials and animation clips directly from the GLB.
    public static class GlbPrefabAuthoring
    {
        public const string DefaultDestination = "Assets/Resources/" + NativeModelAssets.EditableRoot;
        public const string ManifestRoot = "Assets/Editor/NativePublications";
        const int Version = 2;

        [Serializable]
        public sealed class Entry
        {
            public long SourceLocalId;
            public string Name, Type, Path, Guid;
        }

        [Serializable]
        public sealed class Manifest
        {
            public int Version;
            public string SourcePath, SourceGuid, SourceDependencyHash, SourceContentHash, PrefabPath, PrefabGuid;
            public Entry[] Assets;
        }

        public sealed class Plan
        {
            public string SourcePath { get; internal set; }
            public string Directory { get; internal set; }
            public string ManifestPath { get; internal set; }
            public string PrefabPath => Directory + "/model.prefab";
            public bool AlreadyPublished { get; internal set; }
            public int MeshCount => Objects.Count(o => o is Mesh);
            public int MaterialCount => Objects.Count(o => o is Material);
            public int AnimationCount => Objects.Count(o => o is AnimationClip);
            internal Object[] Objects;
            internal Manifest Manifest;
            internal bool RegisterRuntime;
            internal bool ShareEnvironment;
            public override string ToString() => $"{SourcePath}: {MeshCount} meshes, {MaterialCount} materials, {AnimationCount} clips. " +
                (AlreadyPublished ? "Published assets and edits will be preserved." : "New editable prefab: " + PrefabPath);
        }

        /// <summary>Read-only validation of the complete write set for one model.</summary>
        public static Plan Preflight(string sourcePath, string destination = DefaultDestination)
        {
            sourcePath = ContentPaths.Legacy(AssetPath(sourcePath));
            destination = AssetPath(destination);
            if (!sourcePath.EndsWith(".glb", StringComparison.OrdinalIgnoreCase) ||
                !(AssetImporter.GetAtPath(ContentPaths.Resolve(sourcePath)) is UnityEditor.AssetImporters.ScriptedImporter))
                throw new InvalidDataException("Select an imported GLB: " + sourcePath);
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(ContentPaths.Resolve(sourcePath));
            if (!root) throw new InvalidDataException("GLB has no successfully imported hierarchy: " + sourcePath);
            string guid = AssetDatabase.AssetPathToGUID(ContentPaths.Resolve(sourcePath));
            var objects = AssetDatabase.LoadAllAssetsAtPath(ContentPaths.Resolve(sourcePath))
                .Where(o => o is Mesh || o is Material || o is AnimationClip clip && clip.legacy).OrderBy(LocalId).ToArray();
            const string resources = "Assets/Resources/";
            string relative = sourcePath.StartsWith(resources, StringComparison.Ordinal)
                ? sourcePath.Substring(resources.Length, sourcePath.Length - resources.Length - 4)
                : guid + "/" + Path.GetFileNameWithoutExtension(sourcePath);
            var plan = new Plan { SourcePath = sourcePath, Directory = destination + "/" + relative, Objects = objects, RegisterRuntime = destination == DefaultDestination,
                ManifestPath = ManifestRoot + (destination == DefaultDestination ? "" : "/Variants/" + Hash128.Compute(destination)) + "/" + relative + "/publication.json" };
            if (File.Exists(ContentPaths.FilePath(plan.ManifestPath)))
            {
                var location = JsonConvert.DeserializeObject<Manifest>(File.ReadAllText(ContentPaths.FilePath(plan.ManifestPath)));
                // Organized environment assets retain their original source identity and publication GUIDs.
                if (location != null && location.SourceGuid == guid && !string.IsNullOrEmpty(location.PrefabGuid))
                {
                    string published = ContentPaths.Legacy(AssetDatabase.GUIDToAssetPath(location.PrefabGuid));
                    if (published == location.PrefabPath && published.EndsWith("/model.prefab", StringComparison.Ordinal))
                        plan.Directory = Path.GetDirectoryName(published).Replace('\\', '/');
                }
            }
            else if (plan.RegisterRuntime && EnvironmentAssetRules.IsEnvironment(relative))
                plan.Directory = EnvironmentAssetRules.DirectoryFor(relative, EnvironmentAssetRules.Classify(relative));
            plan.ShareEnvironment = plan.RegisterRuntime && EnvironmentAssetRules.IsEnvironment(relative);
            ValidateFolderChain(plan.Directory);
            ValidateFolderChain(Path.GetDirectoryName(plan.ManifestPath).Replace('\\', '/'));
            if (plan.RegisterRuntime) NativeModelPublicationIndex.Preflight(root, sourcePath, plan.PrefabPath);
            if (sourcePath.StartsWith(plan.Directory + "/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Publication cannot contain its own source.");
            plan.Manifest = new Manifest {
                Version = Version, SourcePath = sourcePath, SourceGuid = guid,
                SourceDependencyHash = AssetDatabase.GetAssetDependencyHash(ContentPaths.Resolve(sourcePath)).ToString(),
                SourceContentHash = plan.ShareEnvironment ? EnvironmentSharedAssets.SourceContentHash(sourcePath) : null,
                PrefabPath = plan.PrefabPath,
                Assets = Array.Empty<Entry>()
            };

            if (File.Exists(ContentPaths.FilePath(plan.ManifestPath)))
            {
                var saved = JsonConvert.DeserializeObject<Manifest>(File.ReadAllText(ContentPaths.FilePath(plan.ManifestPath)));
                if (saved == null || (saved.Version != 1 && saved.Version != Version) || saved.SourceGuid != guid || saved.Assets == null)
                    throw new InvalidDataException("Publication identity/version mismatch: " + plan.ManifestPath);
                if (plan.ShareEnvironment && !string.IsNullOrEmpty(saved.SourceContentHash)
                    ? saved.SourceContentHash != plan.Manifest.SourceContentHash
                    : saved.SourceDependencyHash != plan.Manifest.SourceDependencyHash && !ContentPaths.AcceptedSourceUnchanged(sourcePath))
                    throw new InvalidDataException("Source or importer dependencies changed. Existing edits are preserved. Publish to a separate destination for review: " + sourcePath);
                if (saved.PrefabPath != plan.PrefabPath)
                    throw new InvalidDataException("Publication layout mismatch: " + plan.ManifestPath);
                ValidatePublished(plan.PrefabPath, saved.PrefabGuid, typeof(GameObject));
                if (saved.Version == 1)
                {
                    // glTFast exposes meshes outside the scene as well. Legacy publications
                    // only recorded geometry attached to a renderer in the source hierarchy.
                    var sceneMeshes = root.GetComponentsInChildren<MeshFilter>(true).Select(f => f.sharedMesh)
                        .Concat(root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Select(r => r.sharedMesh))
                        .ToHashSet();
                    // glTFast can add a fallback material to a mesh-only collision file
                    // depending on import order. Only authored materials belong to the manifest.
                    bool meshOnly = sourcePath.EndsWith(".collision.glb", StringComparison.OrdinalIgnoreCase)
                        && saved.Assets.All(asset => asset.Type == typeof(Mesh).FullName)
                        && NativeGlbDocument.Read(sourcePath).Json["materials"] == null;
                    var publishedObjects = objects.Where(o => !(o is Mesh mesh) || sceneMeshes.Contains(mesh))
                        .Where(o => !(meshOnly && o is Material && o.name == GLTFast.Materials.MaterialGenerator.DefaultMaterialName))
                        .ToDictionary(LocalId);
                    if (saved.Assets.Length != publishedObjects.Count)
                        throw new InvalidDataException("Legacy model changed: " + sourcePath);
                    foreach (var asset in saved.Assets)
                    {
                        if (!publishedObjects.Remove(asset.SourceLocalId, out var original) ||
                            original.GetType().FullName != asset.Type)
                            throw new InvalidDataException("Legacy sub-asset type changed: " + asset.Path);
                        if (asset.Guid == guid)
                        {
                            if (asset.Path != sourcePath || !(original is Mesh || original is AnimationClip) ||
                                (original is AnimationClip && original.name != asset.Name))
                                throw new InvalidDataException("Invalid linked GLB sub-asset: " + asset.Path);
                            continue;
                        }
                        ValidatePublished(asset.Path, asset.Guid, original.GetType());
                    }
                }
                else
                {
                    ValidateSource(plan.PrefabPath, sourcePath);
                    foreach (var asset in saved.Assets)
                        ValidatePublished(asset.Path, asset.Guid, typeof(Material));
                }
                plan.Manifest = saved;
                plan.AlreadyPublished = true;
            }
            else
            {
                // Any occupied leaf (including an orphan .meta) is a conflict. Never
                // adopt a user-created asset merely because its filename happens to match.
                foreach (var path in new[] { plan.PrefabPath, plan.ManifestPath })
                    if (File.Exists(ContentPaths.FilePath(path)) || File.Exists(ContentPaths.FilePath(path + ".meta")) || ContentPaths.DirectoryExists(path))
                        throw new IOException("Publication destination is occupied; no assets changed: " + path);
            }
            return plan;
        }

        public static GameObject Publish(string sourcePath, string destination = DefaultDestination)
        {
            return PublishBatch(new[] { Preflight(sourcePath, destination) })[0];
        }

        /// <summary>Validate every model before any publication writes occur.</summary>
        public static Plan[] PreflightBatch(IEnumerable<string> sources, string destination = DefaultDestination)
        {
            if (sources == null) throw new ArgumentNullException(nameof(sources));
            var paths = sources.Select(AssetPath).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.Ordinal).ToArray();
            if (paths.Length == 0 || paths.Length > 512)
                throw new InvalidDataException("Select a bounded batch of 1 to 512 models; split larger content into reviewable batches.");
            var plans = paths.Select(path => Preflight(path, destination)).ToArray();
            if (plans.Select(p => p.Directory).Distinct(StringComparer.OrdinalIgnoreCase).Count() != plans.Length)
                throw new InvalidDataException("Several source identities resolve to the same publication directory.");
            return plans;
        }

        public static GameObject[] PublishBatch(IEnumerable<string> sources, string destination = DefaultDestination)
        {
            var plans = PreflightBatch(sources, destination);
            return PublishBatch(plans);
        }

        internal static GameObject[] PublishBatch(Plan[] plans)
        {
            var pending = plans.Where(p => !p.AlreadyPublished).Select(p => new Publication(p)).ToArray();
            var folders = new List<string>();
            try
            {
                // AssetDatabase cannot see folders created earlier in a suspended import.
                foreach (var publication in pending) publication.PrepareFolders(folders);
                AssetDatabase.StartAssetEditing();
                try { foreach (var publication in pending) publication.Write(); }
                finally { AssetDatabase.StopAssetEditing(); }
                // Import once per batch, then validate every native dependency before
                // recording the publication. SaveAsPrefabAsset returns null while
                // imports are suspended, so Write uses its explicit success flag.
                foreach (var publication in pending) publication.Validate();
                AssetDatabase.StartAssetEditing();
                try { foreach (var publication in pending) publication.Record(); }
                finally { AssetDatabase.StopAssetEditing(); }
            }
            catch
            {
                foreach (var publication in pending.Reverse()) publication.Rollback();
                foreach (var folder in folders.AsEnumerable().Reverse())
                    if (ContentPaths.DirectoryExists(folder) && !Directory.EnumerateFileSystemEntries(ContentPaths.Resolve(folder)).Any()) AssetDatabase.DeleteAsset(ContentPaths.Resolve(folder));
                throw;
            }
            finally { foreach (var publication in pending) publication.Dispose(); }
            var result = plans.Select(p => AssetDatabase.LoadAssetAtPath<GameObject>(ContentPaths.Resolve(p.PrefabPath))).ToArray();
            // Complete assets/provenance survive an index-write failure and can be
            // registered on replay without overwriting any authored content.
            for (int i = 0; i < plans.Length; i++)
                if (plans[i].RegisterRuntime) NativeModelPublicationIndex.Register(plans[i].SourcePath, result[i]);
            Debug.Log($"FFOne native publication: {plans.Length} models, {plans.Count(p => !p.AlreadyPublished)} new, " +
                $"{plans.Count(p => p.AlreadyPublished)} preserved; {plans.Sum(p => p.MeshCount)} meshes, " +
                $"{plans.Sum(p => p.MaterialCount)} materials, {plans.Sum(p => p.AnimationCount)} clips. Editor provenance: {ManifestRoot}");
            return result;
        }

        sealed class Publication : IDisposable
        {
            readonly Plan plan;
            readonly List<string> created = new();
            GameObject instance;
            public Publication(Plan plan) => this.plan = plan;
            public void PrepareFolders(List<string> folders)
            {
                EnsureFolder(plan.Directory, folders);
                EnsureFolder(Path.GetDirectoryName(plan.ManifestPath).Replace('\\', '/'), folders);
            }

            public void Write()
            {
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(ContentPaths.Resolve(plan.SourcePath));
                instance = (GameObject)PrefabUtility.InstantiatePrefab(model);
                created.Add(plan.PrefabPath);
                PrefabUtility.SaveAsPrefabAsset(instance, ContentPaths.Resolve(plan.PrefabPath), out bool success);
                if (!success) throw new IOException("Could not save editable native prefab: " + plan.PrefabPath);
            }
            public void Validate()
            {
                plan.Manifest.PrefabGuid = AssetDatabase.AssetPathToGUID(ContentPaths.Resolve(plan.PrefabPath));
                ValidatePublished(plan.PrefabPath, plan.Manifest.PrefabGuid, typeof(GameObject));
                ValidateSource(plan.PrefabPath, plan.SourcePath);
            }
            public void Record()
            {
                created.Add(plan.ManifestPath);
                using (var writer = new StreamWriter(new FileStream(ContentPaths.FilePath(plan.ManifestPath), FileMode.CreateNew, FileAccess.Write)))
                    writer.Write(JsonConvert.SerializeObject(plan.Manifest, Formatting.Indented));
                AssetDatabase.ImportAsset(ContentPaths.Resolve(plan.ManifestPath));
            }
            public void Rollback()
            {
                // Only paths created by this operation are eligible for rollback.
                foreach (var path in created.AsEnumerable().Reverse())
                {
                    if (!AssetDatabase.DeleteAsset(ContentPaths.Resolve(path)) && File.Exists(ContentPaths.FilePath(path))) File.Delete(ContentPaths.FilePath(path));
                }
            }
            public void Dispose()
            {
                if (instance) Object.DestroyImmediate(instance);
            }
        }

        static void ValidateSource(string prefab, string source)
        {
            string model = ContentPaths.Resolve(source);
            if (!AssetDatabase.GetDependencies(ContentPaths.Resolve(prefab), true).Contains(model))
                throw new InvalidDataException("Missing source GLB in " + prefab + ": " + model);
        }

        static void ValidatePublished(string path, string guid, Type type)
        {
            if (string.IsNullOrEmpty(guid) || AssetDatabase.AssetPathToGUID(ContentPaths.Resolve(path)) != guid || !AssetDatabase.LoadAssetAtPath(ContentPaths.Resolve(path), type))
                throw new InvalidDataException("Published asset moved, removed, or replaced; existing edits are preserved: " + path);
        }

        static long LocalId(Object value)
        {
            if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value, out string _, out long id))
                throw new InvalidDataException("Imported asset has no persistent identity: " + value.name);
            return id;
        }
        static string AssetPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("An Assets-relative path is required.");
            path = path.Replace('\\', '/').TrimEnd('/');
            if (!path.StartsWith("Assets/", StringComparison.Ordinal) || path.Split('/').Any(p => p == "." || p == ".." || p.Length == 0) || path.Contains(':'))
                throw new InvalidDataException("An Assets-relative path without traversal is required: " + path);
            return path;
        }

        static void EnsureFolder(string path, List<string> created)
        {
            if (AssetDatabase.IsValidFolder(ContentPaths.Resolve(path)) || created.Contains(path)) return;
            string parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent, created);
            if (string.IsNullOrEmpty(ContentPaths.CreateFolder(parent, Path.GetFileName(path))))
                throw new IOException("Cannot create publication folder: " + path);
            created.Add(path);
        }

        static void ValidateFolderChain(string path)
        {
            while (path != "Assets")
            {
                if (File.Exists(ContentPaths.FilePath(path)) || (!ContentPaths.DirectoryExists(path) && File.Exists(ContentPaths.FilePath(path + ".meta"))) ||
                    (ContentPaths.DirectoryExists(path) && !AssetDatabase.IsValidFolder(ContentPaths.Resolve(path))))
                    throw new IOException("Publication folder is occupied or not imported; no assets changed: " + path);
                path = Path.GetDirectoryName(path).Replace('\\', '/');
            }
        }
    }
}
