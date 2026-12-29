using System.Collections.Generic;
using FFOne.World;
using UnityEditor;
using UnityEngine;
using Kind = FFOne.World.WaterShape.Kind;

namespace FFOne.Editor
{
    [CustomEditor(typeof(WaterShape))]
    public sealed partial class WaterShapeEditor : UnityEditor.Editor
    {
        const string Menu = "GameObject/FFOne/Water/";

        [MenuItem(Menu + "Water Surface", false, 10)]
        static void Surface(MenuCommand command) => Create(Kind.Surface, command.context as GameObject);

        [MenuItem(Menu + "River", false, 11)]
        static void River(MenuCommand command) => Create(Kind.River, command.context as GameObject);

        [MenuItem(Menu + "Waterfall", false, 12)]
        static void Waterfall(MenuCommand command)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/Environment/Water/Waterfalls/TwoStageWaterfall/Prefabs/TwoStageWaterfall.prefab");
            var parent = command.context as GameObject;
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, WaterEditing.EditingScene(parent));
            GameObjectUtility.SetParentAndAlign(instance, parent);
            if (!parent && SceneView.lastActiveSceneView)
                instance.transform.position = SceneView.lastActiveSceneView.pivot;
            Undo.RegisterCreatedObjectUndo(instance, "Create waterfall");
            Selection.activeGameObject = instance;
        }

        [MenuItem(Menu + "Spline Waterfall", false, 15)]
        static void SplineWaterfall(MenuCommand command) => Create(Kind.Waterfall, command.context as GameObject);

        [MenuItem(Menu + "Water Foam", false, 13)]
        static void Foam(MenuCommand command) => Create(Kind.Foam, command.context as GameObject);

        [MenuItem(Menu + "Water Splash", false, 14)]
        static void Splash(MenuCommand command) => Create(Kind.Splash, command.context as GameObject);

        [MenuItem(Menu + "Polygon Lake", false, 16)]
        static void Polygon(MenuCommand command) => Create(Kind.Polygon, command.context as GameObject);

        [MenuItem(Menu + "Water Brush", false, 17)]
        static void Brush(MenuCommand command) => Create(Kind.Brush, command.context as GameObject);

        [MenuItem(Menu + "Fusion Matter Brush", false, 18)]
        static void InfectedBrush(MenuCommand command)
        {
            if (!EditorApplication.isPlayingOrWillChangePlaymode)
                WaterEditing.Create(Kind.Brush, command.context as GameObject, true);
        }

        public static WaterShape Create(Kind kind, GameObject parent) =>
            EditorApplication.isPlayingOrWillChangePlaymode ? null : WaterEditing.Create(kind, parent);

        enum Mode { Edit, Draw, Extend, Branch, Paint, Erase, Fill, Level }

        readonly WaterMeshEditor meshEditor = new();
        readonly List<Vector3> path = new();
        Mode mode;
        int selected;
        int radius = 3;
        float depth = 1, blend = 2, clearance = .25f;
        bool firstHeight = true;
        string error;

        void OnEnable() => Undo.undoRedoPerformed += UndoChanged;

        void OnDisable()
        {
            Undo.undoRedoPerformed -= UndoChanged;
            ReleaseStroke();
        }

        void UndoChanged()
        {
            if (!target || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var shape = (WaterShape)target;
            if (shape.Shape == Kind.Authored || EditorUtility.IsPersistent(shape)) return;
            shape.Rebuild();
            SetMode(Mode.Edit);
        }

        void SetMode(Mode next)
        {
            ReleaseStroke();
            path.Clear();
            mode = next;
            error = null;
            SceneView.RepaintAll();
            Repaint();
        }

        public override void OnInspectorGUI()
        {
            var shape = (WaterShape)target;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorUtility.IsPersistent(shape))
            {
                EditorGUILayout.HelpBox("Откройте сцену или Prefab Mode вне Play Mode для правки воды.", MessageType.Info);
                return;
            }
            if (shape.Shape == Kind.Authored)
            {
                meshEditor.Inspector(shape);
                return;
            }
            var kind = shape.Shape;
            EditorGUILayout.LabelField(ObjectNames.NicifyVariableName(kind.ToString()), EditorStyles.boldLabel);
            if (WaterEditing.Liquid(kind)) LiquidControls(shape);
            serializedObject.Update();
            if (kind == Kind.Brush) Field(nameof(WaterShape.CellSize), "Размер клетки");
            if (kind is not (Kind.Polygon or Kind.Brush))
                Field(nameof(WaterShape.Width), shape.Banks.Length > 0 ? "Базовая ширина" : "Ширина");
            if (kind is Kind.Surface or Kind.Splash) Field(nameof(WaterShape.Length), "Длина");
            if (kind is Kind.River or Kind.Waterfall or Kind.Foam) Field(nameof(WaterShape.Subdivisions), "Сегментов на участок");
            if (kind == Kind.Splash) Field(nameof(WaterShape.SprayHeight), "Высота брызг");
            if (kind == Kind.River) Field(nameof(WaterShape.FollowRiver), "Течение вдоль русла");
            if (kind is Kind.Waterfall or Kind.Foam or Kind.Splash || (kind == Kind.River && shape.FollowRiver))
            {
                Field(nameof(WaterShape.FlowSpeed), "Скорость потока");
                Field(nameof(WaterShape.RepeatLength), "Длина повтора");
            }
            if (serializedObject.ApplyModifiedProperties()) WaterEditing.Changed(shape);

            if (kind is Kind.Polygon or Kind.Brush or Kind.Surface) LevelControls(shape);
            if (kind == Kind.Brush) BrushControls(shape);
            if (kind is Kind.River or Kind.Waterfall or Kind.Foam or Kind.Polygon) PathControls(shape);
            if (mode != Mode.Edit) ActiveControls(shape);
            if (!string.IsNullOrEmpty(error)) EditorGUILayout.HelpBox(error, MessageType.Warning);
            if (!string.IsNullOrEmpty(shape.GeometryError) && !(kind == Kind.Brush && shape.Cells.Length == 0))
                EditorGUILayout.HelpBox(shape.GeometryError, MessageType.Warning);
        }

        void Field(string field, string label) =>
            EditorGUILayout.PropertyField(serializedObject.FindProperty(field), new GUIContent(label));

        static void LiquidControls(WaterShape shape)
        {
            int type = shape.gameObject.layer switch
            {
                SurfaceInfection.WaterLayer => 0,
                SurfaceInfection.FusionMatterLayer => 1,
                _ => -1
            };
            var collider = shape.GetComponent<MeshCollider>();
            if (!collider) type = -1;
            EditorGUI.BeginChangeCheck();
            int value = EditorGUILayout.Popup("Жидкость", type, new[] { "Water", "Fusion Matter" });
            if (EditorGUI.EndChangeCheck() && value >= 0 && value != type) WaterEditing.SetLiquid(shape, value == 1);
            if (type < 0)
                EditorGUILayout.HelpBox("Только визуальный эффект. Выберите жидкость, чтобы задать слой, материал и коллайдер.", MessageType.Info);
        }

        void LevelControls(WaterShape shape)
        {
            using var row = new EditorGUILayout.HorizontalScope();
            EditorGUI.BeginChangeCheck();
            float level = EditorGUILayout.FloatField("Высота в мире", shape.transform.position.y);
            if (EditorGUI.EndChangeCheck() && float.IsFinite(level))
            {
                firstHeight = false;
                WaterEditing.SetLevel(shape, level);
            }
            ToolButton(Mode.Level, "Взять высоту");
        }

        void ToolButton(Mode tool, string label)
        {
            if (GUILayout.Toggle(mode == tool, label, EditorStyles.miniButton) != (mode == tool))
                SetMode(mode == tool ? Mode.Edit : tool);
        }

        void BrushControls(WaterShape shape)
        {
            radius = EditorGUILayout.IntSlider("Радиус, клеток", radius, 1, 64);
            EditorGUILayout.LabelField($"Ячеек воды: {shape.Cells.Length}");
            using (new EditorGUILayout.HorizontalScope())
            {
                ToolButton(Mode.Paint, "Кисть");
                ToolButton(Mode.Erase, "Ластик");
                ToolButton(Mode.Fill, "Залить низину");
            }
            EditorGUILayout.HelpBox("Задайте высоту воды и рисуйте в Scene. Заливка добавляет к рисунку связанную область Terrain ниже этой высоты.", MessageType.Info);
        }

        void PathControls(WaterShape shape)
        {
            bool lake = shape.Shape == Kind.Polygon;
            int count = shape.Points.Length;
            using (new EditorGUILayout.HorizontalScope())
            {
                ToolButton(Mode.Draw, lake ? "Новый контур" : "Новый путь");
                if (!lake) ToolButton(Mode.Extend, "Продолжить");
                if (shape.Shape == Kind.River && count > 0) ToolButton(Mode.Branch, "Ответвить");
            }
            if (lake) firstHeight = EditorGUILayout.Toggle("Высота по первой точке", firstHeight);
            if (mode != Mode.Edit || count == 0) return;
            EditorGUI.BeginChangeCheck();
            selected = EditorGUILayout.IntSlider("Выбранная точка", Mathf.Clamp(selected, 0, count - 1), 0, count - 1);
            if (EditorGUI.EndChangeCheck()) SceneView.RepaintAll();
            var position = shape.Points[selected];
            EditorGUI.BeginChangeCheck();
            if (lake)
            {
                var point = EditorGUILayout.Vector2Field("XZ", new Vector2(position.x, position.z));
                position = new Vector3(point.x, 0, point.y);
            }
            else position = EditorGUILayout.Vector3Field("XYZ", position);
            if (EditorGUI.EndChangeCheck()) MovePoint(shape, position);
            if (!lake)
            {
                EditorGUI.BeginChangeCheck();
                var banks = EditorGUILayout.Vector2Field("Слева и справа", shape.GetBanks(selected));
                if (EditorGUI.EndChangeCheck()) WaterEditing.SetBanks(shape, selected, banks);
                if (shape.Banks.Length > 0 && GUILayout.Button("Вернуть общую ширину"))
                {
                    Undo.RecordObject(shape, "Reset water banks");
                    shape.Banks = System.Array.Empty<Vector2>();
                    WaterEditing.Changed(shape);
                }
            }
            using (new EditorGUI.DisabledScope(count <= (lake ? 3 : 2)))
                if (GUILayout.Button("Удалить выбранную точку"))
                {
                    WaterEditing.Remove(shape, selected);
                    selected = Mathf.Max(0, selected - 1);
                }
            EditorGUILayout.HelpBox("Выберите узел в Scene. Нажмите на шарик между узлами, чтобы добавить точку.", MessageType.Info);
            if (shape.Shape == Kind.River) CarveControls(shape);
            if (shape.Shape == Kind.Waterfall) WaterfallControls(shape);
        }

        void CarveControls(WaterShape shape)
        {
            depth = Mathf.Max(.01f, EditorGUILayout.FloatField("Глубина русла, м", depth));
            blend = Mathf.Max(0, EditorGUILayout.FloatField("Сглаживание берега, м", blend));
            if (GUILayout.Button("Углубить русло в Terrain…") && EditorUtility.DisplayDialog("Углубить русло?",
                "Изменятся высоты и коллизия всех открытых Terrain под рекой. Для отмены используйте Undo.", "Углубить", "Отмена"))
                WaterTerrainTools.TryCarve(shape, depth, blend, out error);
        }

        void WaterfallControls(WaterShape shape)
        {
            if (!shape.LinkedSplash || !shape.LinkedFoam)
            {
                if (GUILayout.Button("Привязать пену и брызги к подножию")) WaterEditing.AddEffects(shape);
            }
            else
            {
                using var row = new EditorGUILayout.HorizontalScope();
                if (GUILayout.Button("Выбрать брызги")) Selection.activeGameObject = shape.LinkedSplash.gameObject;
                if (GUILayout.Button("Выбрать пену")) Selection.activeGameObject = shape.LinkedFoam.gameObject;
            }
            clearance = Mathf.Max(0, EditorGUILayout.FloatField("Отступ от скал, м", clearance));
            if (!GUILayout.Button("Построить путь по коллайдерам") ||
                !WaterTerrainTools.TryTraceFall(shape, clearance, out var points, out error)) return;

            var start = shape.GetBanks(0);
            var end = shape.GetBanks(shape.Points.Length - 1);
            Undo.RecordObject(shape, "Trace waterfall");
            shape.Points = points;
            shape.Banks = new Vector2[points.Length];
            for (int i = 0; i < points.Length; i++)
                shape.Banks[i] = Vector2.Lerp(start, end, (float)i / (points.Length - 1));
            selected = 0;
            WaterEditing.Changed(shape);
        }

        void ActiveControls(WaterShape shape)
        {
            string hint = mode switch
            {
                Mode.Draw when shape.Shape == Kind.Waterfall => "Укажите верх и низ водопада двумя кликами.",
                Mode.Draw when shape.Shape == Kind.Polygon => "Расставьте точки. Замкните контур кликом по первой точке или Enter.",
                Mode.Draw => "Наметьте путь кликами, затем нажмите Enter. Backspace убирает последнюю точку.",
                Mode.Extend => "Щёлкните на местности, чтобы добавить точку в конец.",
                Mode.Branch => "Укажите конец ответвления от выбранной точки.",
                Mode.Level => "Щёлкните по рельефу или объекту, чтобы выбрать высоту.",
                Mode.Fill => "Щёлкните внутри низины на Terrain.",
                _ => "Рисуйте левой кнопкой. Shift меняет кисть на ластик и обратно."
            };
            EditorGUILayout.HelpBox(hint + " Esc — выход из режима.", MessageType.Info);
            using var row = new EditorGUILayout.HorizontalScope();
            if (mode == Mode.Draw && path.Count >= (shape.Shape == Kind.Polygon ? 3 : 2) && GUILayout.Button("Применить"))
                FinishPath(shape);
            if (GUILayout.Button(mode == Mode.Draw ? "Отменить" : "Готово"))
                SetMode(Mode.Edit);
        }
    }
}
