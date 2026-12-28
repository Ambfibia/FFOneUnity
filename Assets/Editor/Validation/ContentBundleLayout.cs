using System;
using FFOne.Content;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace FFOne.Editor
{
    /// <summary>Local bundle boundaries follow consumption, independently of public addresses.</summary>
    public static class ContentBundleLayout
    {
        public static string SpecializedGroup(string path)
        {
            var parts = path.Replace('\\', '/').Split('/');
            if (parts.Length < 3 || parts[0] != "Assets") return null;
            if (parts[1] == "Fonts") return "UI-Fonts";
            if (parts[1] == "UI" && parts[2] == "Artwork" && parts.Length >= 6)
            {
                string screen = parts[4];
                if ((screen == "character" || screen == "gameplay" || screen == "launcher") && parts.Length >= 7)
                    screen += "-" + parts[5];
                return "UI-Artwork-" + parts[3] + "-" + screen;
            }
            if (parts[1] == "UI" && parts[2] == "Icons" && parts.Length >= 5)
                return "UI-Icons-" + parts[3];
            if (parts[1] == "Audio" && parts[2] == "Voice" && parts.Length >= 6)
            {
                // Keep all lines by a speaker in one bundle even when grouped by activity.
                string source = ContentPaths.Legacy(path);
                if (source.StartsWith("Assets/Resources/audio/voice/", StringComparison.Ordinal))
                {
                    var route = source.Split('/');
                    return "Audio-Voice-" + route[4] + "-" + Bucket(route[5]);
                }
                return "Audio-Voice-" + parts[3] + "-" + Bucket(parts.Length >= 7 ? parts[5] : parts[4]);
            }
            if (parts[1] == "Characters" && parts[2] == "Player" && parts.Length >= 5)
            {
                if (parts[3] == "Equipment" && parts.Length >= 6)
                {
                    string slot = "Characters-Player-Equipment-" + parts[4];
                    if (parts[4] == "Textures") return slot;
                    // Clothing is grouped by the item. For accessories and weapons the
                    // subfolder identifies a whole family, including its NPC variants.
                    if (parts[4] is "Facewear" or "Headwear" or "Back" or "Weapons" || parts[5] == "Textures")
                        return slot + "-" + parts[5];
                    return slot + "-" + Bucket(parts[5]);
                }
                if (parts[3] == "Vehicles" && parts.Length >= 6)
                    return "Characters-Player-Vehicles-" + Bucket(parts[4]);
                if (parts[3] == "Base" && parts.Length >= 6)
                {
                    string body = "Characters-Player-Base-" + parts[4];
                    return parts[5] is "Hair" or "Faces" ? body + "-" + parts[5] : body;
                }
                return "Characters-Player-" + parts[3];
            }
            if (parts[1] == "Data" && parts[2] == "Tables" && parts.Length >= 7 &&
                parts[3] == "characters" && parts[4] == "player")
                return "Data-Player-" + parts[5];
            // Creator tables are much larger than other gameplay definitions. Load each
            // document independently rather than pinning all creator data for one lookup.
            if (path.StartsWith("Assets/Data/Tables/data/character_creation/", StringComparison.Ordinal))
                return "Data-CharacterCreation";
            return null;
        }

        // Stable across machines and editor sessions; all parts of an item/speaker stay
        // together, with at most sixteen bundles per category instead of one per file.
        static string Bucket(string owner)
        {
            uint hash = 2166136261;
            unchecked { foreach (char value in owner) hash = (hash ^ value) * 16777619; }
            return (hash & 15).ToString("x");
        }

        public static void Configure(AddressableAssetSettings settings, AddressableAssetGroup group)
        {
            var schema = group.GetSchema<BundledAssetGroupSchema>();
            // A stopped editor can leave a newly created group saved before its
            // schema references. Rebuilding must repair that partial publication.
            if (!schema) schema = group.AddSchema<BundledAssetGroupSchema>();
            if (!group.GetSchema<ContentUpdateGroupSchema>()) group.AddSchema<ContentUpdateGroupSchema>();
            schema.UseDefaultSchemaSettings = false;
            schema.BuildPath.SetVariableByName(settings, AddressableAssetSettings.kLocalBuildPath);
            schema.LoadPath.SetVariableByName(settings, AddressableAssetSettings.kLocalLoadPath);
            schema.BundleMode = group.Name == "Terrain-Materials" || group.Name == "Terrain-Textures" ||
                group.Name == "Audio-Music" || group.Name == "Audio-Ambience" || group.Name == "Data-CharacterCreation"
                ? BundledAssetGroupSchema.BundlePackingMode.PackSeparately
                : BundledAssetGroupSchema.BundlePackingMode.PackTogether;
            schema.Compression = BundledAssetGroupSchema.BundleCompressionMode.LZ4;
            schema.AssetLoadMode = AssetLoadMode.RequestedAssetAndDependencies;
            schema.InternalIdNamingMode = BundledAssetGroupSchema.AssetNamingMode.GUID;
            // Existing groups may expose old addresses through labels.
            schema.IncludeAddressInCatalog = true;
            schema.IncludeGUIDInCatalog = false;
            if (group.entries.Count == 0) schema.IncludeLabelsInCatalog = false;
            schema.IncludeFolderKeysInCatalog = false;
        }
    }
}
