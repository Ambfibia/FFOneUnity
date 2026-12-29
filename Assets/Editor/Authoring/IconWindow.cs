using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Editor
{
    internal sealed class IconWindow : EditorWindow
    {
        const string Output = "Assets/UI/Icons/generated";
        [SerializeField] GameObject prefab;
        [SerializeField] IconFrame frame;
        [SerializeField] int variantIndex;
        readonly IconEquipment equipment = new();
        IconEquipment.Variant[] variants = Array.Empty<IconEquipment.Variant>();
        GameObject model;
        ObjectField source;
        DropdownField variant;
        JToken appearance;
        Label unbound, appearanceLabel;
        ColorField ink;
        Slider yaw, pitch, zoom, horizontal, vertical;
        SliderInt outline;
        Image preview;
        Button save;
        Label status;
        IVisualElementScheduledItem redraw;

        [MenuItem("FFOne/Иконки", false, 8)]
        static void Open() => AuthoringWindow.OpenEditor<IconWindow>("Иконки");

        internal static void OpenModel(GameObject prefab, JToken draft)
        {
            var window = AuthoringWindow.OpenEditor<IconWindow>("Иконки");
            // The constructor may continue editing while the icon is being framed.
            window.SelectPrefab(prefab, draft?.DeepClone());
        }

        void CreateGUI()
        {
            minSize = new Vector2(350, 380);
            var root = rootVisualElement;
            ReleasePreview();
            root.Clear();
            AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/Editor/Authoring/IconWindow.uxml").CloneTree(root);
            source = root.Q<ObjectField>();
            source.objectType = typeof(GameObject);
            source.RegisterValueChangedCallback(evt => SelectPrefab(evt.newValue as GameObject));
            variant = root.Q<DropdownField>();
            unbound = root.Q<Label>(className: "icon-unbound");
            appearanceLabel = root.Q<Label>(className: "icon-appearance");
            variant.RegisterValueChangedCallback(_ =>
            {
                variantIndex = Mathf.Max(0, variant.index);
                UpdateFrame();
            });
            preview = root.Q<Image>(className: "icon-result");
            status = root.Q<Label>(className: "author-status");
            var stage = root.Q(className: "icon-stage");
            root.Q<Toggle>().RegisterValueChangedCallback(evt => stage.EnableInClassList("light", evt.newValue));
            var nanos = root.Q<Button>(className: "icon-nanos");
            nanos.clicked += () =>
            {
                string[] paths = IconGenerator.NanoPaths();
                var options = paths.Select((path, i) => new KeyValuePair<int, string>(i, Path.GetFileNameWithoutExtension(path)));
                AuthoringWindow.Pick(nanos, options, index => SelectPrefab(AssetDatabase.LoadAssetAtPath<GameObject>(paths[index])));
            };
            yaw = root.Q<Slider>(className: "icon-yaw");
            pitch = root.Q<Slider>(className: "icon-pitch");
            zoom = root.Q<Slider>(className: "icon-zoom");
            horizontal = root.Q<Slider>(className: "icon-x");
            vertical = root.Q<Slider>(className: "icon-y");
            outline = root.Q<SliderInt>();
            ink = root.Q<ColorField>();
            foreach (var control in new[] { yaw, pitch, zoom, horizontal, vertical })
                control.RegisterValueChangedCallback(_ => UpdateFrame());
            outline.RegisterValueChangedCallback(_ => UpdateFrame());
            ink.RegisterValueChangedCallback(_ => UpdateFrame());
            save = root.Q<Button>(className: "icon-save");
            save.clicked += () => Run(Save);
            root.Q<Button>(className: "icon-batch").clicked += () => Run(ExportNanos);
            root.Q<Button>(className: "icon-reset").clicked += () => SelectPrefab(prefab, appearance);
            if (!prefab && appearance == null)
            {
                var selected = Selection.activeObject as GameObject;
                string first = IconGenerator.NanoPaths().FirstOrDefault();
                prefab = selected && AssetDatabase.Contains(selected) ? selected :
                    first == null ? null : AssetDatabase.LoadAssetAtPath<GameObject>(first);
                frame = IconFrame.Default(IconGenerator.IsNano(prefab));
            }
            RefreshControls();
        }

        void SelectPrefab(GameObject value, JToken draft = null)
        {
            if (value != prefab) variantIndex = 0;
            appearance = draft;
            prefab = value;
            frame = IconFrame.Default(IconGenerator.IsNano(value));
            if (source != null) RefreshControls();
        }

        void RefreshControls()
        {
            source.SetValueWithoutNotify(prefab);
            appearanceLabel.EnableInClassList("ff-admin-hidden", appearance == null);
            if (appearance != null) appearanceLabel.text = $"Снимок облика HNPC {appearance["index"]}   ·   {HnpcWindow.Describe(appearance)}";
            redraw?.Pause();
            ReleasePreview();
            save.SetEnabled(false);
            variant.AddToClassList("ff-admin-hidden");
            unbound.AddToClassList("ff-admin-hidden");
            model = null;
            variants = Array.Empty<IconEquipment.Variant>();
            try
            {
                var resolved = IconEquipment.Resolve(prefab);
                variants = equipment.For(resolved);
                model = resolved;
            }
            catch (Exception ex) { Status(ex.Message, true); return; }
            if (variantIndex < 0 || variantIndex >= variants.Length) variantIndex = 0;
            if (variants.Length > 0)
            {
                variant.choices = variants.Select(v => v.Caption).ToList();
                variant.SetValueWithoutNotify(variants[variantIndex].Caption);
                variant.SetEnabled(variants.Length > 1);
                variant.RemoveFromClassList("ff-admin-hidden");
            }
            else if (IconEquipment.IsEquipment(model)) unbound.RemoveFromClassList("ff-admin-hidden");
            yaw.SetValueWithoutNotify(frame.Yaw);
            pitch.SetValueWithoutNotify(frame.Pitch);
            zoom.SetValueWithoutNotify(frame.Zoom);
            horizontal.SetValueWithoutNotify(frame.ShiftX);
            vertical.SetValueWithoutNotify(frame.ShiftY);
            outline.SetValueWithoutNotify(frame.Outline);
            ink.SetValueWithoutNotify(frame.Ink);
            UpdateFrame();
        }

        void UpdateFrame()
        {
            frame.Yaw = yaw.value;
            frame.Pitch = pitch.value;
            frame.Zoom = zoom.value;
            frame.ShiftX = horizontal.value;
            frame.ShiftY = vertical.value;
            frame.Outline = outline.value;
            frame.Ink = ink.value;
            ink.SetEnabled(frame.Outline > 0);
            save.SetEnabled(false);
            redraw?.Pause();
            redraw = rootVisualElement.schedule.Execute(() => Run(() =>
            {
                ReleasePreview();
                preview.image = IconGenerator.Render(model, frame, variants.ElementAtOrDefault(variantIndex), appearance);
                save.SetEnabled(true);
                Status(preview.image.name);
            })).StartingIn(85);
        }

        void ReleasePreview()
        {
            if (preview == null || !preview.image) return;
            DestroyImmediate(preview.image);
            preview.image = null;
        }

        void OnDisable()
        {
            redraw?.Pause();
            ReleasePreview();
            source = null;
        }

        void Run(Action operation)
        {
            try { operation(); }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        void Status(string text, bool error = false)
        {
            status.text = status.tooltip = text;
            status.EnableInClassList("error", error);
        }

        void Save()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Перед сохранением остановите Play Mode.");
            EnvironmentWorldWorkspace.EnsureFolder(Output);
            string path = SavePng((Texture2D)preview.image, Output, appearance == null ? AssetDatabase.GetAssetPath(prefab) : preview.image.name);
            ForgeAddressables.Register(new[] { path }, AddressableAssetSettingsDefaultObject.GetSettings(false));
            EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<Texture2D>(path));
            Status("Сохранено   " + path);
        }

        void ExportNanos()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Для генерации иконок остановите Play Mode.");
            var nanos = IconGenerator.NanoPaths();
            if (nanos.Length == 0) throw new InvalidOperationException("Префабы Nano не найдены.");
            var batch = frame;
            batch.Zoom = 1;
            batch.ShiftX = batch.ShiftY = 0;
            if (!IconGenerator.IsNano(prefab) && batch.Outline == 0) batch.Outline = IconFrame.Default(true).Outline;
            if (!EditorUtility.DisplayDialog("Иконки Nano",
                $"Создать {nanos.Length} PNG в новой папке? У каждого Nano будет автоматическое кадрирование. Сохранятся текущий ракурс и обводка {batch.Outline} px.",
                "Создать", "Отмена")) return;
            EnvironmentWorldWorkspace.EnsureFolder(Output);
            string folder = AssetDatabase.GenerateUniqueAssetPath(Output + "/Nanos");
            EnvironmentWorldWorkspace.EnsureFolder(folder);
            var paths = new List<string>();
            var failed = new List<string>();
            try
            {
                foreach (string path in nanos)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Иконки Nano", Path.GetFileNameWithoutExtension(path),
                        (paths.Count + failed.Count) / (float)nanos.Length)) break;
                    Texture2D image = null;
                    try
                    {
                        image = IconGenerator.Render(AssetDatabase.LoadAssetAtPath<GameObject>(path), batch);
                        paths.Add(SavePng(image, folder, path));
                    }
                    catch (Exception ex)
                    {
                        failed.Add(Path.GetFileNameWithoutExtension(path));
                        Debug.LogWarning($"Не удалось создать иконку {path} — {ex.Message}");
                    }
                    finally { if (image) DestroyImmediate(image); }
                }
                ForgeAddressables.Register(paths, AddressableAssetSettingsDefaultObject.GetSettings(false));
            }
            finally { EditorUtility.ClearProgressBar(); }
            EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<DefaultAsset>(folder));
            Status($"Сохранено {paths.Count} из {nanos.Length} в {folder}" +
                (failed.Count > 0 ? ". Пропущены " + string.Join(", ", failed) : ""), failed.Count > 0);
        }

        static string SavePng(Texture2D icon, string directory, string model)
        {
            string path = AssetDatabase.GenerateUniqueAssetPath(directory + "/" + Path.GetFileNameWithoutExtension(model) + ".png");
            byte[] data = icon.EncodeToPNG();
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                stream.Write(data, 0, data.Length);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.alphaSource = TextureImporterAlphaSource.FromInput;
            importer.alphaIsTransparency = true;
            importer.mipmapEnabled = false;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.SaveAndReimport();
            return path;
        }
    }
}
