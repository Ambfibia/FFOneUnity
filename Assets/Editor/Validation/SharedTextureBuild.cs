using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.AddressableAssets.Build.DataBuilders;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.Build.Content;
using UnityEditor.Build.Pipeline.Interfaces;
using UnityEngine;

namespace FFOne.Editor
{
    // Only the packed representation is shared. GUIDs, model sub-assets, public
    // keys and native materials remain independent and editable in the project.
    internal sealed class SharedTextureBuild
    {
        const string Bundle = "ffone_shared-character-textures.bundle";
        readonly Dictionary<ObjectIdentifier, ObjectIdentifier> aliases = new();

        internal void Prepare(IBundleBuildContent content, IDependencyData dependency,
            IBundleExplictObjectLayout layout, AddressableAssetsBuildContext aaContext)
        {
            aliases.Clear();
            if (!SharedContentBuild.IsLocal(aaContext.Settings.GetSharedBundleGroup()) ||
                content.BundleLayout.ContainsKey(Bundle)) return;
            var sources = new List<Source>();
            var local = new Dictionary<GUID, string>();
            var groups = aaContext.Settings.groups.Where(g => g && SharedContentBuild.IsLocal(g)).ToDictionary(g => g.Guid);
            foreach (var (bundle, assets) in content.BundleLayout)
            {
                if (!aaContext.bundleToAssetGroup.TryGetValue(bundle, out var guid) ||
                    !groups.TryGetValue(guid, out var group)) continue;
                var schema = group.GetSchema<BundledAssetGroupSchema>();
                if (!schema.IncludeAddressInCatalog || schema.IncludeGUIDInCatalog) continue;
                foreach (var asset in assets) local.Add(asset, guid);
            }
            foreach (var item in dependency.AssetInfo)
            {
                if (!local.ContainsKey(item.Key)) continue;
                string path = AssetDatabase.GUIDToAssetPath(item.Key);
                if (!path.StartsWith("Assets/Characters/", StringComparison.Ordinal)) continue;
                if (path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
                    ReadImages(path, item.Value, sources);
                else if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && item.Value.includedObjects.Count == 1)
                    sources.Add(new Source(path, item.Value, Path.GetFileNameWithoutExtension(path),
                        0, checked((int)new FileInfo(path).Length)));
            }

            // Grouping only narrows down candidates. No digest or name alone can
            // authorize a merge. Compare PNG bytes and the imported representation.
            foreach (var group in sources.GroupBy(x => (x.Name, x.Length, x.Embedded)))
            {
                if (group.Count() < 2) continue;
                var owners = new List<(byte[] bytes, string importer, Texture2D texture, ObjectIdentifier id)>();
                foreach (var image in group.OrderBy(x => x.Asset.asset))
                {
                    if (!image.TryTexture(out var id, out var texture) || layout.ExplicitObjectLocation.ContainsKey(id))
                        continue;
                    var bytes = image.ReadPng();
                    string importer = image.Embedded ? null : ImporterSettings(image.Path);
                    var owner = owners.Find(x => x.importer == importer && SameSettings(x.texture, texture) &&
                        x.bytes.AsSpan().SequenceEqual(bytes));
                    if (!owner.texture) owners.Add((bytes, importer, texture, id));
                    else aliases.Add(id, owner.id);
                }
            }

            if (aliases.Count == 0) return;
            // An AssetBundle can only load a main asset from its own file.
            // Move both standalone PNG entries with their objects so their
            // original GUIDs resolve locally. Keep models and their clips in place.
            var standalone = new HashSet<GUID>();
            foreach (var id in aliases.Keys.Union(aliases.Values))
            {
                if (AssetDatabase.GUIDToAssetPath(id.guid).EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    standalone.Add(id.guid);
                else
                    layout.ExplicitObjectLocation.Add(id, Bundle);
            }
            if (standalone.Count > 0)
            {
                foreach (var (name, assets) in content.BundleLayout.ToArray())
                    if (assets.RemoveAll(standalone.Contains) > 0 && assets.Count == 0)
                        content.BundleLayout.Remove(name);
                var entries = standalone.OrderBy(guid => guid).ToList();
                content.BundleLayout.Add(Bundle, entries);
                // Keep address-only naming, and include labels if any source group uses them.
                aaContext.bundleToAssetGroup.Add(Bundle, entries.Select(id => local[id]).Distinct()
                    .OrderByDescending(id => groups[id].GetSchema<BundledAssetGroupSchema>().IncludeLabelsInCatalog).First());
            }
            Debug.Log($"Shared character textures: {aliases.Count} copies of {aliases.Values.Distinct().Count()} sources.");
        }

        internal void PostPacking(IDependencyData data, IWriteData writeData)
        {
            if (aliases.Count == 0) return;
            var bundles = (IBundleWriteData)writeData;
            string file = bundles.FileToBundle.Single(x => x.Value == Bundle).Key;
            var shared = writeData.WriteOperations.Single(x => x.Command.internalName == file);
            var objects = shared.Command.serializeObjects;
            var indices = objects.ToDictionary(x => x.serializationObject, x => x.serializationIndex);

            // GenerateBundleMaps maps external references, but does not normally
            // map included sub-assets outside their source file. Cover both cases.
            void Remap(GUID asset, IEnumerable<ObjectIdentifier> ids)
            {
                if (!writeData.AssetToFiles.TryGetValue(asset, out var files)) return;
                var map = bundles.FileToReferenceMap[files[0]];
                foreach (var id in ids)
                {
                    if (!indices.ContainsKey(id)) continue;
                    if (!files.Contains(file))
                        throw new InvalidOperationException($"Missing shared texture dependency for {asset}.");
                    var canonical = aliases.TryGetValue(id, out var owner) ? owner : id;
                    map.AddMapping(file, indices[canonical], id, true);
                }
            }
            foreach (var pair in data.AssetInfo)
                Remap(pair.Key, pair.Value.includedObjects.Concat(pair.Value.referencedObjects));
            foreach (var pair in data.SceneInfo)
                Remap(pair.Key, pair.Value.referencedObjects);

            foreach (var pair in aliases)
                shared.ReferenceMap.AddMapping(file, indices[pair.Value], pair.Key, true);
            if (objects.RemoveAll(x => aliases.ContainsKey(x.serializationObject)) != aliases.Count)
                throw new InvalidOperationException("Character texture layout differs from the packing plan.");
            writeData.FileToObjects[file].RemoveAll(aliases.ContainsKey);
        }

        static bool SameSettings(Texture2D a, Texture2D b) =>
            a.name == b.name && a.width == b.width && a.height == b.height &&
            a.format == b.format && a.graphicsFormat == b.graphicsFormat &&
            a.isDataSRGB == b.isDataSRGB && a.alphaIsTransparency == b.alphaIsTransparency &&
            a.mipmapCount == b.mipmapCount && a.ignoreMipmapLimit == b.ignoreMipmapLimit &&
            a.mipmapLimitGroup == b.mipmapLimitGroup && a.mipMapBias == b.mipMapBias &&
            a.filterMode == b.filterMode && a.anisoLevel == b.anisoLevel &&
            a.wrapModeU == b.wrapModeU && a.wrapModeV == b.wrapModeV && a.wrapModeW == b.wrapModeW &&
            a.imageContentsHash == b.imageContentsHash;

        static string ImporterSettings(string path)
        {
            string meta = File.ReadAllText(path + ".meta");
            int offset = meta.IndexOf("TextureImporter:", StringComparison.Ordinal);
            return offset < 0 ? path : meta.Substring(offset);
        }

        sealed class Source
        {
            public readonly string Path;
            public readonly AssetLoadInfo Asset;
            public readonly string Name;
            public readonly int Length;
            readonly long offset;
            public bool Embedded => offset != 0;

            public Source(string path, AssetLoadInfo asset, string name, long offset, int length)
            {
                Path = path;
                Asset = asset;
                Name = name;
                this.offset = offset;
                Length = length;
            }

            public byte[] ReadPng()
            {
                using var stream = File.OpenRead(Path);
                stream.Position = offset;
                using var reader = new BinaryReader(stream);
                var bytes = reader.ReadBytes(Length);
                if (bytes.Length != Length) throw new EndOfStreamException(Path);
                return bytes;
            }

            public bool TryTexture(out ObjectIdentifier id, out Texture2D texture)
            {
                id = default;
                texture = null;
                foreach (var candidate in Asset.includedObjects)
                {
                    if (ContentBuildInterface.GetTypeForObject(candidate) != typeof(Texture2D)) continue;
                    var value = ObjectIdentifier.ToObject(candidate) as Texture2D;
                    if (!value || value.name != Name) continue;
                    if (texture || value.isReadable || value.streamingMipmaps) return false;
                    texture = value;
                    id = candidate;
                }
                return texture;
            }
        }

        // NativeGltfAnimationImport decodes embedded character PNGs directly.
        // External URIs, non-PNG images and ambiguous names cannot use this proof.
#pragma warning disable 0649
        [Serializable] sealed class Model { public Image[] images; public View[] bufferViews; }
        [Serializable] sealed class Image { public string name, mimeType, uri; public int bufferView; }
        [Serializable] sealed class View { public int buffer, byteOffset, byteLength; }
#pragma warning restore 0649

        static void ReadImages(string path, AssetLoadInfo asset, List<Source> sources)
        {
            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream);
            if (reader.ReadUInt32() != 0x46546c67 || reader.ReadInt32() != 2 || reader.ReadUInt32() != stream.Length)
                return;
            int length = reader.ReadInt32();
            if (reader.ReadUInt32() != 0x4e4f534a || length <= 0 || length > stream.Length - 28) return;
            var model = JsonUtility.FromJson<Model>(Encoding.UTF8.GetString(reader.ReadBytes(length)));
            if (model.images == null || model.bufferViews == null) return;
            int binSize = reader.ReadInt32();
            if (reader.ReadUInt32() != 0x004e4942 || binSize > stream.Length - stream.Position) return;
            foreach (var image in model.images)
            {
                if (image.mimeType != "image/png" || !string.IsNullOrEmpty(image.uri) ||
                    string.IsNullOrEmpty(image.name) || model.images.Count(x => x.name == image.name) != 1 ||
                    (uint)image.bufferView >= model.bufferViews.Length) continue;
                var view = model.bufferViews[image.bufferView];
                if (view.buffer != 0 || view.byteOffset < 0 || view.byteLength <= 0 ||
                    (long)view.byteOffset + view.byteLength > binSize) continue;
                sources.Add(new Source(path, asset, image.name, stream.Position + view.byteOffset, view.byteLength));
            }
        }
    }
}
