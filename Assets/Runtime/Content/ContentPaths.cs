#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Tutorial;
using Newtonsoft.Json;

namespace FFOne.Content
{
    /// <summary>
    /// Import-boundary compatibility for accepted source identities. Runtime uses
    /// addresses, never this physical path map. New tools should use GUIDs directly.
    /// </summary>
    public static class ContentPaths
    {
        public const string Receipt = "Tools/ContentMigration/layout.json.gz";
        [Serializable]
        public sealed class Entry
        {
            public string old, path, guid, sha256;
            public bool addressAlias;
            // Retired assets resolve to their owner's GUID. Some also had a GUID-based address.
            public string previousGuid;
            public long glbLocalId;
            public string glbClip;
            [JsonIgnore] public string PreviousGuidAddress =>
                addressAlias && glbLocalId == 0 && !string.IsNullOrEmpty(previousGuid) &&
                (old.EndsWith(".glb", StringComparison.OrdinalIgnoreCase) || old.StartsWith("Assets/Generated/", StringComparison.Ordinal))
                    ? "ffone/" + previousGuid : null;
            [JsonIgnore] public bool IsSourceData => path.StartsWith("Tools/SourceData/", StringComparison.Ordinal);
        }
        // Json.NET reads this migration receipt directly, including both path maps.
        public sealed class Layout
        {
            public Entry[] entries;
            public Dictionary<string, string> directories, previousPaths;
        }
        static Layout layout;
        static Dictionary<string,string> forward, reverse;
        static Dictionary<string,Entry> originals, resources, byGuid;
        internal static Func<string, string> PublishedAssetPath { private get; set; }
        static string root;
        public static IReadOnlyList<Entry> Entries { get { Ensure(); return layout.entries; } }
        static void Ensure()
        {
            if (layout != null) return;
            root = System.IO.Directory.GetCurrentDirectory().Replace('\\','/').TrimEnd('/') + "/";
            if (File.Exists(Receipt))
            {
                using var source = File.OpenRead(Receipt);
                using var decoded = new System.IO.Compression.GZipStream(source, System.IO.Compression.CompressionMode.Decompress);
                using var reader=new StreamReader(decoded);
                using var json=new JsonTextReader(reader);
                layout=new JsonSerializer().Deserialize<Layout>(json);
            }
            else throw new FileNotFoundException("Missing editor content registry.", Receipt);
            forward = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            reverse = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            resources = new Dictionary<string,Entry>(StringComparer.Ordinal);
            originals = new Dictionary<string,Entry>(StringComparer.Ordinal);
            byGuid = new Dictionary<string,Entry>(StringComparer.Ordinal);
            foreach (var e in layout.entries)
            {
                forward[e.old] = e.path;
                originals[e.old]=e;
                forward[e.old+".meta"] = e.path+".meta";
                if (!e.addressAlias && e.glbLocalId == 0)
                {
                    if (!string.IsNullOrEmpty(e.guid)) byGuid[e.guid] = e;
                    reverse[e.path] = e.old;
                    reverse[e.path + ".meta"] = e.old + ".meta";
                }
                if (e.PreviousGuidAddress is string address) resources.Add(address, e);
                const string prefix="Assets/Resources/";
                if((e.glbLocalId == 0 || !string.IsNullOrEmpty(e.glbClip)) && !e.IsSourceData && e.old.StartsWith(prefix,StringComparison.Ordinal))
                {
                    string key = e.old.Substring(prefix.Length, e.old.LastIndexOf('.') - prefix.Length);
                    // Prefer the published asset when several source paths share a resource key.
                    if (!resources.TryGetValue(key, out var current) || (current.addressAlias && !e.addressAlias))
                        resources[key] = e;
                }
            }
            // Preserve physical paths used by earlier authoring receipts as aliases.
            // Stable source identities and GUIDs remain authoritative.
            if(layout.previousPaths!=null) foreach(var alias in layout.previousPaths)
                if(originals.TryGetValue(alias.Value,out var entry))
                {
                    originals[alias.Key]=entry;
                    forward[alias.Key]=entry.path;reverse.TryAdd(alias.Key,entry.old);
                    forward[alias.Key+".meta"]=entry.path+".meta";reverse.TryAdd(alias.Key+".meta",entry.old+".meta");
                }
            if (layout.directories != null) foreach (var p in layout.directories)
            { forward.TryAdd(p.Key,p.Value); reverse.TryAdd(p.Value,p.Key); }
        }
        static string Translate(string path, bool backwards)
        {
            if (string.IsNullOrEmpty(path)) return path;
            Ensure();
            string normalized = path.Replace('\\','/');
            if(normalized.StartsWith("//?/",StringComparison.Ordinal)) normalized=normalized.Substring(4);
            bool absolute = Path.IsPathRooted(normalized);
            if (absolute)
            {
                normalized = Path.GetFullPath(normalized).Replace('\\','/');
                if (!normalized.StartsWith(root,StringComparison.OrdinalIgnoreCase)) return path;
                normalized = normalized.Substring(root.Length);
            }
            normalized = normalized.TrimEnd('/');
            string suffix=normalized.EndsWith(".meta",StringComparison.Ordinal) ? ".meta" : "";
            string asset=suffix.Length==0 ? normalized : normalized.Substring(0,normalized.Length-suffix.Length);
            if(!backwards && originals.TryGetValue(asset,out var accepted))
            {
                string current=CurrentPath(accepted)+suffix;
                return absolute ? root+current : current;
            }
            if(backwards && asset.StartsWith("Assets/",StringComparison.Ordinal) &&
                byGuid.TryGetValue(UnityEditor.AssetDatabase.AssetPathToGUID(asset),out accepted))
                return (absolute ? root : "")+accepted.old+suffix;
            var map = backwards ? reverse : forward;
            if (!map.TryGetValue(normalized,out var result) && (result=SharedPoolPath(normalized,backwards))==null)
            {
                const string incoming="Assets/Incoming/Resources/";
                if(backwards && normalized.StartsWith(incoming,StringComparison.Ordinal)) result="Assets/Resources/"+normalized.Substring(incoming.Length);
                else if(!backwards && normalized.StartsWith("Assets/Resources/",StringComparison.Ordinal)) result=incoming+normalized.Substring("Assets/Resources/".Length);
                else if(!backwards && normalized.StartsWith("Assets/Generated/",StringComparison.Ordinal))
                {
                    string parent=normalized;
                    while(parent.Contains('/'))
                    {
                        parent=parent.Substring(0,parent.LastIndexOf('/'));
                        if(map.TryGetValue(parent,out string owner)) { result=owner+normalized.Substring(parent.Length); break; }
                    }
                    if(result==null)return path;
                }
                else return path;
            }
            return absolute ? root + result : result;
        }
        static string SharedPoolPath(string path,bool backwards)
        {
            // New shared meshes/materials have an established owner. Routing only the
            // child into Incoming would disagree with the already mapped parent folder.
            foreach(string original in new[]{"Assets/Resources/Environment/Shared/Meshes","Assets/Resources/Environment/Shared/Materials",
                "Assets/Generated/WorldTerrainShared","Assets/Generated/WorldModelTextures"})
            {
                if(!forward.TryGetValue(original,out string current))continue;
                string prefix=backwards ? current : original;
                if(path.StartsWith(prefix+"/",StringComparison.OrdinalIgnoreCase))
                    return (backwards ? original : current)+path.Substring(prefix.Length);
            }
            return null;
        }
        public static string Resolve(string path) => Translate(path,false);
        public static string CurrentPath(Entry entry)
        {
            string path=string.IsNullOrEmpty(entry.guid) ? null : UnityEditor.AssetDatabase.GUIDToAssetPath(entry.guid);
            return string.IsNullOrEmpty(path) ? entry.path : path;
        }
        public static string FilePath(string path)
        {
            string resolved=Resolve(path);
            if(string.IsNullOrEmpty(resolved) || resolved.StartsWith(@"\\?\",StringComparison.Ordinal))return resolved;
            string full=Path.GetFullPath(resolved);
            return Path.DirectorySeparatorChar=='\\' && full.Length>=248 ? @"\\?\"+full : resolved;
        }
        public static string[] Resolve(string[] paths) => paths?.Select(Resolve).ToArray();
        public static string Legacy(string path) => Translate(path,true);
        public static string[] Legacy(string[] paths) => paths?.Select(Legacy).ToArray();
        public static IEnumerable<string> Legacy(IEnumerable<string> paths) => paths?.Select(Legacy);
        public static string Resource(string path)
        {
            path=Legacy(path).Replace('\\','/');
            const string prefix="Assets/Resources/";
            if (!path.StartsWith(prefix,StringComparison.Ordinal)) throw new InvalidDataException("Asset has no accepted runtime identity: "+path);
            return path.Substring(prefix.Length,path.LastIndexOf('.')-prefix.Length);
        }
        public static bool TryGetEmbeddedClip(string key, out long localId)
        {
            Ensure();
            localId = resources.TryGetValue(key, out var entry) ? entry.glbLocalId : 0;
            return localId != 0;
        }
        // Recovered voice clips have no entry in the historical Resources migration receipt.
        public static string NanoComVoicePath(string key)
        {
            var parts = key.Split('/');
            if (parts.Length != 5 || parts[4].Length != 9 || !parts[4].StartsWith("commout", StringComparison.Ordinal))
                return null;
            string locale = parts[2], owner = parts[3], take = parts[4].Substring(7);
            return $"Assets/Audio/Voice/{locale}/NPCs/{owner}/voice_{locale}_{owner}_comm_out_{take}.ogg";
        }

        internal static TutorialEffectPlayback EffectPrefabAtPath(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) return null;
            var root = UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.GameObject>(path);
            return root ? root.GetComponent<TutorialEffectPlayback>() : null;
        }

        static string EffectPath(string key)
        {
            string published = PublishedAssetPath?.Invoke(key);
            var effect = EffectPrefabAtPath(published);
            if (effect && effect.Address == key) return published;

            // Unpublished prefabs can still be previewed. IDs overlap between
            // effects, projectiles and vehicles, so compare the entire address.
            string id = Path.GetFileName(key);
            foreach (string guid in UnityEditor.AssetDatabase.FindAssets($"t:Prefab {id}", new[] { "Assets/VFX" }))
            {
                string path = UnityEditor.AssetDatabase.GUIDToAssetPath(guid);
                effect = EffectPrefabAtPath(path);
                if (effect && effect.Address == key) return path;
            }
            return null;
        }

        public static string ResourcePath(string key)
        {
            if (key.StartsWith("vfx/", StringComparison.Ordinal)) return EffectPath(key);
            if (key == NpcAnimationCues.Catalog) return "Assets/Data/Catalogs/NpcAnimationCues.asset";
            if (key == EmbeddedAnimationCatalog.Catalog) return "Assets/Data/Catalogs/EmbeddedAnimations.asset";
            if(key=="Tutorial/DexterShipHologram")return "Assets/Rendering/Shaders/DexterShipHologram.shader";
            Ensure();
            if (resources.TryGetValue(key, out var entry)) return CurrentPath(entry);
            // Equipment and sound effects added after migration only have an Addressables entry.
            if ((key.StartsWith("NativeEditable/characters/player/", StringComparison.Ordinal) ||
                 key.StartsWith("characters/player/", StringComparison.Ordinal) ||
                 key.StartsWith("audio/sfx/", StringComparison.Ordinal)) &&
                PublishedAssetPath?.Invoke(key) is string published)
                return published;
            if (key.StartsWith("audio/voice/", StringComparison.Ordinal) && NanoComVoicePath(key) is string clip && File.Exists(clip))
                return clip;
            if (key.StartsWith("ffone/", StringComparison.Ordinal)) return UnityEditor.AssetDatabase.GUIDToAssetPath(key.Substring(6));
            // Authored UI assets have stable addresses independent of the migration receipt.
            foreach(var route in new[]{("ui/views/", "Views/", ".uxml"), ("ui/styles/", "Styles/", ".uss"), ("icons/", "Icons/", ".png")})
                if(key.StartsWith(route.Item1,StringComparison.Ordinal))
                {
                    string native="Assets/UI/"+route.Item2+key.Substring(route.Item1.Length)+route.Item3;
                    if(System.IO.File.Exists(native)) return native;
                    // A renamed stylesheet retains its published address in the player.
                    if (route.Item1 == "ui/styles/" && PublishedAssetPath?.Invoke(key) is string stylePath)
                        return stylePath;
                }
            if(key.StartsWith("ui/en/",StringComparison.Ordinal) || key.StartsWith("ui/ru/",StringComparison.Ordinal))
            {
                string native="Assets/UI/Artwork/"+key.Substring("ui/".Length)+".png";
                if(System.IO.File.Exists(native))return native;
            }
            // New native tables retain their document identity without requiring
            // a fictitious entry in the historical Resources migration receipt.
            if(key.StartsWith("NativeData/",StringComparison.Ordinal))
            {
                string native = "Assets/Data/Tables/" + Path.ChangeExtension(key.Substring("NativeData/".Length), ".asset");
                if(System.IO.File.Exists(native))return native;
            }
            string path;
            foreach(string extension in new[]{".prefab",".asset",".glb",".json",".png",".ogg",".ttf",".otf",".uxml",".uss"})
            {
                path=Resolve("Assets/Resources/"+key+extension);
                if (path.StartsWith("Tools/SourceData/", StringComparison.Ordinal))
                    return ResourcePath(NativeData.Resource(key));
                if(System.IO.File.Exists(path))return path;
            }
            return null;
        }
        public static string CreateFolder(string parent,string name)
        {
            string path=Resolve(parent.TrimEnd('/')+"/"+name);
            if(UnityEditor.AssetDatabase.IsValidFolder(path))return UnityEditor.AssetDatabase.AssetPathToGUID(path);
            string physicalParent=Path.GetDirectoryName(path).Replace('\\','/');
            if(!UnityEditor.AssetDatabase.IsValidFolder(physicalParent))
                CreateFolder(Path.GetDirectoryName(physicalParent).Replace('\\','/'),Path.GetFileName(physicalParent));
            return UnityEditor.AssetDatabase.CreateFolder(physicalParent,Path.GetFileName(path));
        }
    }
}
#endif
