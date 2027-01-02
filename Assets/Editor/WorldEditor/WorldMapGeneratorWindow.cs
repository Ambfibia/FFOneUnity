using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FFOne.Editor
{
    public sealed class WorldMapGeneratorWindow : EditorWindow
    {
        static readonly string[] Views = { "Выбранный тайл", "Обучение" };
        [SerializeField] string tile;
        [SerializeField] bool tutorialPreview;
        string[] tiles;
        (Texture2D texture, Rect uv) preview;
        string error;

        [MenuItem("FFOne/World/Генератор карты")]
        public static void Open() => GetWindow<WorldMapGeneratorWindow>("Генератор карты");

        void OnEnable()
        {
            minSize = new Vector2(340, 360);
            RefreshTiles();
        }

        void OnProjectChange() => RefreshTiles();
        void OnHierarchyChange() => Repaint();

        string ActiveTile()
        {
            var scene = SceneManager.GetActiveScene();
            return Array.IndexOf(tiles, scene.name) >= 0 && scene.path == EnvironmentWorldWorkspace.ScenePath(scene.name)
                ? scene.name : null;
        }

        void RefreshTiles()
        {
            tiles = EnvironmentWorldWorkspace.TileIds();
            if (tiles.Length == 0)
            {
                preview = default;
                return;
            }
            if (Array.IndexOf(tiles, tile) < 0)
                tile = ActiveTile() ?? (Array.IndexOf(tiles, "map_11_00") >= 0 ? "map_11_00" : tiles[0]);
            RefreshPreview();
        }

        void RefreshPreview()
        {
            preview = WorldMapGenerator.Preview(tutorialPreview ? "tutorial" : tile);
            Repaint();
        }

        void OnGUI()
        {
            if (tiles.Length == 0)
            {
                EditorGUILayout.HelpBox("Нет опубликованных тайлов мира.", MessageType.Info);
                return;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                string selected = tiles[EditorGUILayout.Popup(Array.IndexOf(tiles, tile), tiles)];
                string active = ActiveTile();
                using (new EditorGUI.DisabledScope(active == null))
                    if (GUILayout.Button("Активная сцена", GUILayout.Width(130))) selected = active;
                if (selected != tile)
                {
                    tile = selected;
                    tutorialPreview = false;
                    error = null;
                    RefreshPreview();
                }
            }

            EditorGUILayout.HelpBox("Генератор читает сохранённые сцены. Карта обучения занимает исходный квадрат " +
                "от map_00_00 до map_02_02. Затопленный Сквер находится в map_11_00.", MessageType.Info);
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(tutorialPreview ? "Пересобрать обучение" : "Пересобрать тайл")) Rebuild(false);
                if (GUILayout.Button("Пересобрать весь мир")) Rebuild(true);
            }
            if (!string.IsNullOrEmpty(error)) EditorGUILayout.HelpBox(error, MessageType.Error);
            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("Предпросмотр", EditorStyles.boldLabel);
                using (new EditorGUI.DisabledScope(!preview.texture))
                if (GUILayout.Button("Сохранить PNG", GUILayout.Width(130)))
                {
                    string path = EditorUtility.SaveFilePanel("Сохранить карту", Application.dataPath + "/../Logs",
                        tutorialPreview ? "tutorial" : tile, "png");
                    if (!string.IsNullOrEmpty(path)) Export(preview.texture, preview.uv, path);
                }
            }
            bool showTutorial = GUILayout.Toolbar(tutorialPreview ? 1 : 0, Views) == 1;
            if (showTutorial != tutorialPreview)
            {
                tutorialPreview = showTutorial;
                RefreshPreview();
            }
            DrawPreview();
        }

        // Export the same north-up projection as the preview, at one pixel per metre.
        internal static void Export(Texture2D texture, Rect uv, string path)
        {
            int width = Mathf.RoundToInt(uv.width * texture.width * 4);
            int height = Mathf.RoundToInt(uv.height * texture.height * 4);
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
            Texture2D image = null;
            try
            {
                image = new Texture2D(width, height, TextureFormat.RGBA32, false);
                Graphics.Blit(texture, target, uv.size, uv.position);
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                File.WriteAllBytes(path, image.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                if (image) DestroyImmediate(image);
            }
        }

        void DrawPreview()
        {
            var area = GUILayoutUtility.GetRect(100, 2048, 100, 2048, GUILayout.ExpandHeight(true));
            if (!preview.texture)
            {
                GUI.Label(area, "Карта ещё не собрана", EditorStyles.centeredGreyMiniLabel);
                return;
            }
            var size = new Vector2(preview.texture.width * Mathf.Abs(preview.uv.width),
                preview.texture.height * Mathf.Abs(preview.uv.height));
            size *= Mathf.Min(area.width / size.x, area.height / size.y);
            var image = new Rect(area.center - size * .5f, size);
            EditorGUI.DrawRect(image, new Color(.07f, .12f, .14f));
            GUI.DrawTextureWithTexCoords(image, preview.texture, preview.uv);
        }

        void Rebuild(bool all)
        {
            error = null;
            try
            {
                if (all) WorldMapGenerator.RebuildAll();
                else if (tutorialPreview) WorldMapGenerator.RebuildTutorial();
                else WorldMapGenerator.RebuildTile(tile);
            }
            catch (OperationCanceledException) { }
            catch (Exception exception) when (exception is not ExitGUIException)
            {
                error = "Не удалось пересобрать карту. " + exception.Message;
                Debug.LogException(exception);
            }
            finally { RefreshPreview(); }
        }
    }
}
