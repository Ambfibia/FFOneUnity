using System;
using System.IO;
using System.Linq;
using FFOne.Content;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.Video;
using Object = UnityEngine.Object;

namespace FFOne.Editor
{
    public static class EquipmentPublication
    {
        const string Root = "Assets/Characters/Player/Equipment/";

        public static void Publish()
        {
            var settings = AddressableAssetSettingsDefaultObject.GetSettings(false);
            if (!settings) throw new InvalidDataException("Missing Addressable settings.");

            // The previous Sword Of Billy package also owns the live Stormalong Anchor.
            // Keep that prefab and its address intact for the anchor and existing scenes.
            PublishModel(settings, "Weapons/Melee/sword_of_billy", "weapon", "sword_of_billy_original", "Weapons-Melee");
            PublishModel(settings, "Weapons/Melee/glove_smackhand", "weapon", "glove_smackhand", "Weapons-Melee");
            PublishModel(settings, "Bottoms/pants_treasurehunter", "pants", "m_pants_treasurehunter", "Bottoms-0");
            PublishModel(settings, "Shoes/shoes_treasurehunter", "shoes", "m_shoes_treasurehunter", "Shoes-0");
            PublishModel(settings, "Bottoms/pants_brainstorm", "pants", "f_pants_brainstorm", "Bottoms-0");
            PublishModel(settings, "Shoes/shoes_brainstorm", "shoes", "f_shoes_brainstorm", "Shoes-0");
            PublishModel(settings, "Tops/shirt_dustin", "shirt", "f_shirt_dustin", "Tops-0");
            foreach (string family in new[] { "2d", "belladonna", "bloohoodie", "brainstorm", "june", "numbuhthree", "wilthoodie" })
            {
                PublishModel(settings, "Tops/shirt_" + family, "shirt", "m_shirt_" + family, "Tops-0");
                PublishModel(settings, "Tops/shirt_" + family, "shirt", "f_shirt_" + family, "Tops-0");
            }
            PublishModel(settings, "Headwear/Hats/hat_dpcaptain", "hat", "hat_dpcaptain", "Headwear-Hats");
            PublishModel(settings, "Headwear/Hats/hat_eggscellent", "hat", "hat_eggscellent", "Headwear-Hats");
            PublishModel(settings, "Facewear/Masks/glass_maskofthehollow", "glasses", "glass_maskofthehollow", "Facewear-Masks");
            PublishTelevision();
            AssetDatabase.SaveAssetIfDirty(settings);
        }

        static void PublishTelevision()
        {
            const string folder = Root + "Back/Accessories/back_eustacestv/";
            const string prefab = folder + "Prefabs/back_eustacestv.prefab";
            var clip = AssetDatabase.LoadAssetAtPath<VideoClip>(folder + "Textures/eustacestv-video128.mp4");
            var screen = AssetDatabase.LoadAssetAtPath<Material>(folder + "Materials/back_eustacestv_sub.mat");
            if (!clip || !screen) throw new InvalidDataException("Missing TV screen or clip.");
            using var scope = new PrefabUtility.EditPrefabContentsScope(prefab);
            var renderer = scope.prefabContentsRoot.GetComponentsInChildren<Renderer>(true)
                .Single(r => r.sharedMaterial == screen);
            var player = renderer.GetComponent<VideoPlayer>();
            if (!player) player = renderer.gameObject.AddComponent<VideoPlayer>();
            player.source = VideoSource.VideoClip;
            player.clip = clip;
            player.renderMode = VideoRenderMode.MaterialOverride;
            player.targetMaterialRenderer = renderer;
            player.targetMaterialProperty = "_MainTex";
            player.audioOutputMode = VideoAudioOutputMode.None;
            player.isLooping = true;
            player.playOnAwake = true;
            // The material holds the first source frame while the decoder starts.
            player.waitForFirstFrame = false;
        }

        static void PublishModel(AddressableAssetSettings settings, string folder, string category, string name, string groupName)
        {
            var group = settings.FindGroup("Characters-Player-Equipment-" + groupName);
            if (!group) throw new InvalidDataException("Missing equipment group " + groupName);
            string directory = Root + folder;
            string package = folder.Substring(folder.LastIndexOf('/') + 1);
            string model = directory + "/Models/" + name + ".glb";
            string prefab = directory + "/Prefabs/" + name + ".prefab";
            string key = NativeModelAssets.EditableResourcePath($"characters/player/items/{category}/{package}/models/{name}/model");
            var source = AssetDatabase.LoadAssetAtPath<GameObject>(model);
            if (!source) throw new InvalidDataException("Missing model " + model);
            var current = AssetDatabase.LoadAssetAtPath<GameObject>(prefab);
            if (!current)
            {
                if (File.Exists(prefab)) throw new InvalidDataException("Unreadable prefab " + prefab);
                var instance = Object.Instantiate(source);
                try
                {
                    instance.name = "model";
                    foreach (var renderer in instance.GetComponentsInChildren<Renderer>(true))
                    {
                        renderer.sharedMaterials = renderer.sharedMaterials.Select(material =>
                        {
                            if (!material) throw new InvalidDataException("No source material in " + model);
                            string role = material.name.Contains("-sub-", StringComparison.OrdinalIgnoreCase) ? "sub" : "main";
                            string path = $"{directory}/Materials/{name}_{role}.mat";
                            var replacement = AssetDatabase.LoadAssetAtPath<Material>(path);
                            if (!replacement) throw new InvalidDataException("Missing equipment material " + path);
                            return replacement;
                        }).ToArray();
                        if (renderer is SkinnedMeshRenderer skinned) skinned.updateWhenOffscreen = true;
                    }
                    current = PrefabUtility.SaveAsPrefabAsset(instance, prefab);
                }
                finally
                {
                    Object.DestroyImmediate(instance);
                }
            }
            if (!current) throw new InvalidDataException("Could not publish " + prefab);
            var renderers = current.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0) throw new InvalidDataException("Empty equipment " + prefab);
            foreach (var renderer in renderers)
            {
                var mesh = renderer is SkinnedMeshRenderer skin ? skin.sharedMesh :
                    renderer.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
                if (!mesh || AssetDatabase.GetAssetPath(mesh) != model || renderer.sharedMaterials.Length == 0 ||
                    renderer.sharedMaterials.Any(m => !m || !m.shader || m.shader.name != "FFOne/NativeToon"))
                    throw new InvalidDataException("Check equipment mesh and materials in " + prefab);
            }
            string guid = AssetDatabase.AssetPathToGUID(prefab);
            var entry = settings.FindAssetEntry(guid);
            if (entry != null && (entry.address != key || entry.parentGroup != group))
                throw new InvalidDataException("Existing equipment address differs for " + prefab);
            if (entry == null)
            {
                if (settings.groups.Any(g => g && g.entries.Any(e => e.address == key)))
                    throw new InvalidDataException("Equipment address already in use " + key);
                settings.CreateOrMoveEntry(guid, group).SetAddress(key);
                AssetDatabase.SaveAssetIfDirty(group);
            }
        }
    }
}
