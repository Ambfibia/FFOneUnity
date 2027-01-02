using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Content;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FFOne.Editor
{
    internal static class MediaAssets
    {
        const string Images = "png,jpg,jpeg,tga,psd";
        const string Clips = "ogg,wav,mp3,aif,aiff";

        internal static Object Import(int id, string language, bool portrait)
        {
            string source = EditorUtility.OpenFilePanelWithFilters(
                portrait ? "Выбрать портрет" : "Выбрать реплику", "",
                new[] { portrait ? "Изображения" : "Звук", portrait ? Images : Clips });
            if (string.IsNullOrEmpty(source)) return null;
            string directory = portrait
                ? $"Assets/UI/Artwork/{language}/gameplay/mission/portraits"
                : $"Assets/Audio/Voice/{language}/NPCs/npc-{id}";
            return ImportFile(source, directory, portrait);
        }

        internal static Object ImportFile(string source, string directory, bool portrait)
        {
            string extension = Path.GetExtension(source).TrimStart('.').ToLowerInvariant();
            if (!(portrait ? Images : Clips).Split(',').Contains(extension))
                throw new InvalidDataException("Неподдерживаемый тип файла.");
            string path = FileUtil.GetProjectRelativePath(source);
            if (!string.IsNullOrEmpty(path) && path.StartsWith("Assets/", StringComparison.Ordinal) && path.Count(c => c == '/') >= 2)
                return RequireAsset(path, portrait);

            EnvironmentWorldWorkspace.EnsureFolder(directory);
            path = AssetDatabase.GenerateUniqueAssetPath(directory + "/" + Path.GetFileName(source));
            File.Copy(source, path);
            try
            {
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                return RequireAsset(path, portrait);
            }
            catch
            {
                // This copy was created by this import. Never remove the original.
                AssetDatabase.DeleteAsset(path);
                throw;
            }
        }

        static Object RequireAsset(string path, bool portrait)
        {
            var asset = AssetDatabase.LoadMainAssetAtPath(path);
            if (!asset || (portrait ? asset is not Texture2D : asset is not AudioClip))
                throw new InvalidDataException("Не удалось импортировать файл в Unity — " + path);
            return asset;
        }

        internal static string Publish(Object asset, AddressableAssetSettings settings)
        {
            if (asset is not (Texture2D or AudioClip) || !AssetDatabase.IsMainAsset(asset))
                throw new InvalidDataException("Выберите отдельную текстуру или аудиоклип в Assets.");
            string path = AssetDatabase.GetAssetPath(asset);
            if (path.StartsWith("Assets/Runtime/", StringComparison.Ordinal) || path.Count(c => c == '/') < 2)
                throw new InvalidDataException("Поместите файл в папку контента внутри Assets.");
            ForgeAddressables.Register(new[] { path }, settings);
            var entry = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(path), true);
            if (string.IsNullOrWhiteSpace(entry?.address))
                throw new InvalidDataException("Нет адреса Addressables для " + path);
            return entry.address;
        }

        internal static Object Resolve(string address, Type type)
        {
            if (string.IsNullOrEmpty(address)) return null;
            string path = PathForAddress(address, null);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath(path, type);
        }

        static string PathForAddress(string address, AddressableAssetSettings settings)
        {
            if (address.StartsWith("icons/", StringComparison.Ordinal))
            {
                string path = "Assets/UI/Icons/" + address.Substring(6) + ".png";
                if (File.Exists(path)) return path;
            }
            string published = ContentPaths.ResourcePath(address);
            if (!string.IsNullOrEmpty(published)) return published;
            // Custom addresses need not match either the original or the current file path.
            if (!settings) settings = AddressableAssetSettingsDefaultObject.GetSettings(false);
            if (!settings) return null;
            foreach (var group in settings.groups)
            {
                if (!group) continue;
                foreach (var entry in group.entries)
                {
                    if (entry.address == address) return entry.AssetPath;
                    if (entry.IsFolder && address.StartsWith(entry.address + "/", StringComparison.Ordinal))
                        return entry.AssetPath + address.Substring(entry.address.Length);
                }
            }
            return null;
        }

        internal static void ValidateBindings(JObject table, AddressableAssetSettings settings = null)
        {
            if (table[NpcMediaBinding.Table] is not JArray rows) return;
            if (!settings) settings = AddressableAssetSettingsDefaultObject.GetSettings(false);
            if (!settings) throw new InvalidDataException("Отсутствуют настройки Addressables.");
            foreach (var row in rows)
            {
                var type = (string)row["cue"] == NpcMediaBinding.Portrait ? typeof(Texture2D) : typeof(AudioClip);
                foreach (string language in new[] { "en", "ru" })
                {
                    if ((string)row[language] is not string key) continue;
                    string path = PathForAddress(key, settings);
                    var entry = string.IsNullOrEmpty(path) ? null : settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(path), true);
                    var group = entry?.address == key ? entry.parentGroup : null;
                    var schema = group && group.IncludeInBuild ? group.GetSchema<BundledAssetGroupSchema>() : null;
                    if (!schema || !schema.IncludeAddressInCatalog ||
                        !File.Exists(path) || AssetDatabase.GetMainAssetTypeAtPath(path) != type)
                        throw new InvalidDataException($"NPC {row["m_iNpcNumber"]}, {row["cue"]} ({language}) — проверьте адрес {key}");
                }
            }
        }

        // Artwork keys and migrated clips already have their own publication rules.
        // New clips and non-PNG textures can be reconstructed from their GUIDs alone.
        internal static IEnumerable<string> BoundGuids(NativeDataDocument xdt)
        {
            if (!xdt) yield break;
            var document = new NativeDataDocument.RowReader(xdt);
            foreach (var binding in NpcMediaBinding.Read(document, document.Child(0, "m_pNpcTable")))
            {
                foreach (string address in new[] { binding.English, binding.Russian })
                {
                    if (address?.Length != 38 || !address.StartsWith("ffone/", StringComparison.Ordinal)) continue;
                    string guid = address.Substring(6);
                    if (string.IsNullOrEmpty(AssetDatabase.GUIDToAssetPath(guid)))
                        throw new InvalidDataException($"NPC {binding.Npc}, {binding.Cue} — отсутствует {address}");
                    yield return guid;
                }
            }
        }
    }
}
