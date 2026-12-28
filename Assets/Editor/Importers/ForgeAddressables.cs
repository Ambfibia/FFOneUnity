using System;
using System.Collections.Generic;
using System.IO;
using FFOne.Content;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;

namespace FFOne.Editor
{
    internal static class ForgeAddressables
    {
        internal static void Register(IEnumerable<string> paths, AddressableAssetSettings settings)
        {
            if (!settings) throw new InvalidDataException("Missing FFOne Addressables settings.");
            var pending = new List<(string guid, string group, string address)>();
            var groups = new Dictionary<string, AddressableAssetGroup>(StringComparer.Ordinal);
            var addresses = new HashSet<string>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string input in paths)
            {
                string path = input.Replace('\\', '/');
                if (!path.StartsWith("Assets/", StringComparison.Ordinal) || path.Contains("/Editor/") ||
                    path.Contains("/Tests/") || path.Contains("/Resources/") || !File.Exists(path))
                    throw new InvalidDataException("Invalid published asset path: " + path);
                string guid = AssetDatabase.AssetPathToGUID(path);
                if (string.IsNullOrEmpty(guid) || AssetDatabase.GetMainAssetTypeAtPath(path) == null)
                    throw new InvalidDataException("Asset has not imported: " + path);
                // A custom address, group, or addressable folder takes precedence on reimport.
                if (!seen.Add(guid)) continue;
                var existing = settings.FindAssetEntry(guid, true);
                if (existing != null)
                {
                    if (!PublishesAddresses(existing.parentGroup))
                        throw new InvalidDataException("Existing group does not publish this address: " + existing.address);
                    continue;
                }
                string address = Address(path, guid);
                if (!addresses.Add(address))
                    throw new InvalidDataException("Duplicate imported address: " + address);
                string name = ContentLayoutSetup.Group(path);
                if (!groups.ContainsKey(name))
                {
                    var group = settings.FindGroup(name);
                    if (group && (group.ReadOnly || !PublishesAddresses(group)))
                        throw new InvalidDataException("Group cannot publish new addresses: " + name);
                    if (!group && settings.IsPersisted && File.Exists($"{settings.GroupFolder}/{name}.asset"))
                        throw new InvalidDataException("Unregistered group asset already exists: " + name);
                    groups.Add(name, group);
                }
                pending.Add((guid, name, address));
            }
            if (pending.Count == 0) return;

            // Legacy aliases are labels in FFOne. Check the entire batch against both
            // key types before creating any group or entry.
            foreach (var group in settings.groups)
            {
                if (!group) continue;
                foreach (var entry in group.entries)
                {
                    if (addresses.Contains(entry.address))
                        throw new InvalidDataException("Address already in use: " + entry.address);
                    foreach (string label in entry.labels)
                        if (addresses.Contains(label))
                            throw new InvalidDataException("Address reserved by a label: " + label);
                }
            }

            var addedGroups = new List<AddressableAssetGroup>();
            var added = new List<AddressableAssetEntry>();
            try
            {
                foreach (var item in pending)
                {
                    var group = groups[item.group];
                    if (!group)
                    {
                        group = ContentLayoutSetup.CreateLocalGroup(settings, item.group);
                        groups[item.group] = group;
                        addedGroups.Add(group);
                    }
                    var entry = settings.CreateOrMoveEntry(item.guid, group, false, false);
                    if (entry == null) throw new InvalidDataException("Cannot register " + item.address);
                    added.Add(entry);
                    entry.SetAddress(item.address, false);
                }
            }
            catch
            {
                foreach (var entry in added) settings.RemoveAssetEntry(entry.guid, false);
                foreach (var group in addedGroups)
                    if (group && group.entries.Count == 0) settings.RemoveGroup(group);
                throw;
            }

            settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, added, true, addedGroups.Count != 0);
            if (!settings.IsPersisted) return;
            foreach (var group in addedGroups)
                foreach (var schema in group.Schemas) AssetDatabase.SaveAssetIfDirty(schema);
            foreach (var group in groups.Values) AssetDatabase.SaveAssetIfDirty(group);
            if (addedGroups.Count != 0) AssetDatabase.SaveAssetIfDirty(settings);
        }

        static bool PublishesAddresses(AddressableAssetGroup group)
        {
            var schema = group ? group.GetSchema<BundledAssetGroupSchema>() : null;
            return schema && group.IncludeInBuild && schema.IncludeAddressInCatalog;
        }

        static string Address(string path, string guid)
        {
            if (!path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase) &&
                ContentPaths.Legacy(path).StartsWith("Assets/Resources/", StringComparison.Ordinal))
                return ContentPaths.Resource(path);
            return ContentLayoutSetup.ArtworkAddress(path) ?? ContentLayoutSetup.VoiceAddress(path) ?? "ffone/" + guid;
        }
    }
}
