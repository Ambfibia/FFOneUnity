using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FFOne.Content;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class TextureOwnershipTests
    {
        static readonly Regex ExtractedLevel = new(@"(?:^|/)(?:TextureMipSources|mips|[^/]+[._]mips)(?:/|$)|(?:^|[./])mip[-_]?\d+(?:\.|$)|legacy-static-exact-mips",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static bool IsArchivedLevel(string path) => ExtractedLevel.IsMatch(path);

        [TestCase("model/body.mips/mip-01.png", true)]
        [TestCase("fx/attack.mip2.png", true)]
        [TestCase("weights/weights_00_mips/mip_01.png", true)]
        [TestCase("layers/rock/mips/mip_00.png", true)]
        [TestCase("layers/rock/albedo.png", false)]
        public void ArchivedLevelNamesAreRecognized(string path, bool expected)
            => Assert.That(IsArchivedLevel(path), Is.EqualTo(expected));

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
        public void BaseWorldImagesReusePublishedTextureResources()
        {
            var samplers = ContentPaths.Entries.Where(entry => entry.old.StartsWith("Assets/Generated/WorldModelTextures/"))
                .ToDictionary(entry => entry.guid, ContentPaths.CurrentPath);
            Assert.That(samplers.Count, Is.EqualTo(2236));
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
            foreach (var sampler in samplers)
                Assert.That(AssetDatabase.AssetPathToGUID(sampler.Value), Is.EqualTo(sampler.Key), sampler.Value);
        }
    }
}
