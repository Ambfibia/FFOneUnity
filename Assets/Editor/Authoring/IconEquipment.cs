using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Content;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEngine;

namespace FFOne.Editor
{
    // The equipment prefab describes a mesh. Item variants supply its textures
    // at equip time, so the shared prefab material may intentionally be blank.
    internal sealed class IconEquipment
    {
        internal sealed class Variant
        {
            public string Address, Caption, Category, Primary, Secondary, Skin;

            static Texture2D Texture(string path)
            {
                if (string.IsNullOrEmpty(path)) return null;
                var texture = ContentAssets.Load<Texture2D>(path.Substring(0, path.LastIndexOf('.')));
                return texture ? texture : throw new FileNotFoundException("Не найдена текстура " + path);
            }

            public void Apply(GameObject model, List<Material> temporary)
            {
                var primary = Texture(Primary);
                var secondary = Texture(Secondary);
                var skin = Texture(Skin);
                foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
                {
                    if (renderer is not (MeshRenderer or SkinnedMeshRenderer)) continue;
                    var materials = renderer.sharedMaterials;
                    for (int i = 0; i < materials.Length; ++i)
                    {
                        if (!materials[i]) continue;
                        var copy = new Material(materials[i]) { hideFlags = HideFlags.HideAndDontSave };
                        temporary.Add(copy);
                        NativeAvatarMaterials.Bind(copy, Category, primary, secondary, skin, Color.white, Color.white);
                        materials[i] = copy;
                    }
                    renderer.sharedMaterials = materials;
                }
            }
        }

        ILookup<string, Variant> byAddress;

        internal static bool IsEquipment(GameObject prefab) => prefab &&
            AssetDatabase.GetAssetPath(prefab).StartsWith("Assets/Characters/Player/Equipment/", StringComparison.Ordinal);

        internal static GameObject Resolve(GameObject prefab)
        {
            if (!IsEquipment(prefab) || EditorApplication.isPlayingOrWillChangePlaymode) return prefab;
            string path = AssetDatabase.GetAssetPath(prefab);
            if (!path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)) return prefab;
            var published = NativeModelAssets.Resolve(prefab);
            if (published != prefab) return published;
            // Equipment published after migration follows EquipmentPublication's
            // Models / Prefabs layout but has no legacy resource alias.
            string companion = Path.ChangeExtension(path.Replace("/Models/", "/Prefabs/"), ".prefab");
            var candidate = AssetDatabase.LoadAssetAtPath<GameObject>(companion);
            return candidate && AssetDatabase.GetDependencies(companion, false).Contains(path) ? candidate : prefab;
        }

        internal Variant[] For(GameObject prefab)
        {
            if (!IsEquipment(prefab) || EditorApplication.isPlayingOrWillChangePlaymode) return Array.Empty<Variant>();
            string path = AssetDatabase.GetAssetPath(Resolve(prefab));
            var settings = AddressableAssetSettingsDefaultObject.GetSettings(false);
            if (!settings) return Array.Empty<Variant>();
            string address = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(path))?.address;
            if (string.IsNullOrEmpty(address)) return Array.Empty<Variant>();
            byAddress ??= Variants().ToLookup(v => v.Address, StringComparer.Ordinal);
            return byAddress[address].GroupBy(v => (v.Primary, v.Secondary, v.Skin)).Select(g => g.First()).ToArray();
        }

        static IEnumerable<Variant> Variants()
        {
            var textures = new Dictionary<string, string>();
            foreach (var texture in NativeData.Object("data/character_creation/runtime_textures")["textures"])
                textures[(string)texture["trueName"]] = (string)texture["nativeAsset"]["path"];
            var custom = NativeData.Object("data/character_creation/customization")["textures"]
                .ToDictionary(t => (string)t["trueName"], t => (string)t["image"]["path"]);
            string[] genders = { "male", "female" };
            foreach (var item in NativeData.Object("data/character_creation/avatar_items")["items"])
            {
                string category = (string)item["category"];
                if (category is "head" or "face" or "vehicle") continue;
                int required = (int)item["requiredGender"];
                foreach (string gender in genders)
                {
                    if (required != 0 && required != (gender == "male" ? 1 : 2)) continue;
                    var visual = item[gender];
                    if ((string)visual?["modelStatus"] != "verified_unique" ||
                        visual["models"] is not JArray models || models.Count != 1) continue;
                    string path = (string)models[0]["nativeAsset"]["path"];
                    string primary = NativeAvatarPreview.EquippedTexturePath(visual, "primaryTexture");
                    string secondary = NativeAvatarPreview.EquippedTexturePath(visual, "secondaryTexture");
                    string skin = null;
                    if (category is "shirt" or "pants" or "shoes")
                    {
                        string name = (string)(visual["primaryTexture"] as JObject)?["trueName"] ?? "";
                        if (custom.TryGetValue(name, out string replacement)) primary = replacement;
                        if (primary == null) textures.TryGetValue(name, out primary);
                        skin = textures[gender == "male" ? "m_skin" : "f_skin"];
                    }
                    if (primary == null && secondary == null) continue;
                    string suffix = skin == null ? "" : gender == "male" ? "   ·   М" : "   ·   Ж";
                    yield return new Variant
                    {
                        Address = NativeModelAssets.EditableResourcePath(path),
                        Caption = $"{item["itemNumber"]}   ·   {item["name"]}{suffix}",
                        Category = category, Primary = primary, Secondary = secondary, Skin = skin
                    };
                }
            }
        }
    }
}
