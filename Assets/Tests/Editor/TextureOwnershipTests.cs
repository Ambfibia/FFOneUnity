using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FFOne.Content;
using FFOne.Editor;
using FFOne.UI;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.Presets;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class TextureOwnershipTests
    {
        static readonly Regex ExtractedLevel = new(@"(?:^|/)(?:TextureMipSources|mips|[^/]+[._]mips)(?:/|$)|(?:^|[./])mip[-_]?\d+(?:\.|$)|legacy-static-exact-mips",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static bool IsArchivedLevel(string path) => ExtractedLevel.IsMatch(path);

        static IEnumerable<ContentPaths.Entry> WorldTextures => ContentPaths.Entries.Where(entry =>
            entry.old.StartsWith("Assets/Generated/WorldModelTextures/", System.StringComparison.Ordinal));

        [TestCase("model/body.mips/mip-01.png", true)]
        [TestCase("fx/attack.mip2.png", true)]
        [TestCase("weights/weights_00_mips/mip_01.png", true)]
        [TestCase("layers/rock/mips/mip_00.png", true)]
        [TestCase("layers/rock/albedo.png", false)]
        public void ArchivedLevelNamesAreRecognized(string path, bool expected)
            => Assert.That(IsArchivedLevel(path), Is.EqualTo(expected));

        [Test]
        public void SmokeCaptureRestoresOnlyItsOwnTarget()
        {
            var owner = new GameObject("Smoke camera");
            var first = owner.AddComponent<Camera>();
            var other = new GameObject("Next camera").AddComponent<Camera>();
            other.transform.SetParent(owner.transform);
            var original = new RenderTexture(16, 16, 0);
            var capture = new RenderTexture(16, 16, 0);
            var binding = new UiSmokeCapture.CameraTarget();
            try
            {
                first.targetTexture = original;
                binding.Bind(first, capture);
                binding.Bind(first, capture);
                Assert.AreSame(capture, first.targetTexture);
                binding.Bind(other, capture);
                Assert.AreSame(original, first.targetTexture);
                Assert.AreSame(capture, other.targetTexture);
                other.targetTexture = original;
                binding.Restore();
                binding.Restore();
                Assert.AreSame(original, other.targetTexture);
                Assert.True(original);
            }
            finally
            {
                Object.DestroyImmediate(owner);
                original.Release();
                capture.Release();
                Object.DestroyImmediate(original);
                Object.DestroyImmediate(capture);
            }
        }

        [Test]
        public void TextureLevelsAreGeneratedByUnity()
        {
            var registered = ContentPaths.Entries.SelectMany(entry => new[] { entry.old, entry.path });
            var published = AddressableAssetSettingsDefaultObject.Settings.groups.Where(group => group)
                .SelectMany(group => group.entries).Select(entry => entry.address).ToArray();
            // Resource addresses omit extensions. A PNG must not shadow its texture.json.
            var terrain = published.Where(key => key.StartsWith("map/shared/terrain/"));
            Assert.That(terrain.GroupBy(key => key).Where(group => group.Count() > 1).Select(group => group.Key), Is.Empty);
            var files = AssetDatabase.GetAllAssetPaths().Where(path => path.StartsWith("Assets/"));
            Assert.That(files.Concat(registered).Concat(published).Where(path => IsArchivedLevel(path)), Is.Empty);
        }

        [Test]
        public void WorldSurfacesHaveCompleteMipChainsBeforeStreaming()
        {
            var preset = AssetDatabase.LoadAssetAtPath<Preset>("Assets/Editor/Importers/FFOneEnvironment.preset");
            Assert.That(preset, Is.Not.Null);
            var migrated = WorldTextures.Where(entry => entry.addressAlias).Select(entry => entry.guid).ToHashSet();
            Assert.That(migrated.Count, Is.EqualTo(2140));
            var seen = new HashSet<string>();
            foreach (string guid in AssetDatabase.FindAssets("t:Material", new[] { EnvironmentAssetRules.Root }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(".mat", System.StringComparison.OrdinalIgnoreCase)) continue;
                var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (!material || !material.shader || material.shader.name != "FFOne/NativeWorld" ||
                    material.mainTexture is not Texture2D texture || texture.filterMode == FilterMode.Point ||
                    Mathf.Max(texture.width, texture.height) < 32) continue;

                string image = AssetDatabase.GetAssetPath(texture);
                string textureGuid = AssetDatabase.AssetPathToGUID(image);
                if (!seen.Add(textureGuid)) continue;
                AssertCompleteMipChain(texture);
                Assert.That(texture.ignoreMipmapLimit, Is.False, image);
                if (!migrated.Contains(textureGuid)) continue;
                Assert.That(image, Does.EndWith(".png"));
                Assert.That(texture.filterMode, Is.EqualTo(FilterMode.Trilinear), image);
                Assert.That(texture.wrapModeU, Is.EqualTo(TextureWrapMode.Repeat), image);
                Assert.That(texture.wrapModeV, Is.EqualTo(TextureWrapMode.Repeat), image);
                Assert.That(texture.isDataSRGB, Is.True, image);
                var importer = (TextureImporter)AssetImporter.GetAtPath(image);
                Assert.That(Preset.GetDefaultPresetsForObject(importer), Does.Contain(preset), image);
                Assert.That(importer.npotScale, Is.EqualTo(TextureImporterNPOTScale.None), image);
                Assert.That(importer.textureCompression, Is.EqualTo(TextureImporterCompression.Uncompressed), image);
            }
            Assert.That(migrated.Except(seen), Is.Empty);
        }

        [TestCase("Assets/Characters/Player/Equipment/Textures", ".png")]
        [TestCase("Assets/Environment/Terrain/Surface/Textures/Lightmaps", ".asset")]
        public void EquipmentAndTerrainLightmapsHaveCompleteMipChains(string folder, string extension)
        {
            var paths = AssetDatabase.FindAssets("t:Texture2D", new[] { folder })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => path.EndsWith(extension, System.StringComparison.OrdinalIgnoreCase)).ToArray();
            Assert.That(paths, Is.Not.Empty);
            foreach (string path in paths)
                AssertCompleteMipChain(AssetDatabase.LoadAssetAtPath<Texture2D>(path));
        }

        static void AssertCompleteMipChain(Texture2D texture)
        {
            int expected = 1;
            for (int size = Mathf.Max(texture.width, texture.height); size > 1; size >>= 1) expected++;
            Assert.That(texture.mipmapCount, Is.EqualTo(expected), AssetDatabase.GetAssetPath(texture));
        }

        [Test]
        public void PublishedPngAddressesResolveToTheSameAssetsInTheEditor()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            var entries = settings.groups.Where(group => group).SelectMany(group => group.entries);
            int checkedTextures = 0;
            foreach (var entry in entries)
            {
                string path = entry.AssetPath;
                if (!path.EndsWith(".png", System.StringComparison.OrdinalIgnoreCase)) continue;
                Assert.That(ContentPaths.ResourcePath(entry.address), Is.EqualTo(path), entry.address);
                checkedTextures++;
            }
            Assert.That(checkedTextures, Is.Positive);
        }

        [Test]
        public void AllBaseTextureIdentitiesLoadAfterMoving()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            var plan = JObject.Parse(File.ReadAllText("Tools/ContentMigration/unassigned-texture-plan.json"));
            int textures = 0;
            foreach (var move in plan["moves"])
            {
                string old = (string)move["old"], guid = (string)move["guid"];
                string path = AssetDatabase.GUIDToAssetPath(guid);
                Assert.That(File.Exists(path), Is.True, old);
                Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid), path);
                Assert.That(ContentPaths.Resolve(old), Is.EqualTo(path));
                Assert.That(ContentPaths.Resolve((string)move["from"]), Is.EqualTo(path));
                Assert.That(ContentPaths.Resolve((string)move["to"]), Is.EqualTo(path));
                Assert.That(ContentPaths.Legacy(path), Is.EqualTo(old));
                Assert.That(ContentAssets.Load<Texture2D>(ContentPaths.Resource(old)), Is.Not.Null, old);
                var entry = settings.FindAssetEntry(guid);
                Assert.That(entry, Is.Not.Null, path);
                Assert.That(entry.address, Is.EqualTo(ContentPaths.Resource(old)));
                textures++;
            }
            Assert.That(textures, Is.EqualTo(182));
        }

        internal static void AssertImageSource(string original, string model, string sourceUri, string uri)
        {
            string logical = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(original), sourceUri));
            string actual = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(model), uri));
            Assert.That(File.Exists(actual), Is.True, uri);
            Assert.That(actual, Is.EqualTo(Path.GetFullPath(ContentPaths.Resolve(logical))), sourceUri);
        }

        [Test]
        public void WorldTextureAliasesKeepBothPublishedAddresses()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            var labels = settings.GetLabels().ToHashSet();
            var owners = settings.groups.Where(group => group).SelectMany(group => group.entries)
                .SelectMany(entry => entry.labels.Append(entry.address).Select(key => (key, entry)))
                .ToLookup(pair => pair.key, pair => pair.entry);
            var textures = WorldTextures.ToDictionary(entry => entry.guid);
            Assert.That(textures.Count, Is.EqualTo(2236));
            Assert.That(textures.Values.Count(entry => !entry.addressAlias), Is.EqualTo(96));
            foreach (var texture in textures.Values)
            {
                string path = ContentPaths.CurrentPath(texture);
                Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(texture.guid), path);
                if (!texture.addressAlias) continue;
                string key = "ffone/" + texture.previousGuid;
                Assert.That(labels.Contains(key), Is.True, key);
                var published = settings.FindAssetEntry(texture.guid);
                Assert.That(published, Is.Not.Null, path);
                Assert.That(owners[key], Is.EqualTo(new[] { published }), key);
                Assert.That(published.parentGroup.GetSchema<BundledAssetGroupSchema>().IncludeLabelsInCatalog, Is.True, key);
                Assert.That(published.address, Is.EqualTo(ContentPaths.Resource(path)), path);
                Assert.That(ContentPaths.ResourcePath(key), Is.EqualTo(path), key);
                Assert.That(ContentPaths.ResourcePath(published.address), Is.EqualTo(path), published.address);
            }
        }

        [Test]
        public void BaseWorldImagesReusePublishedTextureResources()
        {
            int checkedModels = 0;
            foreach (var entry in ContentPaths.Entries.Where(e =>
                e.old.StartsWith("Assets/Resources/map/shared/effects/models/") && e.old.EndsWith(".glb")))
            {
                string model = ContentPaths.CurrentPath(entry);
                var document = NativeGlbDocument.Read(model);
                bool shared = false;
                foreach (var image in document.Json["images"] ?? new JArray())
                {
                    string uri = (string)image["extras"]?["ffoneSourceUri"] ?? (string)image["uri"];
                    if (string.IsNullOrEmpty(uri) || !uri.Contains("effects/shared/textures/")) continue;
                    AssertImageSource(entry.old, model, uri, (string)image["uri"]);
                    shared = true;
                }
                if (shared) checkedModels++;
            }
            Assert.That(checkedModels, Is.GreaterThanOrEqualTo(6));
        }
    }
}
