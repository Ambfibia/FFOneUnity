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
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class ContentBundleLayoutTests
    {
        [Test]
        public void TerrainDataKeepsItsPublishedAddressesAndOwners()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            var catalog = ContentAssets.Load<NativeContentCatalog>("NativeContent");
            int documents = 0, albedos = 0;
            foreach (var item in catalog.Entries.Concat(catalog.Supplements))
            {
                if (!item.Identity.StartsWith("map/", StringComparison.Ordinal)) continue;
                Assert.That(item.Identity, Does.Not.EndWith(".bin"));
                bool document = item.Identity.EndsWith("/terrain/terrain.json", StringComparison.Ordinal);
                bool albedo = item.Identity.StartsWith("map/shared/terrain/details/", StringComparison.Ordinal) &&
                    item.Identity.EndsWith("/albedo.png", StringComparison.Ordinal);
                if (!document && !albedo) continue;

                string path = ContentPaths.ResourcePath(item.Resource);
                Assert.That(path, Is.EqualTo(ContentPaths.Resolve("Assets/Resources/" + item.Identity)), item.Identity);
                var entry = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(path));
                Assert.That(entry, Is.Not.Null, item.Identity);
                Assert.That(entry.address, Is.EqualTo(item.Resource));
                Assert.That(entry.labels.Any(key => key.EndsWith(".bin", StringComparison.Ordinal)), Is.False, path);
                Assert.That(ContentLayoutSetup.Group(path), Is.EqualTo(entry.parentGroup.Name), path);
                if (document)
                {
                    documents++;
                    Assert.That(item.Kind, Is.EqualTo(NativeContentCatalog.AssetKind.Data));
                    Assert.That(item.Resource, Is.EqualTo(NativeData.Resource(item.Identity)));
                    Assert.That(catalog.Load(item.Identity), Is.TypeOf<NativeDataDocument>());
                }
                else
                {
                    albedos++;
                    Assert.That(path, Does.StartWith("Assets/Environment/Vegetation/GroundCover/"));
                    Assert.That(item.Kind, Is.EqualTo(NativeContentCatalog.AssetKind.Texture));
                    Assert.That(catalog.Load(item.Identity), Is.TypeOf<Texture2D>());
                }
            }
            Assert.That(documents, Is.EqualTo(170));
            Assert.That(albedos, Is.EqualTo(111));
        }

        [Test]
        public void TerrainDensityLayersBelongToNativeSceneData()
        {
            var catalog = ContentAssets.Load<NativeContentCatalog>("NativeContent");
            int layers = 0, masks = 0, cells = 0;
            foreach (var item in catalog.Entries.Concat(catalog.Supplements))
            {
                if (!item.Identity.EndsWith("/terrain/terrain.json", StringComparison.Ordinal)) continue;
                string tile = item.Identity.Split('/')[2];
                string scene = EnvironmentWorldWorkspace.ScenePath(tile);
                string folder = EnvironmentWorldWorkspace.Folder(tile) + "/Terrain/";
                string path = AssetDatabase.GetDependencies(scene, false).Single(asset =>
                    asset.StartsWith(folder, StringComparison.Ordinal) && AssetDatabase.GetMainAssetTypeAtPath(asset) == typeof(TerrainData));
                var data = AssetDatabase.LoadAssetAtPath<TerrainData>(path);
                Assert.That(data.heightmapResolution, Is.GreaterThanOrEqualTo(513), scene);
                Assert.That(data.terrainLayers, Is.Not.Empty, scene);
                Assert.That(data.terrainLayers.All(layer => layer), Is.True, scene);

                var document = (NativeDataDocument)catalog.Load(item.Identity);
                var density = document.Nodes.Where(node => node.Key == "path" &&
                        node.Value?.StartsWith("details/density/", StringComparison.Ordinal) == true)
                    .Select(node => node.Value).ToArray();
                if (density.Length == 0) continue;
                layers += density.Length;
                var sources = density.Distinct(StringComparer.Ordinal).ToArray();
                masks += sources.Length;
                foreach (string source in sources)
                    Assert.That(catalog.Resolve(item.Identity, source), Is.Null, item.Identity + " " + source);

                Assert.That(data.detailWidth, Is.EqualTo(512), scene);
                Assert.That(data.detailHeight, Is.EqualTo(512), scene);
                Assert.That(data.detailPrototypes, Is.Not.Empty, scene);
                cells++;
            }
            Assert.That(cells, Is.EqualTo(90));
            Assert.That(layers, Is.EqualTo(1673));
            Assert.That(masks, Is.EqualTo(1127));
        }

        [Test]
        public void TileScenesAndTutorialTimelinesKeepTheirPublishedGroups()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            void Check(string path, string group, string expectedAddress = null)
            {
                var entry = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(path));
                Assert.That(entry, Is.Not.Null, path);
                Assert.That(entry.parentGroup.Name, Is.EqualTo(group), path);
                Assert.That(ContentLayoutSetup.Group(path), Is.EqualTo(group), path);
                if (expectedAddress != null) Assert.That(entry.address, Is.EqualTo(expectedAddress), path);
            }

            foreach (var tile in World.WorldTileReference.All())
            {
                string path = EnvironmentWorldWorkspace.ScenePath(tile.Id);
                Check(path, "World-" + tile.Id, "ffone/" + AssetDatabase.AssetPathToGUID(path));
            }

            Check(ContentPaths.ResourcePath("Tutorial/Content"), "Worlds-Tutorial");
            string terrain = ContentPaths.ResourcePath("Tutorial/Geometry/Terrain");
            Check(terrain, "Worlds-Tutorial", "Tutorial/Geometry/Terrain");
            Assert.That(AssetDatabase.GetDependencies(EnvironmentWorldWorkspace.ScenePath("map_01_01"), false),
                Does.Contain(terrain));
            var tutorial = ContentAssets.Load<Tutorial.TutorialContent>("Tutorial/Content");
            Assert.That(tutorial.Cinematics, Has.Length.EqualTo(10));
            foreach (var scene in tutorial.Cinematics)
            {
                Check(AssetDatabase.GetAssetPath(scene), "Worlds-Tutorial");
                Check(AssetDatabase.GetAssetPath(scene.Timeline), "Worlds-Tutorial");
            }
        }

        [Test]
        public void WorldScenesAndTutorialUseTheSharedSkyBundle()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            var tutorial = ContentAssets.Load<Tutorial.TutorialContent>("Tutorial/Content");
            string future = AssetDatabase.GetAssetPath(tutorial.Skybox);
            Assert.That(future, Is.EqualTo(EnvironmentWorldWorkspace.Folder("map_01_01") + "/Skybox/TutorialSkybox.mat"));
            const string past = "Assets/Environment/Sky/Materials/PastSkybox.mat";
            var scenes = EnvironmentWorldWorkspace.TileIds().Select(EnvironmentWorldWorkspace.ScenePath).ToArray();
            var dependencies = AssetDatabase.GetDependencies(scenes, false);
            foreach (string path in new[] { past, future })
            {
                Assert.That(dependencies, Does.Contain(path), "World scenes must reference the shared skybox.");
                string guid = AssetDatabase.AssetPathToGUID(path);
                var entry = settings.FindAssetEntry(guid);
                Assert.That(entry, Is.Not.Null, path);
                Assert.That(entry.address, Is.EqualTo("ffone/" + guid), path);
                Assert.That(entry.parentGroup.Name, Is.EqualTo("Environment-Sky"), path);
                Assert.That(ContentLayoutSetup.Group(path), Is.EqualTo(entry.parentGroup.Name), path);
                var schema = entry.parentGroup.GetSchema<BundledAssetGroupSchema>();
                Assert.That(schema.BundleMode, Is.EqualTo(BundledAssetGroupSchema.BundlePackingMode.PackTogether));
                Assert.That(schema.IncludeAddressInCatalog && entry.parentGroup.IncludeInBuild, Is.True, path);
            }
        }

        [TestCase("WindLeaves")]
        [TestCase("InfectedSpores")]
        public void AmbientEffectsShareAWorldParticleBundle(string name)
        {
            string path = "Assets/Rendering/Effects/" + name + ".vfx";
            string guid = AssetDatabase.AssetPathToGUID(path);
            var entry = AddressableAssetSettingsDefaultObject.Settings.FindAssetEntry(guid);
            Assert.That(entry, Is.Not.Null, path);
            Assert.That(entry.address, Is.EqualTo("ffone/" + guid), path);
            Assert.That(entry.parentGroup.Name, Is.EqualTo("VFX-Particles"), path);
            Assert.That(ContentLayoutSetup.Group(path), Is.EqualTo(entry.parentGroup.Name), path);
            var schema = entry.parentGroup.GetSchema<BundledAssetGroupSchema>();
            Assert.That(schema.BundleMode, Is.EqualTo(BundledAssetGroupSchema.BundlePackingMode.PackTogether));
            Assert.That(schema.IncludeAddressInCatalog && entry.parentGroup.IncludeInBuild, Is.True, path);
            var scenes = EnvironmentWorldWorkspace.TileIds().Select(EnvironmentWorldWorkspace.ScenePath).ToArray();
            Assert.That(AssetDatabase.GetDependencies(scenes, false), Does.Contain(path));
        }

        [Test]
        public void WorldCoordinatesSelectOnlyTheirPublishedSceneAndKeepDocumentAliases()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            var labels = settings.GetLabels().ToHashSet(StringComparer.Ordinal);
            var owners = settings.groups.Where(group => group).SelectMany(group => group.entries)
                .SelectMany(entry => entry.labels.Select(label => (label, entry)))
                .ToLookup(pair => pair.label, pair => pair.entry, StringComparer.Ordinal);
            var tiles = World.WorldTileReference.All();
            Assert.That(tiles, Has.Length.EqualTo(170));
            Assert.That(labels, Does.Contain(World.WorldTileReference.NoCollisionLabel));
            foreach (var tile in tiles)
            {
                string path = EnvironmentWorldWorkspace.ScenePath(tile.Id);
                string key = $"map/tiles/{tile.Id}/unity";
                Assert.That(tile.SceneAddress, Is.EqualTo(key));
                Assert.That(labels, Does.Contain(key));
                Assert.That(owners[key].Select(entry => entry.AssetPath), Is.EqualTo(new[] { path }), key);
                var scene = owners[key].Single();
                var schema = scene.parentGroup.GetSchema<BundledAssetGroupSchema>();
                Assert.That(schema.IncludeLabelsInCatalog && schema.IncludeAddressInCatalog, Is.True, key);
                string document = $"map/tiles/{tile.Id}/scene";
                Assert.That(owners[document].Select(entry => entry.address),
                    Is.EqualTo(new[] { "NativeData/" + document + ".json" }), document);
            }
            var empty = owners[World.WorldTileReference.NoCollisionLabel].Select(entry => entry.AssetPath).ToArray();
            Assert.That(empty, Has.Length.EqualTo(16));
            Assert.That(empty, Is.SubsetOf(tiles.Select(tile => EnvironmentWorldWorkspace.ScenePath(tile.Id))));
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
            var files = Directory.GetFiles(root, "*.ogg", SearchOption.AllDirectories);
            var published = new HashSet<string>(StringComparer.Ordinal);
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
                Assert.IsTrue(published.Add(clip.path), clip.path);
                var parts = clip.path.Substring(root.Length).Split('/');
                string name = Path.GetFileNameWithoutExtension(clip.path);
                string prefix = parts[0] == "Voice" ? "voice_" + parts[1] : parts[0].ToLowerInvariant();
                Assert.That(name, Does.StartWith(prefix + "_"));
                Assert.That(format.IsMatch(name), Is.True, clip.path);
                Assert.That(names.Add(name), Is.True, clip.path);
                string group = ContentBundleLayout.SpecializedGroup(clip.path) ?? "Audio-" + parts[0];
                Assert.That(entry.parentGroup.Name, Is.EqualTo(group), clip.path);
            }
            // Clips added directly to the project have no migrated Resources path.
            foreach (string file in files)
            {
                string path = file.Replace('\\', '/');
                if (published.Contains(path)) continue;
                string name = Path.GetFileNameWithoutExtension(path);
                Assert.IsTrue(format.IsMatch(name), path);
                Assert.IsTrue(names.Add(name), path);
                if (path == "Assets/Audio/Ambience/World/ambience_cliff_wind.ogg")
                {
                    Assert.That(AssetDatabase.GetDependencies(FrontendProject.ScenePath), Does.Contain(path));
                    continue;
                }
                var entry = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(path));
                Assert.IsNotNull(entry, path);
                string voice = ContentLayoutSetup.VoiceAddress(path);
                if (voice != null)
                {
                    Assert.That(name, Does.StartWith("voice_" + path.Split('/')[3] + "_"));
                    Assert.That(entry.address, Is.EqualTo(voice), path);
                    Assert.That(entry.parentGroup.Name, Is.EqualTo(ContentBundleLayout.SpecializedGroup(path)), path);
                }
                else
                {
                    Assert.That(name, Does.StartWith("sfx_"));
                    Assert.That(entry.address, Does.StartWith("audio/sfx/"), path);
                    Assert.That(entry.parentGroup.Name, Is.EqualTo("Audio-SFX"), path);
                }
            }
            Assert.That(names.Count, Is.EqualTo(files.Length));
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
