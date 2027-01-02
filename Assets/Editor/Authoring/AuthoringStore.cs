using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FFOne.Content;
using FFOne.Editor.Integration;
using FFOne.World;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace FFOne.Editor
{
    // One edit session per window. Do not retain the entire shared XDT for
    // windows that only need a handful of its tables.
    internal sealed class AuthoringStore
    {
        const string UnityXdt = "Tools/SourceData/data/tables/xdt.json";
        internal const string XdtAsset = "Assets/Data/Tables/data/tables/xdt.asset";
        const string HnpcAsset = "Assets/Data/Tables/data/hnpc/catalog.asset";
        readonly string tabledata;
        readonly JObject sections = new();
        readonly Dictionary<string, string> snapshots = new();
        readonly Dictionary<string, JToken> documents = new();
        readonly Dictionary<string, string> fingerprints = new();
        readonly Dictionary<string, DateTime> timestamps = new();
        readonly Dictionary<string, string> assets = new();
        readonly Dictionary<string, string> sectionSnapshots = new();
        Dictionary<string, string> modelRoutes;
        string ServerXdt => Path.Combine(tabledata, "xdt.json");

        public AuthoringStore() : this(Path.Combine(DevelopmentSettings.ServerDirectory, "tabledata")) { }
        internal AuthoringStore(string folder) => tabledata = Path.GetFullPath(folder);

        static string Fingerprint(string path)
        {
            using var sha = SHA256.Create();
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.SequentialScan);
            return Convert.ToBase64String(sha.ComputeHash(input));
        }

        void Watch(string path)
        {
            if (fingerprints.ContainsKey(path)) return;
            timestamps[path] = File.GetLastWriteTimeUtc(path);
            fingerprints[path] = Fingerprint(path);
        }

        internal bool ChangedOnDisk() => timestamps.Any(pair => File.GetLastWriteTimeUtc(pair.Key) != pair.Value);

        static NativeDataDocument Published(string path)
        {
            var document = AssetDatabase.LoadAssetAtPath<NativeDataDocument>(path);
            if (!document) throw new FileNotFoundException(path);
            return document;
        }

        public JObject Xdt(params string[] names)
        {
            var missing = new HashSet<string>(names.Where(key => sections[key] == null));
            if (missing.Count == 0) return sections;
            Watch(ServerXdt);
            using var file = File.OpenText(ServerXdt);
            using var reader = new JsonTextReader(file) { DateParseHandling = DateParseHandling.None };
            while (reader.Read() && missing.Count > 0)
            {
                if (reader.Depth != 1 || reader.TokenType != JsonToken.PropertyName) continue;
                string key = (string)reader.Value;
                if (!missing.Remove(key)) { reader.Skip(); continue; }
                reader.Read();
                var table = JObject.Load(reader);
                sections[key] = table;
                sectionSnapshots[key] = table.ToString(Formatting.None);
            }
            if (missing.Count != 0) throw new InvalidDataException("Нет таблиц XDT — " + string.Join(", ", missing));
            return sections;
        }

        internal IReadOnlyDictionary<string, string> ModelRoutes()
        {
            if (modelRoutes != null) return modelRoutes;
            // Read only the published bindings, including aliases exclusive to Unity.
            Watch(UnityXdt);
            var bindings = XdtModelRoutePublication.LoadRoutes(UnityXdt);
            return modelRoutes = WorldNpcCatalog.ModelRoutes(bindings.Select(r =>
                ((string)r["logicalName"], (string)r["glb"], r["legacyAliases"]?.Values<string>() ?? Enumerable.Empty<string>())));
        }

        public JToken Server(string filename)
        {
            if (filename != Path.GetFileName(filename) || !filename.EndsWith(".json") || filename == "xdt.json")
                throw new ArgumentException(filename);
            return Document(Path.Combine(tabledata, filename));
        }

        public JObject Hnpc() => (JObject)Document(HnpcAsset, HnpcAsset);

        public JObject Language(string language)
        {
            if (language is not ("en" or "ru")) throw new ArgumentException(language);
            return (JObject)Document($"Tools/SourceData/localization/{language}.json",
                $"Assets/Data/Localization/Documents/{language}.asset")["entries"];
        }

        JToken Document(string path, string asset = null)
        {
            if (documents.TryGetValue(path, out var cached)) return cached;
            Watch(path);
            if (asset != null)
            {
                Watch(asset);
                assets[path] = asset;
            }
            string text = asset != null ? Published(asset).ToJson() : File.ReadAllText(path);
            var data = Parse(text);
            snapshots[path] = data.ToString(Formatting.None);
            return documents[path] = data;
        }

        static JToken Parse(string text)
        {
            using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
            return JToken.ReadFrom(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        }

        // Unity also carries translations added after the original JSON export.
        // Preserve both sides' independent keys and only mirror the edited lines.
        internal static void CopyTranslations(JObject source, JObject original, JObject edited)
        {
            foreach (var line in edited.Properties())
                if (!JToken.DeepEquals(original[line.Name], line.Value))
                    source[line.Name] = line.Value.DeepClone();
        }

        void AssertUnchanged()
        {
            foreach (var pair in fingerprints)
                if (Fingerprint(pair.Key) != pair.Value)
                    throw new IOException("Файл изменился в другом окне. Перечитайте данные — " + pair.Key);
        }

        public void Save() => Save(false);

        internal const string TranslationFile = "ToSer/FFOne_Localization.json";
        internal void SaveTranslations() => Save(true);

        void Save(bool exportTranslations)
        {
            AssertUnchanged();
            var files = new Dictionary<string, string>();
            var native = new Dictionary<string, string>();
            if (exportTranslations)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(TranslationFile));
                files[TranslationFile] = JsonConvert.SerializeObject(new { en = Language("en"), ru = Language("ru") });
            }
            var changes = new JObject();
            foreach (var property in sections.Properties())
                if (sectionSnapshots[property.Name] != property.Value.ToString(Formatting.None))
                    changes[property.Name] = property.Value;
            if (changes.Count > 0) StageTables(changes, files, native);
            // Reuse each serialized document for comparison, publication and the next autosave.
            var updated = new Dictionary<string, string>();
            foreach (var (path, data) in documents)
            {
                string serialized = data.ToString(Formatting.None);
                if (snapshots[path] == serialized) continue;
                updated[path] = serialized;
                if (assets.TryGetValue(path, out string asset)) native[asset] = serialized;
                if (asset == path) continue;
                string old = File.ReadAllText(path);
                if (asset == null)
                {
                    files[path] = ServerJson.Format(old, data);
                    continue;
                }
                var source = Parse(old);
                CopyTranslations((JObject)source["entries"], (JObject)Parse(snapshots[path])["entries"], (JObject)data["entries"]);
                string json = source.ToString(Formatting.Indented);
                string newline = old.Contains("\r\n") ? "\r\n" : "\n";
                files[path] = json.Replace("\r\n", "\n").Replace("\n", newline) + (old.EndsWith("\n") ? newline : "");
            }
            if (files.Count == 0 && native.Count == 0) return;
            Commit(files, native);
            foreach (string path in files.Keys.Concat(native.Keys))
            {
                if (path == TranslationFile) continue; // An output, never a source of edits.
                timestamps[path] = File.GetLastWriteTimeUtc(path);
                fingerprints[path] = Fingerprint(path);
            }
            foreach (var key in changes.Properties()) sectionSnapshots[key.Name] = key.Value.ToString(Formatting.None);
            foreach (var (path, data) in updated) snapshots[path] = data;
            if (native.Keys.Any(path => path.StartsWith("Assets/Data/Localization/"))) LocalizationCatalog.Reload();
        }

        internal void StageTables(JObject edits, Dictionary<string, string> files, Dictionary<string, string> native)
        {
            // Only a publication consumes the full native asset. Commit checks it
            // against the Unity source, then checks the file again before replacing.
            Watch(UnityXdt);
            Watch(XdtAsset);
            var compact = new[] { "npc.jsonl", "mission.jsonl", "base.sha256" };
            foreach (string name in compact) Watch(Path.Combine(tabledata, "authoring", name));
            string work = Path.GetFullPath(Path.Combine("Library", "FFOneDevelopment", "Tables-" + Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(work);
            try
            {
                File.WriteAllText(Path.Combine(work, "sections.json"), edits.ToString(Formatting.None));
                var args = new[] { "Tools/Validation/stage_editor_xdt.py", tabledata, UnityXdt, work };
                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = "python",
                    Arguments = "-B -X utf8 " + string.Join(" ", args.Select(DevelopmentProcess.Quote)),
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8
                });
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode != 0) throw new InvalidDataException(error.Trim());
                files[ServerXdt] = File.ReadAllText(Path.Combine(work, "server.json"));
                files[UnityXdt] = XdtModelRoutePublication.PreserveDirectRoutes(files[ServerXdt], File.ReadAllText(UnityXdt));
                native[XdtAsset] = files[UnityXdt];
                foreach (string name in compact)
                {
                    string path = Path.Combine(tabledata, "authoring", name);
                    string updated = File.ReadAllText(Path.Combine(work, "authoring", name));
                    if (updated != File.ReadAllText(path)) files[path] = updated;
                }
            }
            finally { Directory.Delete(work, true); }
        }

        // Import all documents before writing anything. Keep the previous files
        // until every replacement and every native asset has been saved.
        void Commit(Dictionary<string, string> files, Dictionary<string, string> native)
        {
            var pending = new Dictionary<NativeDataDocument, NativeDataDocument.Node[]>();
            var backups = new Stack<(string path, string original)>();
            var saved = new Stack<(NativeDataDocument asset, NativeDataDocument.Node[] nodes)>();
            string suffix = "." + Guid.NewGuid().ToString("N");
            foreach (var (path, json) in native)
            {
                var asset = Published(path);
                if (EditorUtility.IsDirty(asset) || !AssetDatabase.IsOpenForEdit(asset))
                    throw new IOException("У документа есть несохранённые изменения или он заблокирован — " + path);
                var staging = ScriptableObject.CreateInstance<NativeDataDocument>();
                try
                {
                    if (path == XdtAsset)
                    {
                        staging.Import(File.ReadAllText(UnityXdt));
                        if (staging.ToJson() != asset.ToJson())
                            throw new IOException("Исходник отличается от опубликованного документа — " + UnityXdt);
                    }
                    staging.Import(json);
                    pending.Add(asset, staging.Nodes);
                }
                finally { UnityEngine.Object.DestroyImmediate(staging); }
            }

            try
            {
                foreach (var (path, json) in files) File.WriteAllText(path + suffix, json, new UTF8Encoding(false));
                AssertUnchanged();
                foreach (var path in files.Keys)
                {
                    if (path == TranslationFile && !File.Exists(path))
                    {
                        File.Move(path + suffix, path);
                        backups.Push((path, null));
                        continue;
                    }
                    string backup = path + suffix + ".bak";
                    File.Replace(path + suffix, path, backup);
                    backups.Push((path, backup));
                }
                foreach (var (asset, nodes) in pending)
                {
                    saved.Push((asset, asset.Nodes));
                    Publish(asset, nodes);
                }
            }
            catch
            {
                foreach (var (path, original) in backups)
                    if (original == null) File.Delete(path);
                    else File.Replace(original, path, null);
                foreach (var (asset, nodes) in saved) Publish(asset, nodes);
                throw;
            }
            finally { foreach (var path in files.Keys) File.Delete(path + suffix); }
            foreach (var (_, original) in backups) if (original != null) File.Delete(original);
        }

        static void Publish(NativeDataDocument asset, NativeDataDocument.Node[] nodes)
        {
            asset.Nodes = nodes;
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssetIfDirty(asset);
            if (EditorUtility.IsDirty(asset)) throw new IOException("Не удалось сохранить " + asset.Identity);
        }
    }
}
