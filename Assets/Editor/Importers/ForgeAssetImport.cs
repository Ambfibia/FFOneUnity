using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FFOne.Content;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace FFOne.Editor
{
    // AssetDatabase cannot save prefabs or Addressables groups during import.
    // Wait for glTFast and all sibling images to finish before publishing.
    public sealed class ForgeAssetImport : AssetPostprocessor
    {
        const string Label = "FusionForge";
        const string QueueKey = "FFOne.Forge.Pending";
        static readonly string[] Roots =
        {
            "Assets/Characters/", "Assets/Environment/", "Assets/World/", "Assets/Cinematics/",
            "Assets/VFX/", "Assets/UI/", "Assets/Audio/", "Assets/Rendering/", "Assets/Fonts/"
        };
        static readonly string[] ModelFolders = { "/Models/", "/Source/Recovery/", "/Models/Source/" };

        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] from, bool reload)
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            var paths = new HashSet<string>(Pending(), StringComparer.Ordinal);
            foreach (string path in imported)
            {
                if (!Roots.Any(root => path.StartsWith(root, StringComparison.Ordinal))) continue;
                if (path.Contains("/Editor/") || path.Contains("/Tests/") || path.Contains("/Resources/")) continue;
                string extension = Path.GetExtension(path).ToLowerInvariant();
                if (extension is not (".glb" or ".png" or ".ogg" or ".wav" or ".ttf" or ".otf")) continue;
                if (extension == ".glb" && !TryOwner(path, out _)) continue;
                if (Marked(path) || extension == ".glb" && ContentPaths.Legacy(path) == path)
                    paths.Add(path);
            }
            if (paths.Count == 0) return;
            SessionState.SetString(QueueKey, string.Join("\n", paths));
            EditorApplication.delayCall -= Flush;
            EditorApplication.delayCall += Flush;
        }

        static bool Marked(string path) =>
            AssetDatabase.GetLabels(AssetDatabase.GUIDFromAssetPath(path)).Contains(Label);

        static string[] Pending() => SessionState.GetString(QueueKey, "")
            .Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);

        static void Flush()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                EditorApplication.delayCall += Flush;
                return;
            }
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorApplication.playModeStateChanged -= Resume;
                EditorApplication.playModeStateChanged += Resume;
                return;
            }
            var paths = Pending().Where(File.Exists).ToArray();
            SessionState.EraseString(QueueKey);
            if (paths.Length == 0) return;
            try
            {
                Publish(paths, AddressableAssetSettingsDefaultObject.GetSettings(false));
            }
            catch (Exception error)
            {
                Debug.LogError($"FusionForge import failed for {string.Join(", ", paths)}\n{error}");
            }
        }

        static void Resume(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredEditMode) return;
            EditorApplication.playModeStateChanged -= Resume;
            EditorApplication.delayCall += Flush;
        }

        internal static void Publish(IEnumerable<string> paths, AddressableAssetSettings settings)
        {
            var created = new List<string>();
            var folders = new List<string>();
            var published = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (string path in paths.Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal))
                {
                    if (path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!TryOwner(path, out string owner)) continue;
                        var document = ReadDocument(path);
                        // Older direct publications predate the label. Don't convert
                        // arbitrary third-party glTFs or static collision sources.
                        if ((string)document["asset"]?["generator"] != "ffone-skinned-model" ||
                            (string)document["extras"]?["schema"] != "ffone.skinned-model.v1") continue;
                        PublishModel(path, owner, document, published, created, folders);
                    }
                    else if (Marked(path)) published.Add(path);
                }
                if (published.Count == 0) return;
                published.UnionWith(created);
                ForgeAddressables.Register(published.OrderBy(p => p, StringComparer.Ordinal), settings);
            }
            catch
            {
                for (int i = created.Count - 1; i >= 0; --i)
                    if (!AssetDatabase.DeleteAsset(created[i])) Debug.LogError("Could not roll back " + created[i]);
                for (int i = folders.Count - 1; i >= 0; --i)
                    if (Directory.Exists(folders[i]) && !Directory.EnumerateFileSystemEntries(folders[i]).Any())
                        AssetDatabase.DeleteAsset(folders[i]);
                throw;
            }
        }

        static bool TryOwner(string path, out string owner)
        {
            owner = null;
            if (path.EndsWith(".collision.glb", StringComparison.OrdinalIgnoreCase)) return false;
            foreach (string suffix in ModelFolders)
            {
                int index = path.LastIndexOf(suffix, StringComparison.Ordinal);
                if (index < 0 || path.IndexOf('/', index + suffix.Length) >= 0) continue;
                owner = path.Substring(0, index);
                return true;
            }
            return false;
        }

        static JObject ReadDocument(string path)
        {
            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream);
            if (reader.ReadUInt32() != 0x46546C67 || reader.ReadUInt32() != 2 || reader.ReadUInt32() != stream.Length)
                throw new InvalidDataException("Invalid GLB header: " + path);
            int length = reader.ReadInt32();
            if (reader.ReadUInt32() != 0x4E4F534A || length <= 0 || length > stream.Length - stream.Position)
                throw new InvalidDataException("Invalid GLB JSON chunk: " + path);
            return JObject.Parse(Encoding.UTF8.GetString(reader.ReadBytes(length)).TrimEnd('\0'));
        }

        static void PublishModel(string path, string owner, JObject document, HashSet<string> published,
            List<string> created, List<string> folders)
        {
            string stem = Path.GetFileNameWithoutExtension(path);
            string name = owner.Contains("/Characters/Nanos/", StringComparison.Ordinal) ? Path.GetFileName(owner) : stem;
            string prefab = $"{owner}/Prefabs/{name}.prefab";
            if (!File.Exists(prefab))
            {
                var source = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (!source || !source.GetComponentInChildren<Renderer>(true))
                    throw new InvalidDataException("glTFast did not import a renderable model: " + path);
                foreach (string directory in new[] { "Prefabs", "Materials", "Animation" })
                {
                    if (directory == "Animation" && !AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().Any()) continue;
                    string folder = owner + "/" + directory;
                    if (AssetDatabase.IsValidFolder(folder)) continue;
                    if (Directory.Exists(folder) || File.Exists(folder))
                        throw new IOException("Unimported or conflicting folder: " + folder);
                    if (string.IsNullOrEmpty(AssetDatabase.CreateFolder(owner, directory)))
                        throw new IOException("Cannot create " + folder);
                    folders.Add(folder);
                }
                var scene = EditorSceneManager.NewPreviewScene();
                try
                {
                    var instance = (GameObject)PrefabUtility.InstantiatePrefab(source, scene);
                    if (PrefabUtility.IsPartOfPrefabInstance(instance))
                        PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                    instance.name = name;
                    ForgeMaterials.Configure(instance, path, owner, document, created);
                    ForgeAnimations.Configure(instance, path, owner, created);
                    if (!PrefabUtility.SaveAsPrefabAsset(instance, prefab)) throw new IOException("Could not save " + prefab);
                    created.Add(prefab);
                }
                finally
                {
                    EditorSceneManager.ClosePreviewScene(scene);
                }
            }

            // Reimport never resaves the authored prefab, materials or motions.
            // Register existing dependencies as well, including an edited group.
            var dependencies = AssetDatabase.GetDependencies(prefab, true);
            if (!dependencies.Contains(path))
                throw new InvalidDataException($"Prefab {prefab} is already owned by another model, expected {path}.");
            published.Add(path);
            published.Add(prefab);
            foreach (string dependency in dependencies)
            {
                bool local = dependency.StartsWith(owner + "/", StringComparison.Ordinal);
                bool sharedMap = dependency.StartsWith("Assets/Characters/", StringComparison.Ordinal) &&
                    dependency.Contains("/Textures/", StringComparison.Ordinal);
                if (!local && !sharedMap) continue;
                string extension = Path.GetExtension(dependency);
                if (extension == ".png" || extension == ".asset" && AssetDatabase.GetMainAssetTypeAtPath(dependency) == typeof(Texture2D) ||
                    local && extension is ".mat" or ".anim" or ".controller" or ".overrideController")
                    published.Add(dependency);
            }
            // Legacy Animation players use their GLB clips directly at runtime.
            string standalone = $"{owner}/Animation/{stem}.controller";
            if (File.Exists(standalone)) published.Add(standalone);
        }
    }
}
