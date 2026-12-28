using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Editor;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;

namespace FFOne.Tests
{
    public sealed class ContentBundleLayoutTests
    {
        [Test]
        public void TileScenesAndTutorialTimelinesKeepTheirPublishedGroups()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            void Check(string path, string group)
            {
                var entry = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(path));
                Assert.That(entry, Is.Not.Null, path);
                Assert.That(entry.parentGroup.Name, Is.EqualTo(group), path);
                Assert.That(ContentLayoutSetup.Group(path), Is.EqualTo(group), path);
            }

            Check(EnvironmentWorldWorkspace.WorldPath, "Worlds-Overworld");
            var world = ContentAssets.Load<World.WorldCatalog>("World/Catalog");
            foreach (var tile in world.Tiles)
            {
                Check(EnvironmentWorldWorkspace.ScenePath(tile.Id), "World-" + tile.Id);
                Check(EnvironmentWorldWorkspace.DefinitionPath(tile.Id), "World-" + tile.Id);
            }

            Check(ContentPaths.ResourcePath("Tutorial/Content"), "Worlds-Tutorial");
            Check(ContentPaths.ResourcePath("Tutorial/Geometry/Terrain"), "Worlds-Tutorial");
            var tutorial = ContentAssets.Load<Tutorial.TutorialContent>("Tutorial/Content");
            Assert.That(tutorial.Cinematics, Has.Length.EqualTo(10));
            foreach (var scene in tutorial.Cinematics)
            {
                Check(AssetDatabase.GetAssetPath(scene), "Worlds-Tutorial");
                Check(AssetDatabase.GetAssetPath(scene.Timeline), "Worlds-Tutorial");
            }
        }

        [Test]
        public void LoadingArtworkDoesNotShareAGroupWithLoginOrCreation()
        {
            string Group(string suffix) => ContentBundleLayout.SpecializedGroup("Assets/UI/Artwork/" + suffix);
            Assert.That(Group("en/gameplay/loading/load.png"), Is.EqualTo(Group("en/gameplay/loading/loadingbar.png")));
            Assert.That(Group("en/gameplay/loading/load.png"), Is.Not.EqualTo(Group("en/launcher/login/login_screen_bg_16x10.png")));
            Assert.That(Group("en/gameplay/loading/load.png"), Is.Not.EqualTo(Group("en/character/creation/camera/CCRotateLeftNormal.png")));
            Assert.That(Group("en/gameplay/loading/load.png"), Is.Not.EqualTo(Group("ru/gameplay/loading/load.png")));
        }

        [Test]
        public void ItemMeshesMaterialsAndTexturesRemainTogether()
        {
            const string root = "Assets/Characters/Player/Equipment/Tops/shirt_vanrookvest/";
            string group = ContentBundleLayout.SpecializedGroup(root + "Prefabs/f_shirt_vanrookvest.prefab");
            Assert.That(ContentBundleLayout.SpecializedGroup(root + "Materials/f_shirt_vanrookvest_main.mat"), Is.EqualTo(group));
            Assert.That(ContentBundleLayout.SpecializedGroup(root + "Textures/m_shirt_vanrookvest.png"), Is.EqualTo(group));
            Assert.That(group, Does.StartWith("Characters-Player-Equipment-Tops-"));
            Assert.That(ContentBundleLayout.SpecializedGroup(root.Replace("/Tops/", "/Bottoms/") + "Prefabs/model.prefab"), Is.Not.EqualTo(group));
        }

        [TestCase("Facewear/Glasses", "glass_dexter", "glass_dexter")]
        [TestCase("Facewear/Masks", "glass_gasmask2", "glass_gasmask2")]
        [TestCase("Facewear/FacialHair", "face_santabeard", "face_santabeard")]
        [TestCase("Headwear/Eyewear", "photographer_headgear", "hat_photogoggles_variant_0002")]
        [TestCase("Back/Tails", "back_herriman_tail", "npc_mrherriman")]
        [TestCase("Weapons/Shatterguns", "rifle_atomicsuckulator", "rifle_atomicsuckulator")]
        public void EquipmentPrefabAndModelBelongToTheirWearableOrWeaponFamily(string family, string item, string name)
        {
            string folder = $"Assets/Characters/Player/Equipment/{family}/{item}";
            string prefab = $"{folder}/Prefabs/{name}.prefab";
            string model = $"{folder}/Models/{name}.glb";
            Assert.That(AssetDatabase.GetDependencies(prefab), Does.Contain(model));
            string expected = "Characters-Player-Equipment-" + family.Replace('/', '-');
            Assert.That(ContentBundleLayout.SpecializedGroup(model), Is.EqualTo(expected));
            var entry = AddressableAssetSettingsDefaultObject.Settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(prefab));
            Assert.That(entry, Is.Not.Null, prefab);
            Assert.That(entry.parentGroup.Name, Is.EqualTo(expected));
        }

        [Test]
        public void VoiceRoutingKeepsLanguagesSeparateAndSpeakerLinesTogether()
        {
            string Group(string cue) => ContentBundleLayout.SpecializedGroup(ContentPaths.ResourcePath("audio/voice/" + cue));
            string english = Group("en/computress/tut01");
            Assert.That(english, Does.StartWith("Audio-Voice-en-"));
            Assert.That(Group("en/computress/tut02"), Is.EqualTo(english));
            Assert.That(Group("en/computress/greeting01"), Is.EqualTo(english));
            Assert.That(Group("ru/computress/greeting01"), Is.Not.EqualTo(english));
        }

        [Test]
        public void AudioClipsHaveUniqueNamesAndKeepTheirPublishedRoutes()
        {
            const string root = "Assets/Audio/";
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var format = new Regex(@"^[a-z0-9]+(_[a-z0-9]+)*$");
            foreach (var clip in ContentPaths.Entries.Where(e => e.old.StartsWith("Assets/Resources/audio/", StringComparison.Ordinal)
                && e.old.EndsWith(".ogg", StringComparison.Ordinal)))
            {
                var entry = settings.FindAssetEntry(clip.guid);
                Assert.That(entry, Is.Not.Null, clip.old);
                string address = ContentPaths.Resource(clip.old);
                Assert.That(ContentPaths.ResourcePath(address), Is.EqualTo(clip.path), address);
                if (clip.addressAlias)
                {
                    Assert.That(entry.labels, Does.Contain(address));
                    continue;
                }
                Assert.That(entry.address, Is.EqualTo(address));
                Assert.That(AssetDatabase.GUIDToAssetPath(clip.guid), Is.EqualTo(clip.path));
                Assert.That(clip.path, Does.StartWith(root));
                var parts = clip.path.Substring(root.Length).Split('/');
                string name = Path.GetFileNameWithoutExtension(clip.path);
                string prefix = parts[0] == "Voice" ? "voice_" + parts[1] : parts[0].ToLowerInvariant();
                Assert.That(name, Does.StartWith(prefix + "_"));
                Assert.That(format.IsMatch(name), Is.True, clip.path);
                Assert.That(names.Add(name), Is.True, clip.path);
                string group = ContentBundleLayout.SpecializedGroup(clip.path) ?? "Audio-" + parts[0];
                Assert.That(entry.parentGroup.Name, Is.EqualTo(group), clip.path);
            }
            Assert.That(names.Count, Is.EqualTo(Directory.GetFiles(root, "*.ogg", SearchOption.AllDirectories).Length));
        }

        [Test]
        public void LocalBundlesShareTypeTreesWithoutDiscardingSerializationMetadata()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            Assert.IsTrue(settings.ExtractTypeTreeData);
            Assert.IsFalse(settings.DisableWriteTypeTree);
        }

        [Test]
        public void PublishedGroupsRetainSemanticAddressesAndUseDemandLoading()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            foreach (string address in new[] { "ui/en/gameplay/loading/retrobution-load", "audio/music/00_main_theme", "NativeEditable/Index" })
            {
                var entry = settings.groups.Where(g => g).SelectMany(g => g.entries).Single(e => e.address == address);
                var schema = entry.parentGroup.GetSchema<BundledAssetGroupSchema>();
                Assert.That(schema.IncludeAddressInCatalog, Is.True, address);
                Assert.That(schema.AssetLoadMode.ToString(), Is.EqualTo("RequestedAssetAndDependencies"), address);
                Assert.That(schema.Compression, Is.EqualTo(BundledAssetGroupSchema.BundleCompressionMode.LZ4), address);
            }
            Assert.That(settings.FindGroup("Audio-Music").GetSchema<BundledAssetGroupSchema>().BundleMode,
                Is.EqualTo(BundledAssetGroupSchema.BundlePackingMode.PackSeparately));
            Assert.That(settings.FindGroup("UI-Artwork-en-gameplay-loading"), Is.Not.Null);
        }

        [Test]
        public async Task ConcurrentNativeDocumentReadsSurviveACanceledConsumer()
        {
            const string identity = "data/character_creation/customization";
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            var first = NativeData.ObjectAsync(identity);
            var second = NativeData.ObjectAsync(identity);
            var abandoned = NativeData.ObjectAsync(identity, canceled.Token);
            try { await abandoned; Assert.Fail("A pre-canceled consumer must not publish data."); }
            catch (OperationCanceledException) { }
            Assert.That(JToken.DeepEquals(await first, await second), Is.True);
            Assert.That(JToken.DeepEquals(await NativeData.ObjectAsync(identity), await first), Is.True);
        }
    }
}
