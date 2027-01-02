using System;
using System.Collections.Generic;
using FFOne.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Kind = FFOne.World.WaterShape.Kind;

namespace FFOne.Editor
{
    public sealed class WaterWindow : EditorWindow
    {
        readonly List<Scene> scenes = new();
        readonly List<(Component target, GUIContent label)> rows = new();
        readonly List<int> visible = new();
        string[] sceneNames = Array.Empty<string>();
        Scene destination;
        Vector2 scroll;
        [SerializeField] string search = "";

        [MenuItem("FFOne/World/Вода")]
        public static void Open() => GetWindow<WaterWindow>("Вода");

        void OnEnable()
        {
            minSize = new Vector2(310, 260);
            EditorApplication.hierarchyChanged += Refresh;
            EditorSceneManager.sceneOpened += Opened;
            EditorSceneManager.sceneClosed += Closed;
            Undo.undoRedoPerformed += Refresh;
            Refresh();
        }

        void OnDisable()
        {
            EditorApplication.hierarchyChanged -= Refresh;
            EditorSceneManager.sceneOpened -= Opened;
            EditorSceneManager.sceneClosed -= Closed;
            Undo.undoRedoPerformed -= Refresh;
        }

        void Opened(Scene scene, OpenSceneMode mode) => Refresh();
        void Closed(Scene scene) => Refresh();
        void OnSelectionChange() => Repaint();

        internal static WaterShape[] Shapes(Scene scene) => scene.GetComponentsInChildren<WaterShape>(true);

        void Refresh()
        {
            scenes.Clear();
            rows.Clear();
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage && stage.scene.isLoaded) scenes.Add(stage.scene);
            else
            {
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    var scene = SceneManager.GetSceneAt(i);
                    if (scene.isLoaded && !EditorSceneManager.IsPreviewScene(scene)) scenes.Add(scene);
                }
            }
            sceneNames = scenes.ConvertAll(s => string.IsNullOrEmpty(s.name) ? "Новая сцена" : s.name).ToArray();
            if (!scenes.Contains(destination)) destination = SceneManager.GetActiveScene();
            if (!scenes.Contains(destination) && scenes.Count > 0) destination = scenes[0];
            foreach (var scene in scenes)
            {
                foreach (var shape in Shapes(scene))
                {
                    var collider = shape.SurfaceCollider ? shape.SurfaceCollider : shape.GetComponent<MeshCollider>();
                    var type = collider && collider.gameObject.layer is SurfaceInfection.WaterLayer or SurfaceInfection.FusionMatterLayer
                        ? LayerMask.LayerToName(collider.gameObject.layer) : "визуальный";
                    Add(shape, type, shape.Shape.ToString());
                }
                foreach (var volume in scene.GetComponentsInChildren<WaterVolume>(true))
                    Add(volume, "Объём " + volume.Liquid, nameof(WaterVolume));
            }
            Filter();
        }

        void Add(Component target, string type, string kind)
        {
            string path = AnimationUtility.CalculateTransformPath(target.transform, null);
            string scene = target.gameObject.scene.name;
            rows.Add((target, new GUIContent($"{scene}  ·  {type}  ·  {target.name}", $"{scene}/{path}  ·  {kind}")));
        }

        void Filter()
        {
            visible.Clear();
            string query = search.Trim();
            for (int i = 0; i < rows.Count; i++)
            {
                var label = rows[i].label;
                if (label.text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    label.tooltip.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    visible.Add(i);
            }
            Repaint();
        }

        void OnGUI()
        {
            if (scenes.Count > 0)
            {
                int index = EditorGUILayout.Popup("Добавить в сцену", scenes.IndexOf(destination), sceneNames);
                if (index >= 0) destination = scenes[index];
                using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode || !destination.isLoaded))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        Create("Озеро", Kind.Polygon);
                        Create("Река", Kind.River);
                        Create("Водопад", Kind.Waterfall);
                    }
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        Create("Кисть воды", Kind.Brush);
                        Create("Кисть Fusion Matter", Kind.Brush, true);
                    }
                    if (GUILayout.Button("Подводный объём"))
                    {
                        var view = SceneView.lastActiveSceneView;
                        var stage = PrefabStageUtility.GetCurrentPrefabStage();
                        CreateVolume(destination, stage ? stage.prefabContentsRoot : null, view ? view.pivot : Vector3.zero);
                    }
                }
                EditorGUILayout.HelpBox("Центр вида Scene задаёт место создания. В Inspector выберите способ рисования. Верхнюю грань подводного объёма совместите с уровнем воды.", MessageType.Info);
            }
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                EditorGUI.BeginChangeCheck();
                search = EditorGUILayout.TextField(search, EditorStyles.toolbarSearchField);
                if (EditorGUI.EndChangeCheck())
                {
                    scroll = Vector2.zero;
                    Filter();
                }
                GUILayout.Label($"{visible.Count} / {rows.Count}", EditorStyles.miniLabel);
                if (GUILayout.Button("Обновить", EditorStyles.toolbarButton)) Refresh();
            }
            if (visible.Count == 0)
            {
                EditorGUILayout.LabelField("Вода не найдена в открытых сценах.");
                return;
            }
            using var list = new EditorGUILayout.ScrollViewScope(scroll);
            scroll = list.scrollPosition;
            float height = EditorGUIUtility.singleLineHeight + 4;
            Rect area = EditorGUILayout.GetControlRect(false, height * visible.Count);
            int first = Mathf.Max(0, Mathf.FloorToInt(scroll.y / height));
            int end = Mathf.Min(visible.Count, first + Mathf.CeilToInt(position.height / height) + 1);
            for (int i = first; i < end; i++)
            {
                var row = rows[visible[i]];
                if (!row.target) continue;
                var rect = new Rect(area.x, area.y + height * i, area.width, height);
                if (Selection.activeGameObject == row.target.gameObject)
                    EditorGUI.DrawRect(rect, new Color(.2f, .5f, .85f, .38f));
                if (!GUI.Button(rect, row.label, EditorStyles.label)) continue;
                Selection.activeGameObject = row.target.gameObject;
                var view = SceneView.lastActiveSceneView;
                if (view) view.FrameSelected();
                EditorGUIUtility.PingObject(row.target.gameObject);
            }
        }

        internal static WaterVolume CreateVolume(Scene scene, GameObject parent, Vector3 surface)
        {
            var go = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Water Volume");
            GameObjectUtility.SetParentAndAlign(go, parent);
            go.transform.SetPositionAndRotation(surface, Quaternion.identity);
            var volume = go.AddComponent<WaterVolume>();
            Undo.RegisterCreatedObjectUndo(go, "Create water volume");
            Selection.activeGameObject = go;
            return volume;
        }

        void Create(string label, Kind kind, bool infected = false)
        {
            if (!GUILayout.Button(label)) return;
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            WaterEditing.Create(kind, stage ? stage.prefabContentsRoot : null, infected, destination);
        }
    }
}
