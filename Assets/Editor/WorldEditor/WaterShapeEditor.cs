using FFOne.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Kind = FFOne.World.WaterShape.Kind;

namespace FFOne.Editor
{
    [CustomEditor(typeof(WaterShape))]
    public sealed class WaterShapeEditor : UnityEditor.Editor
    {
        const string Menu = "GameObject/FFOne/Water/";

        [MenuItem(Menu + "Water Surface", false, 10)]
        static void Surface(MenuCommand command) => Create(Kind.Surface, command.context as GameObject);

        [MenuItem(Menu + "River", false, 11)]
        static void River(MenuCommand command) => Create(Kind.River, command.context as GameObject);

        [MenuItem(Menu + "Waterfall", false, 12)]
        static void Waterfall(MenuCommand command)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/Environment/Water/Waterfalls/TwoStageWaterfall/Prefabs/TwoStageWaterfall.prefab");
            var parent = command.context as GameObject;
            var scene = parent ? parent.scene : UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage()?.scene ?? UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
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

        public static WaterShape Create(Kind kind, GameObject parent)
        {
            var guid = kind switch
            {
                Kind.Waterfall => "0f10819174bc91743a99231da4734dac",
                Kind.Foam => "62710f40aeaaf38439caea33bcae8063",
                Kind.Splash => "718ec8cd7a1fd0a4fbdefc722826b6d3",
                _ => "eb89d2f2b2186f5459db72c3f3f18a7f"
            };
            var material = AssetDatabase.GUIDToAssetPath(guid);
            var asset = AssetDatabase.LoadAssetAtPath<Material>(material);
            if (!asset) throw new System.InvalidOperationException("Missing water material " + material);

            var go = new GameObject(ObjectNames.NicifyVariableName(kind.ToString()));
            UnityEditor.SceneManagement.StageUtility.PlaceGameObjectInCurrentStage(go);
            GameObjectUtility.SetParentAndAlign(go, parent);
            if (!parent && SceneView.lastActiveSceneView)
                go.transform.position = SceneView.lastActiveSceneView.pivot;
            var shape = go.AddComponent<WaterShape>();
            shape.Shape = kind;
            if (kind == Kind.Waterfall)
                shape.Points = new[] { Vector3.zero, new Vector3(0, -.5f, 2), new Vector3(0, -7, 4), new Vector3(0, -8, 6) };
            if (kind == Kind.Waterfall) shape.RepeatLength = 10;
            if (kind == Kind.Foam) shape.Width = 1.5f;
            if (kind == Kind.Splash) shape.Length = shape.Width;
            var renderer = go.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = asset;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            shape.Rebuild();
            Undo.RegisterCreatedObjectUndo(go, "Create " + kind);
            Selection.activeGameObject = go;
            return shape;
        }

        public override void OnInspectorGUI()
        {
            var shape = (WaterShape)target;
            serializedObject.Update();
            EditorGUILayout.LabelField(shape.Shape.ToString(), EditorStyles.boldLabel);
            Field(nameof(WaterShape.Width));
            if (shape.Shape == Kind.Surface || shape.Shape == Kind.Splash)
                Field(nameof(WaterShape.Length));
            else
            {
                Field(nameof(WaterShape.Subdivisions));
                Field(nameof(WaterShape.Points));
                EditorGUILayout.HelpBox("Move the handles to shape the path. Click a sphere between points to insert a bend.", MessageType.Info);
                if (shape.Points.Length < 2)
                    EditorGUILayout.HelpBox("The path needs at least two points.", MessageType.Warning);
            }
            if (shape.Shape == Kind.Splash)
                Field(nameof(WaterShape.SprayHeight));
            if (shape.Shape != Kind.Surface && shape.Shape != Kind.River)
            {
                Field(nameof(WaterShape.FlowSpeed));
                Field(nameof(WaterShape.RepeatLength));
            }
            if (serializedObject.ApplyModifiedProperties())
                shape.Rebuild();
            if (shape.Shape == Kind.Waterfall && shape.Points.Length >= 2 && GUILayout.Button("Add splash at foot"))
            {
                var splash = Create(Kind.Splash, shape.gameObject);
                splash.transform.localPosition = shape.Points[^1] + Vector3.up * .03f;
                splash.Width = shape.Width * 1.15f;
                splash.Length = shape.Width * .8f;
                for (int i = shape.Points.Length - 2; i >= 0; i--)
                {
                    var direction = Vector3.ProjectOnPlane(shape.Points[^1] - shape.Points[i], Vector3.up);
                    if (direction.sqrMagnitude < .000001f) continue;
                    splash.transform.localRotation = Quaternion.LookRotation(direction);
                    break;
                }
                splash.Rebuild();
                Selection.activeGameObject = shape.gameObject;
            }
        }

        void Field(string field) => EditorGUILayout.PropertyField(serializedObject.FindProperty(field), true);

        void OnSceneGUI()
        {
            var shape = (WaterShape)target;
            var t = shape.transform;
            using var scope = new Handles.DrawingScope(Color.cyan, t.localToWorldMatrix);
            if (shape.Shape == Kind.Surface || shape.Shape == Kind.Splash)
            {
                EditorGUI.BeginChangeCheck();
                var x = Handles.Slider(Vector3.right * (shape.Width / 2), Vector3.right);
                var z = Handles.Slider(Vector3.forward * (shape.Length / 2), Vector3.forward);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(shape, "Resize water");
                    shape.Width = Mathf.Max(.01f, x.x * 2);
                    shape.Length = Mathf.Max(.01f, z.z * 2);
                    Changed(shape);
                }
                return;
            }

            var points = shape.Points;
            for (int i = 0; i < points.Length; i++)
            {
                EditorGUI.BeginChangeCheck();
                var point = Handles.PositionHandle(points[i], Quaternion.identity);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(shape, "Move water point");
                    points[i] = point;
                    Changed(shape);
                }
                if (i == 0) continue;
                Handles.DrawDottedLine(points[i-1], points[i], 4);
                var mid = (points[i-1] + points[i]) / 2;
                float size = HandleUtility.GetHandleSize(mid) * .075f;
                if (Handles.Button(mid, Quaternion.identity, size, size, Handles.SphereHandleCap))
                {
                    Undo.RecordObject(shape, "Insert water point");
                    ArrayUtility.Insert(ref shape.Points, i, mid);
                    Changed(shape);
                    break;
                }
            }
        }

        static void Changed(WaterShape shape)
        {
            shape.Rebuild();
            PrefabUtility.RecordPrefabInstancePropertyModifications(shape);
            EditorUtility.SetDirty(shape);
        }
    }
}
