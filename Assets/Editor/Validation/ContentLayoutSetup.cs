using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.World;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;

namespace FFOne.Editor
{
    public static class ContentLayoutSetup
    {
        const string UiArtwork = "Assets/UI/Artwork/";
        const string UiIcons = "Assets/UI/Icons/";
        const string SkyMaterials = "Assets/Environment/Sky/Materials";
        const string WorldEffects = "Assets/Rendering/Effects";

        [InitializeOnLoadMethod]
        static void RegisterPublishedAssetLookup()
        {
            // The editor can inspect scene labels before a player catalog exists.
            WorldTileReference.EditorSceneMatches = (id, label) =>
            {
                string guid = AssetDatabase.AssetPathToGUID(EnvironmentWorldWorkspace.ScenePath(id));
                if (string.IsNullOrEmpty(guid)) return false;
                var settings = AddressableAssetSettingsDefaultObject.GetSettings(false);
                var entry = settings ? settings.FindAssetEntry(guid) : null;
                return entry != null && entry.labels.Contains(WorldTileReference.SceneKey(id)) &&
                    (label == null || entry.labels.Contains(label));
            };
            ContentPaths.PublishedAssetPath = key =>
            {
                var settings = AddressableAssetSettingsDefaultObject.GetSettings(false);
                if (!settings) return null;
                bool sound = key.StartsWith("audio/", StringComparison.Ordinal);
                string prefix = key.StartsWith("vfx/", StringComparison.Ordinal) ? "VFX-" :
                    key.StartsWith("ui/styles/", StringComparison.Ordinal) ? "UI-Styles" : "Characters-Player-";
                foreach (var group in settings.groups)
                {
                    if (!group || (sound ? group.Name != "Audio-SFX" : !group.Name.StartsWith(prefix, StringComparison.Ordinal))) continue;
                    foreach (var entry in group.entries)
                        if (entry.address == key) return entry.AssetPath;
                }
                return null;
            };
        }

        static void PublishEmbeddedAnimations(string path, ContentPaths.Entry[] clips)
        {
            var bindings = clips.Select(e => new EmbeddedAnimationCatalog.Binding
            {
                Address = ContentPaths.Resource(e.old),
                ModelGuid = e.guid,
                ClipName = e.glbClip
            }).OrderBy(binding => binding.Address, StringComparer.Ordinal).ToArray();
            var catalog = AssetDatabase.LoadAssetAtPath<EmbeddedAnimationCatalog>(path);
            if (!catalog)
            {
                catalog = ScriptableObject.CreateInstance<EmbeddedAnimationCatalog>();
                catalog.Bindings = bindings;
                AssetDatabase.CreateAsset(catalog, path);
            }
            else if (!catalog.Bindings.SequenceEqual(bindings))
            {
                catalog.Bindings = bindings;
                EditorUtility.SetDirty(catalog);
            }
        }

        // The tutorial and the tile scenes share the same skybox materials and shader.
        static bool IsWorldSkyMaterial(string path) =>
            path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase) &&
            (path.StartsWith(SkyMaterials + "/", StringComparison.Ordinal) ||
             path.StartsWith(EnvironmentWorldWorkspace.TilesRoot + "/", StringComparison.Ordinal) && path.Contains("/Skybox/"));

        static bool IsWorldEffect(string path) =>
            path.StartsWith(WorldEffects + "/", StringComparison.Ordinal) && path.EndsWith(".vfx", StringComparison.OrdinalIgnoreCase);

        static string[] WaterSurfaces(string[] dependencies)
        {
            // Direct dependencies exclude the collider and placement helper prefabs.
            return dependencies.Where(path =>
                System.Text.RegularExpressions.Regex.IsMatch(path,
                    @"^Assets/Environment/Water/Surfaces/(Water|FusionMatter)/Prefabs/\1_Part[0-9]+\.prefab$")).ToArray();
        }

