using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Build.DataBuilders;
using UnityEditor.AddressableAssets.Build.DataBuilders.SchemaBuilders;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.Build.Content;
using UnityEditor.Build.Pipeline;
using UnityEditor.Build.Pipeline.Interfaces;
using UnityEngine;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace FFOne.Editor
{
    internal static class SharedContentBuild
    {
        internal static AddressablesPlayerBuildResult BuildContent()
        {
            return WithSharedAssets(() =>
            {
                AddressableAssetSettings.BuildPlayerContent(out var result);
                return result;
            });
        }

        internal static UnityEditor.Build.Reporting.BuildReport BuildPlayer(BuildPlayerOptions options)
        {
            return WithSharedAssets(() => BuildPipeline.BuildPlayer(options));
        }

        // Use the configured builder for each project entry point, including
        // the automatic Addressables build performed by BuildPipeline.
        static T WithSharedAssets<T>(Func<T> build)
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            var builder = settings ? settings.ActivePlayerDataBuilder as BuildScriptSchemaDriven : null;
            var schemas = builder ? builder.SchemaBuilders : Array.Empty<ISchemaBuilder>();
            int index = Array.FindIndex(schemas, schema => schema?.GetType() == typeof(BundledAssetSchemaBuilder));
            if (index < 0)
            {
                Debug.LogWarning("FFOne shared assets require the standard Addressables bundle schema. Using the configured builder unchanged.");
                return build();
            }

            // Scope the callback to this content build. Keep the active data builder,
            // other schemas and global SBP callbacks intact, including on failure.
            var original = schemas[index];
            try
            {
                schemas[index] = new SharedSchema();
                return build();
            }
            finally
            {
                schemas[index] = original;
            }
        }

        sealed class SharedSchema : BundledAssetSchemaBuilder, ISchemaBuilder
        {
            void ISchemaBuilder.Init(AddressableAssetsBuildContext aaContext, AddressablesDataBuilderInput input,
                BuildContext context, IDataBuilder builder)
            {
                base.Init(aaContext, input, context, builder);
                if (!context.TryGetContextObject<IDependencyCallback>(out var dependency))
                    dependency = ContentPipeline.BuildCallbacks;
                if (!context.TryGetContextObject<IPackingCallback>(out var packing))
                    packing = ContentPipeline.BuildCallbacks;
                var textures = new SharedTextureBuild();
                var shared = new Dictionary<ObjectIdentifier, string>();
                var callbacks = new BuildCallbacks();
                callbacks.PostDependencyCallback = (parameters, data) =>
                {
                    var code = dependency.PostDependency(parameters, data);
                    if (code < ReturnCode.Success || !parameters.NonRecursiveDependencies) return code;
                    var content = context.GetContextObject<IBundleBuildContent>();
                    if (!context.TryGetContextObject<IBundleExplictObjectLayout>(out var layout))
                    {
                        layout = new BundleExplictObjectLayout();
                        context.SetContextObject<IBundleExplictObjectLayout>(layout);
                    }
                    ShareObjects(content, data, layout, aaContext, shared);
                    textures.Prepare(content, data, layout, aaContext);
                    return code;
                };
                callbacks.PostPackingCallback = (parameters, data, writeData) =>
                {
                    var code = packing.PostPacking(parameters, data, writeData);
                    if (code < ReturnCode.Success || !parameters.NonRecursiveDependencies) return code;
                    textures.PostPacking(data, writeData);
                    Verify((IBundleWriteData)writeData, data, shared);
                    ShareStaticMeshes((IBundleWriteData)writeData, data, shared);
                    return code;
                };
                context.SetContextObject<IDependencyCallback>(callbacks);
                context.SetContextObject<IPackingCallback>(callbacks);
            }
        }

        static void ShareObjects(IBundleBuildContent content, IDependencyData data,
            IBundleExplictObjectLayout layout, AddressableAssetsBuildContext aaContext,
            Dictionary<ObjectIdentifier, string> shared)
        {
            var settings = aaContext.Settings;
            var groups = settings.groups.Where(group => group && IsLocal(group)).ToDictionary(group => group.Guid);
            var owners = new Dictionary<GUID, string>();
            var environment = new HashSet<string>();
            var world = new HashSet<string>();
            foreach (var (bundle, assets) in content.BundleLayout)
            {
                foreach (var asset in assets) owners.Add(asset, bundle);
                if (!aaContext.bundleToAssetGroup.TryGetValue(bundle, out var guid) ||
                    !groups.TryGetValue(guid, out var group)) continue;
                if (group.Name.StartsWith("Environment-", StringComparison.Ordinal) && assets.All(data.AssetInfo.ContainsKey))
                    environment.Add(bundle);
                if (group.Name.StartsWith("World-", StringComparison.Ordinal)) world.Add(bundle);
            }

            // The non-recursive SBP packer writes implicit references once per
            // bundle. An explicit asset reference already creates a bundle edge.
            var references = new Dictionary<ObjectIdentifier, HashSet<string>>();
            var dependencies = new Dictionary<string, HashSet<string>>();
            void Visit(GUID asset, IList<ObjectIdentifier> objects)
            {
                if (!owners.TryGetValue(asset, out var source)) source = string.Empty;
                if (!dependencies.TryGetValue(source, out var direct))
                    dependencies.Add(source, direct = new HashSet<string>());
                foreach (var id in objects)
                {
                    if (owners.TryGetValue(id.guid, out var target))
                    {
                        if (data.AssetInfo.ContainsKey(id.guid)) direct.Add(target);
                        continue;
                    }
                    if (layout.ExplicitObjectLocation.ContainsKey(id)) continue;
                    if (!references.TryGetValue(id, out var users))
                        references.Add(id, users = new HashSet<string>());
                    users.Add(source);
                }
            }
            foreach (var (asset, info) in data.AssetInfo) Visit(asset, info.referencedObjects);
            foreach (var (scene, info) in data.SceneInfo) Visit(scene, info.referencedObjects);

            int meshes = 0, textures = 0, copies = 0;
            foreach (var (id, users) in references)
            {
                if (users.Count < 2 || !users.Overlaps(world) || !users.Overlaps(environment)) continue;
                if (users.Any(user => !environment.Contains(user) && !world.Contains(user))) continue;
                // Reuse a local package every consumer already needs. Never add
                // a new cross-cell dependency or pin another prefab collection.
                var owner = users.Where(environment.Contains).OrderBy(name => name, StringComparer.Ordinal)
                    .FirstOrDefault(candidate => users.All(user => user == candidate || dependencies[user].Contains(candidate)));
                // A scene can use the same effect without referencing its prefab.
                // In that case prefer a shared dependency of every user.
                owner ??= dependencies[users.First()].Where(environment.Contains)
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .FirstOrDefault(candidate => users.All(user => dependencies[user].Contains(candidate)));
                if (owner == null) continue;
                string path = AssetDatabase.GUIDToAssetPath(id.guid);
                if (!path.StartsWith("Assets/Environment/", StringComparison.Ordinal) ||
                    path.IndexOf("collider", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    path.IndexOf("collision", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                var type = ContentBuildInterface.GetTypesForObject(id).FirstOrDefault();
                if (type == typeof(Mesh) && path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)) meshes++;
                else if (type == typeof(Texture2D)) textures++;
                else continue;
                shared.Add(id, owner);
                layout.ExplicitObjectLocation.Add(id, owner);
                copies += users.Count - 1;
            }
            Debug.Log($"FFOne shared assets: {meshes} meshes, {textures} textures, {copies} redundant bundle copies.");
        }

        // A single environment bundle may contain the same static surface from
        // several GLB files. Their GUIDs and prefab bindings stay independent.
        // Remap both the owning prefabs and the cells that use them directly.
        static void ShareStaticMeshes(IBundleWriteData writeData, IDependencyData data,
            Dictionary<ObjectIdentifier, string> shared)
        {
            var aliases = new Dictionary<ObjectIdentifier, (string file, long index)>();
            foreach (var operation in writeData.WriteOperations)
            {
                var command = operation.Command;
                // Source size and local ID only narrow the search. Compare complete
                // imported meshes before changing any references.
                var candidates = command.serializeObjects.Where(item => shared.ContainsKey(item.serializationObject))
                    .GroupBy(item => (item.serializationObject.localIdentifierInFile,
                        new FileInfo(AssetDatabase.GUIDToAssetPath(item.serializationObject.guid)).Length));
                int before = aliases.Count;
                foreach (var group in candidates)
                {
                    if (group.Count() < 2) continue;
                    var owners = new Dictionary<string, long>(StringComparer.Ordinal);
                    foreach (var item in group)
                    {
                        var id = item.serializationObject;
                        if (ContentBuildInterface.GetTypeForObject(id) != typeof(Mesh)) continue;
                        if (ObjectIdentifier.ToObject(id) is not Mesh mesh || mesh.bindposeCount != 0 ||
                            mesh.blendShapeCount != 0 || !mesh.name.StartsWith("visual__", StringComparison.Ordinal)) continue;

                        // Compare the full editor serialization, including vertex and
                        // index buffers. Skip formats which omit the inline payload.
                        var bytes = EditorJsonUtility.ToJson(mesh);
                        if (!bytes.Contains("\"_typelessdata\":\"") || bytes.Contains("\"_typelessdata\":\"\"") ||
                            !bytes.Contains("\"m_IndexBuffer\":[") || bytes.Contains("\"m_IndexBuffer\":[]")) continue;
                        if (owners.TryAdd(bytes, item.serializationIndex)) continue;
                        aliases.Add(id, (command.internalName, owners[bytes]));
                        operation.ReferenceMap.AddMapping(command.internalName, owners[bytes], id, true);
                    }
                }
                if (before == aliases.Count) continue;
                if (command.serializeObjects.RemoveAll(item => aliases.ContainsKey(item.serializationObject)) !=
                    aliases.Count - before) throw new InvalidOperationException("Incorrect static mesh count.");
                writeData.FileToObjects[command.internalName].RemoveAll(aliases.ContainsKey);
            }

            void Remap(GUID asset, IList<ObjectIdentifier> references)
            {
                foreach (var id in references)
                {
                    if (!aliases.TryGetValue(id, out var owner)) continue;
                    var files = writeData.AssetToFiles[asset];
                    if (!files.Contains(owner.file))
                        throw new InvalidOperationException($"Missing static mesh dependency for {asset}.");
                    if (files[0] != owner.file)
                        writeData.FileToReferenceMap[files[0]].AddMapping(owner.file, owner.index, id, true);
                }
            }
            foreach (var (asset, info) in data.AssetInfo) Remap(asset, info.referencedObjects);
            foreach (var (scene, info) in data.SceneInfo) Remap(scene, info.referencedObjects);
            Debug.Log($"FFOne shared {aliases.Count} identical static meshes across cells and prefabs.");
        }

        internal static bool IsLocal(AddressableAssetGroup group)
        {
            if (!group) return false;
            var schema = group.GetSchema<BundledAssetGroupSchema>();
            return schema && schema.AssetLoadMode == AssetLoadMode.RequestedAssetAndDependencies &&
                schema.BuildPath.GetValue(group.Settings, false) == AddressableAssetSettings.kLocalBuildPathValue &&
                schema.LoadPath.GetValue(group.Settings, false) == AddressableAssetSettings.kLocalLoadPathValue;
        }

        static void Verify(IBundleWriteData writeData, IDependencyData data, Dictionary<ObjectIdentifier, string> shared)
        {
            var packed = new Dictionary<ObjectIdentifier, string>();
            foreach (var operation in writeData.WriteOperations)
            {
                string file = operation.Command.internalName;
                foreach (var item in operation.Command.serializeObjects)
                {
                    var id = item.serializationObject;
                    if (!shared.TryGetValue(id, out var owner)) continue;
                    if (!packed.TryAdd(id, file) || writeData.FileToBundle[file] != owner)
                        throw new InvalidOperationException($"Incorrect shared object placement for {id} in {file}.");
                }
            }
            if (packed.Count != shared.Count)
                throw new InvalidOperationException($"SBP packed {packed.Count} of {shared.Count} shared objects.");
            void VerifyReferences(GUID asset, IList<ObjectIdentifier> references)
            {
                foreach (var id in references)
                    if (packed.TryGetValue(id, out var file) && !writeData.AssetToFiles[asset].Contains(file))
                        throw new InvalidOperationException($"Missing reference from {asset} to {id} in {file}.");
            }
            foreach (var (asset, info) in data.AssetInfo) VerifyReferences(asset, info.referencedObjects);
            foreach (var (scene, info) in data.SceneInfo) VerifyReferences(scene, info.referencedObjects);
            Debug.Log($"FFOne verified a single owner for {packed.Count} shared objects and all their references.");
        }
    }
}