        static void SetWorldLabels(AddressableAssetSettings settings, WorldTileReference tile,
            AddressableAssetEntry scene, string[] surfaces)
        {
            scene.SetLabel(tile.SceneAddress, true, true, false);
            scene.parentGroup.GetSchema<BundledAssetGroupSchema>().IncludeLabelsInCatalog = true;
            string key = WorldNeighborWater.WaterAddress(tile.X, tile.Z);
            var waterGroup = settings.FindGroup("Environment-Water");
            if (waterGroup)
            {
                foreach (var entry in waterGroup.entries)
                    if (entry.labels.Contains(key) && !surfaces.Contains(entry.AssetPath))
                        entry.SetLabel(key, false, false, false);
            }
            foreach (string path in surfaces)
            {
                var entry = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(path));
                if (entry == null) throw new InvalidDataException("Unpublished water surface: " + path);
                entry.SetLabel(key, true, true, false);
                entry.parentGroup.GetSchema<BundledAssetGroupSchema>().IncludeLabelsInCatalog = true;
            }
        }

        internal static void PublishWorldScene(WorldTileReference tile, bool noCollision)
        {
            var settings = AddressableAssetSettingsDefaultObject.GetSettings(true);
            string path = EnvironmentWorldWorkspace.ScenePath(tile.Id);
            string[] dependencies = AssetDatabase.GetDependencies(path, false);
            string[] surfaces = WaterSurfaces(dependencies);
            var shared = dependencies.Where(asset => IsWorldSkyMaterial(asset) || IsWorldEffect(asset));
            ForgeAddressables.Register(surfaces.Concat(shared).Append(path), settings);
            var scene = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(path));
            scene.SetLabel(WorldTileReference.NoCollisionLabel, noCollision, true, false);
            SetWorldLabels(settings, tile, scene, surfaces);
            settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, scene, true, true);
            foreach (var group in new[] { scene.parentGroup, settings.FindGroup("Environment-Water") })
            {
                if (!group) continue;
                AssetDatabase.SaveAssetIfDirty(group.GetSchema<BundledAssetGroupSchema>());
                AssetDatabase.SaveAssetIfDirty(group);
            }
            AssetDatabase.SaveAssetIfDirty(settings);
        }

        public static void Rebuild()
        {
            var settings=AddressableAssetSettingsDefaultObject.GetSettings(true);
            string clipCatalog = ContentPaths.ResourcePath(EmbeddedAnimationCatalog.Catalog);
            var clips = ContentPaths.Entries.Where(e => !string.IsNullOrEmpty(e.glbClip)).ToArray();
            PublishEmbeddedAnimations(clipCatalog, clips);
            settings.BuildAddressablesWithPlayerBuild=AddressableAssetSettings.PlayerBuildOption.BuildWithPlayer;
            string indexPath = ContentPaths.Resolve("Assets/Resources/NativeEditable/Index.asset");
            var index = AssetDatabase.LoadMainAssetAtPath(indexPath);
            string indexName = Path.GetFileNameWithoutExtension(indexPath);
            if (index && index.name != indexName)
            {
                index.name = indexName;
                EditorUtility.SetDirty(index);
            }
            var keys=new HashSet<string>(StringComparer.Ordinal);
            var groups=new Dictionary<string,AddressableAssetGroup>();
            var registered=new HashSet<string>(StringComparer.Ordinal);
            // Dependency queries can require an import. Resolve them before pausing
            // the importer with StartAssetEditing, otherwise Unity can wait forever.
            var sharedUiArtwork = AssetDatabase.GetDependencies(Directory.GetFiles("Assets/UI/Styles", "*.uss", SearchOption.AllDirectories)
                .Select(path => path.Replace('\\', '/')).ToArray(), true);
            // Only explicit scene publication opts a saved cell into streaming.
            var worldScenes = EnvironmentWorldWorkspace.AuthoredTiles()
                .Select(tile => (tile, path: EnvironmentWorldWorkspace.ScenePath(tile.Id)))
                .Where(item => settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(item.path)) != null)
                .ToDictionary(item => item.path, item => (item.tile, water: WaterSurfaces(AssetDatabase.GetDependencies(item.path, false))));
            var nativeDocuments = AssetDatabase.FindAssets("t:NativeDataDocument",new[]{"Assets/Data/Tables"});
            var npcMedia = MediaAssets.BoundGuids(NativeData.Load("data/tables/xdt")).Distinct().ToArray();
            string[] roots =
            {
                "Assets/Characters", "Assets/Environment", "Assets/VFX", EnvironmentWorldWorkspace.WorldRoot,
                "Assets/Cinematics", "Assets/Data", "Assets/UI"
            };
            var authoredAssets = AssetDatabase.FindAssets("t:Prefab t:Scene t:ScriptableObject", roots)
                .Concat(AssetDatabase.FindAssets("t:Material", new[] { SkyMaterials, EnvironmentWorldWorkspace.TilesRoot })
                    .Where(guid => IsWorldSkyMaterial(AssetDatabase.GUIDToAssetPath(guid))))
                .Concat(AssetDatabase.FindAssets("t:VisualEffectAsset", new[] { WorldEffects })
                    .Where(guid => IsWorldEffect(AssetDatabase.GUIDToAssetPath(guid))))
                .Concat(AssetDatabase.FindAssets("t:TerrainLayer", new[] { "Assets/Environment/Terrain/Layers" }))
                .Concat(AssetDatabase.FindAssets("t:AnimationClip", new[] { "Assets/Environment", EnvironmentWorldWorkspace.WorldRoot, "Assets/Cinematics" })
                    .Where(guid => AssetDatabase.GUIDToAssetPath(guid).EndsWith(".anim", StringComparison.OrdinalIgnoreCase)))
                .ToArray();
            string[] vfx = { "Assets/VFX" };
            var effectMaterials = AssetDatabase.FindAssets("t:Texture2D t:Material", vfx);
            var effectAddresses = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string guid in AssetDatabase.FindAssets("t:Prefab", vfx))
            {
                var effect = ContentPaths.EffectPrefabAtPath(AssetDatabase.GUIDToAssetPath(guid));
                if (effect) effectAddresses.Add(guid, effect.Address);
            }
            AddressableAssetGroup GetGroup(string name)
            {
                if(groups.TryGetValue(name,out var result))return result;
                result=settings.FindGroup(name);
                if (!result) result = CreateLocalGroup(settings, name);
                else ContentBundleLayout.Configure(settings, result);
                groups.Add(name,result);return result;
            }
            void Register(string guid, string group, string fallback)
            {
                if (!registered.Add(guid)) return;
                // Addresses are part of the runtime API. Moving an asset may change its
                // bundle, but a hand-authored address must survive catalog rebuilds.
                var existing = settings.FindAssetEntry(guid);
                string address = string.IsNullOrEmpty(existing?.address) ? fallback : existing.address;
                if (!keys.Add(address)) throw new InvalidDataException("Duplicate content address: " + address);
                settings.CreateOrMoveEntry(guid, GetGroup(group), false, false).SetAddress(address, false);
            }
            AssetDatabase.StartAssetEditing();
            try
            {
            foreach(var entry in ContentPaths.Entries)
            {
                if (entry.glbLocalId != 0 || entry.addressAlias || entry.IsSourceData) continue;
                string path=ContentPaths.CurrentPath(entry);
                if(IsPublishedVfxSource(path)) { settings.RemoveAssetEntry(entry.guid,false); continue; }
                if(path.Contains("/Editor/") || path.Contains("/Tests/") || path.Contains("/Runtime/"))
                {
                    // Remove explicit entries for sources that have become editor-only.
                    if(!string.IsNullOrEmpty(entry.guid)) settings.RemoveAssetEntry(entry.guid,false);
                    continue;
                }
                string extension=Path.GetExtension(path).ToLowerInvariant();
                bool originalResource=entry.old.StartsWith("Assets/Resources/",StringComparison.Ordinal);
                if(!originalResource && !entry.old.StartsWith("Assets/Generated/",StringComparison.Ordinal) && !entry.old.StartsWith("Assets/Shaders/",StringComparison.Ordinal)) continue;
                if(entry.old.EndsWith(".glb",StringComparison.OrdinalIgnoreCase) || extension==".bin" || extension==".wgsl") continue;
                string guid=AssetDatabase.AssetPathToGUID(path);
                if(string.IsNullOrEmpty(guid)) throw new InvalidDataException("Missing migrated asset: "+path);
                string key=originalResource ? ContentPaths.Resource(entry.old) : "ffone/"+guid;
                Register(guid, Group(path), key);
            }
            foreach (string guid in npcMedia)
                Register(guid, Group(AssetDatabase.GUIDToAssetPath(guid)), "ffone/" + guid);
            // Publish the shared controllers once so the actor bundles do not each
            // include a private copy of the state machines and their placeholder clips.
            foreach (var graph in new[] { (NpcAnimatorPublication.GraphPath, "Characters-Animation"),
                                          (PlayerAnimatorSetup.GraphPath, "Characters-Player-Animation") })
            {
                string guid = AssetDatabase.AssetPathToGUID(graph.Item1);
                if (string.IsNullOrEmpty(guid)) throw new InvalidDataException("Missing animation graph: " + graph.Item1);
                Register(guid, graph.Item2, "ffone/" + guid);
            }
            Register(AssetDatabase.AssetPathToGUID(clipCatalog), "Data-Catalogs", EmbeddedAnimationCatalog.Catalog);
            Register(AssetDatabase.AssetPathToGUID(ContentPaths.ResourcePath(NpcAnimationCues.Catalog)), "Data-Catalogs", NpcAnimationCues.Catalog);
            foreach (var model in clips.GroupBy(e => e.guid))
            {
                string path = ContentPaths.CurrentPath(model.First());
                string key = "ffone/" + model.Key;
                Register(model.Key, Group(path), key);
            }
            Debug.Log("CONTENT CATALOG: migrated addresses complete; publishing native UI.");
            // Native UI authoring must not depend on adding fictitious legacy Resources entries.
            foreach(var route in new[]{("Views", "ui/views/", "*.uxml"), ("Styles", "ui/styles/", "*.uss")})
            {
                string directory="Assets/UI/"+route.Item1;
                foreach(string file in Directory.GetFiles(directory,route.Item3,SearchOption.AllDirectories))
                {
                    string path=file.Replace('\\','/');
                    string guid=AssetDatabase.AssetPathToGUID(path);
                    if(registered.Contains(guid))continue;
                    if(string.IsNullOrEmpty(guid))throw new InvalidDataException("UI asset has not imported: "+path);
                    string relative=path.Substring(directory.Length+1);
                    string key=route.Item2+relative.Substring(0,relative.LastIndexOf('.'));
                    Register(guid, "UI-" + route.Item1, key);
                }
            }
            // Screen artwork uses locale-relative addresses. Conversion output keeps
            // its GUID addresses or stays a dependency of the view that references it.
            foreach (string directory in new[] { UiArtwork + "en", UiArtwork + "ru", UiIcons })
            {
                foreach (string file in Directory.GetFiles(directory, "*.png", SearchOption.AllDirectories))
                {
                    string path = file.Replace('\\', '/');
                    string key = ArtworkAddress(path);
                    if (key == null) continue;
                    string guid = AssetDatabase.AssetPathToGUID(path);
                    if (registered.Contains(guid)) continue;
                    if (string.IsNullOrEmpty(guid)) throw new InvalidDataException("UI artwork has not imported: " + path);
                    Register(guid, Group(path), key);
                }
            }
            foreach (var file in Directory.EnumerateFiles("Assets/Audio/Voice", "*_comm_out_??.ogg", SearchOption.AllDirectories))
            {
                string path = file.Replace('\\', '/');
                string address = VoiceAddress(path);
                if (address == null) continue;
                string guid = AssetDatabase.AssetPathToGUID(path);
                if (string.IsNullOrEmpty(guid)) throw new InvalidDataException("Voice clip has not imported: " + path);
                if (registered.Contains(guid)) continue;
                Register(guid, Group(path), address);
            }
            // Source-bound USS and UXML can both reference the same native artwork.
            // Give those textures a single explicit owner instead of implicit copies
            // in UI-Styles and UI-Views bundles.
            foreach (string path in sharedUiArtwork)
            {
                if (!path.StartsWith(UiArtwork + "en/shared/", StringComparison.Ordinal) ||
                    !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || !IsConvertedArtwork(path)) continue;
                string guid = AssetDatabase.AssetPathToGUID(path);
                if (registered.Contains(guid)) continue;
                string key = "ffone/" + guid;
                if (string.IsNullOrEmpty(guid)) throw new InvalidDataException("Missing shared UI artwork: " + path);
                Register(guid, "UI-Artwork-Retrobution", key);
            }
            // Publish native documents by the same identity used by NativeData.Load.
            Debug.Log("CONTENT CATALOG: native UI complete; publishing native documents.");
            foreach(string guid in nativeDocuments)
            {
                if(IsPublishedVfxSource(AssetDatabase.GUIDToAssetPath(guid))) { settings.RemoveAssetEntry(guid,false); continue; }
                if(registered.Contains(guid))continue;
                string path=AssetDatabase.GUIDToAssetPath(guid);
                var document=AssetDatabase.LoadAssetAtPath<NativeDataDocument>(path);
                if(!document || string.IsNullOrEmpty(document.Identity))throw new InvalidDataException("Native data identity is missing: "+path);
                string key=NativeData.Resource(document.Identity);
                Register(guid, Group(path), key);
            }
            foreach (string guid in effectMaterials)
            {
                if (registered.Contains(guid)) continue;
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)) continue;
                Register(guid, Group(path), "ffone/" + guid);
            }
            Debug.Log("CONTENT CATALOG: native documents complete; publishing authored assets.");
            foreach(string guid in authoredAssets)
            {
                if(registered.Contains(guid))continue;
                string path=AssetDatabase.GUIDToAssetPath(guid);
                if(IsPublishedVfxSource(path)) { settings.RemoveAssetEntry(guid,false); continue; }
                if(path.Contains("/Resources/") || path.Contains("/Source/") || path.Contains("/Incoming/") || path.EndsWith(".glb",StringComparison.OrdinalIgnoreCase))continue;
                if (path.StartsWith(EnvironmentWorldWorkspace.TilesRoot + "/", StringComparison.Ordinal) &&
                    path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) && !worldScenes.ContainsKey(path)) continue;
                Register(guid, Group(path), effectAddresses.TryGetValue(guid, out var address) ? address : "ffone/" + guid);
            }
            foreach (var pair in worldScenes)
            {
                var (tile, water) = pair.Value;
                if (!keys.Add(tile.SceneAddress)) throw new InvalidDataException("Duplicate scene label: " + tile.SceneAddress);
                var entry = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(pair.Key));
                SetWorldLabels(settings, tile, entry, water);
            }
            // Share the URP terrain material and detail shaders across all cell bundles.
            const string terrainShaders = "Packages/com.unity.render-pipelines.universal/Shaders/Terrain/";
            foreach (string path in new[]
            {
                "Packages/com.unity.render-pipelines.universal/Runtime/Materials/TerrainLit.mat",
                terrainShaders + "TerrainDetailLit.shader", terrainShaders + "WavingGrass.shader",
                terrainShaders + "WavingGrassBillboard.shader", "Assets/Rendering/Shaders/WorldTerrainBillboard.shader"
            })
            {
                string guid=AssetDatabase.AssetPathToGUID(path);
                if(string.IsNullOrEmpty(guid))throw new InvalidDataException("Missing terrain rendering asset: "+path);
                Register(guid, "Rendering-TerrainShaders", "ffone/" + guid);
            }
            const string hologram = "Assets/Rendering/Shaders/DexterShipHologram.shader";
            string hologramGuid = AssetDatabase.AssetPathToGUID(hologram);
            if (string.IsNullOrEmpty(hologramGuid)) throw new InvalidDataException("Missing tutorial hologram shader.");
            Register(hologramGuid, "Rendering-Shaders", "Tutorial/DexterShipHologram");
            PublishAddressAliases(settings, keys);
            Debug.Log("CONTENT CATALOG: authored assets complete; saving groups.");
            }
            finally { AssetDatabase.StopAssetEditing(); }
            settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification,null,true,true);
            EditorUtility.SetDirty(settings); AssetDatabase.SaveAssets();
            Debug.Log("CONTENT LAYOUT: "+keys.Count+" stable addresses; "+groups.Count+" local groups.");
        }
        internal static AddressableAssetGroup CreateLocalGroup(AddressableAssetSettings settings, string name)
        {
            var group = settings.CreateGroup(name, false, false, false, null,
                typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema));
            ContentBundleLayout.Configure(settings, group);
            return group;
        }

        internal static string ArtworkAddress(string path)
        {
            if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return null;
            if (path.StartsWith(UiIcons, StringComparison.Ordinal)) return "icons/" + path[UiIcons.Length..^4];
            if (!(path.StartsWith(UiArtwork + "en/", StringComparison.Ordinal) ||
                  path.StartsWith(UiArtwork + "ru/", StringComparison.Ordinal)) || IsConvertedArtwork(path))
                return null;
            return "ui/" + path[UiArtwork.Length..^4];
        }

        internal static string VoiceAddress(string path)
        {
            if (!path.StartsWith("Assets/Audio/Voice/", StringComparison.Ordinal) ||
                !path.EndsWith(".ogg", StringComparison.Ordinal)) return null;
            var parts = path.Split('/');
            if (parts.Length != 7 || parts[4] != "NPCs") return null;
            string stem = Path.GetFileNameWithoutExtension(path);
            if (stem.Length < 2) return null;
            string key = $"audio/voice/{parts[3]}/{parts[5]}/commout{stem[^2..]}";
            return ContentPaths.NanoComVoicePath(key) == path ? key : null;
        }

        static bool IsConvertedArtwork(string path)
        {
            // FusionForge names exported textures with the first 24 hex digits of their content digest.
            string stem = Path.GetFileNameWithoutExtension(path);
            return stem.Length == 24 && stem.All(Uri.IsHexDigit);
        }
        static void PublishAddressAliases(AddressableAssetSettings settings, HashSet<string> keys)
        {
            foreach (var entry in ContentPaths.Entries.Where(entry => entry.glbLocalId == 0 && (entry.addressAlias || entry.IsSourceData)))
            {
                if (IsPublishedVfxSource(entry.path)) continue;
                // Animated GLBs are also addressed by GUID for their embedded clips.
                // Static shared sources only publish their prefabs.
                string key = entry.PreviousGuidAddress;
                if (entry.old.EndsWith(".glb", StringComparison.OrdinalIgnoreCase) &&
                    (key == null || !keys.Contains("ffone/" + entry.guid))) continue;
                key ??= ContentPaths.Resource(entry.old);
                string guid = entry.IsSourceData
                    ? AssetDatabase.AssetPathToGUID(ContentPaths.ResourcePath(NativeData.Resource(key)))
                    : entry.guid;
                var sharedAsset = settings.FindAssetEntry(guid);
                if (sharedAsset == null || !keys.Add(key))
                    throw new InvalidDataException("Invalid shared Addressables alias: " + key);

                // A unique label preserves the old lookup key while the bundles
                // carry one copy under the shared asset's primary address.
                settings.AddLabel(key, false);
                sharedAsset.SetLabel(key, true, false, false);
                sharedAsset.parentGroup.GetSchema<BundledAssetGroupSchema>().IncludeLabelsInCatalog = true;
            }
        }
        static bool IsPublishedVfxSource(string path)
        {
            return path.StartsWith("Assets/VFX/World/Cells/", StringComparison.Ordinal)
                || path.EndsWith(".closure.asset", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("Assets/Data/Tables/map/tiles/", StringComparison.Ordinal)
                    && path.EndsWith("/behaviour.asset", StringComparison.Ordinal);
        }
        internal static string Group(string path)
        {
            if (IsWorldSkyMaterial(path)) return "Environment-Sky";
            if (IsWorldEffect(path)) return "VFX-Particles";
            string specialized = ContentBundleLayout.SpecializedGroup(path);
            if (specialized != null) return specialized;
            string relative = path.Substring("Assets/".Length);
            var parts=relative.Split('/');
            // Bundle packing follows use and source identity, not an artist's folder move.
            string legacyPath = ContentPaths.Legacy(path);
            int shinies = legacyPath.IndexOf("/characters/shinies/", StringComparison.Ordinal);
            if (shinies >= 0)
                return "Characters-Collectibles-" + legacyPath.Substring(shinies + "/characters/shinies/".Length).Split('/')[0];
            if(legacyPath.StartsWith("Assets/Generated/WorldTerrainShared/",StringComparison.Ordinal))
            {
                string file=Path.GetFileNameWithoutExtension(legacyPath);
                if(file.StartsWith("TerrainMaterial_",StringComparison.Ordinal) || file.StartsWith("GrassMaterial_",StringComparison.Ordinal))return "Terrain-Materials";
                return "Terrain-Textures";
            }
            // Tutorial terrain shares a tile with the streamed world, but its own
            // render assets and Timeline clips are loaded with the tutorial.
            if (path.StartsWith("Assets/Cinematics/Tutorial/", StringComparison.Ordinal) ||
                legacyPath.StartsWith("Assets/Resources/Tutorial/", StringComparison.Ordinal) &&
                !path.StartsWith("Assets/Environment/", StringComparison.Ordinal))
                return "Worlds-Tutorial";
            if (path.StartsWith(EnvironmentWorldWorkspace.TilesRoot + "/", StringComparison.Ordinal))
                return "World-" + parts[2];
            if (path.StartsWith(EnvironmentWorldWorkspace.WorldRoot + "/", StringComparison.Ordinal) ||
                legacyPath == "Assets/Resources/World/Particle.shader")
                return "Worlds-Overworld";
            const string tileDocuments="Data/Tables/map/tiles/";
            if(relative.StartsWith(tileDocuments,StringComparison.Ordinal))return "World-"+relative.Substring(tileDocuments.Length).Split('/')[0];
            if (legacyPath.StartsWith("Assets/Generated/WorldModelTextures/", StringComparison.Ordinal))
            {
                // Keep the original hash bucket when a texture gets a descriptive filename.
                string key = Path.GetFileNameWithoutExtension(legacyPath);
                return "Environment-ExactTextures-" + key[0];
            }
            if (parts[0] == "Characters" && parts.Length > 3) return string.Join("-", parts.Take(3));
            if(parts[0]=="Data" && parts.Length>3) return string.Join("-",parts.Take(3));
            return string.Join("-",parts.Take(Math.Min(2,parts.Length-1)));
        }
        public static void Validate()
        {
            var errors=new List<string>(); int checkedCount=0;
            foreach(var entry in ContentPaths.Entries)
            {
                string path=ContentPaths.CurrentPath(entry);
                if(!File.Exists(path)) { errors.Add("Missing "+path); continue; }
                if(!string.IsNullOrEmpty(entry.guid) && AssetDatabase.AssetPathToGUID(path)!=entry.guid) errors.Add("GUID changed "+path);
                checkedCount++;
            }
            Directory.CreateDirectory("Logs");
            File.WriteAllLines("Logs/ContentLayoutValidation.txt",new[]{"Checked assets: "+checkedCount,"Errors: "+errors.Count}.Concat(errors));
            if(errors.Count>0) throw new InvalidDataException(string.Join("\n",errors.Take(20)));
            Debug.Log("CONTENT LAYOUT VALID: "+checkedCount+" assets retain their GUIDs.");
        }
        public static void ValidateSources()
        {
            var models = ContentPaths.Entries.Where(e => e.old.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
                .Select(ContentPaths.CurrentPath).Distinct().ToArray();
            foreach (string path in models)
                if (AssetDatabase.GetMainAssetTypeAtPath(path) != typeof(GameObject))
                    throw new InvalidDataException("Source model failed to import: " + path);
            Debug.Log("CONTENT SOURCE MODELS VALID: " + models.Length);
        }
    }
}
