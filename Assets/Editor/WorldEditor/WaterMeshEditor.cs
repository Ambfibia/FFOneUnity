using System.Collections.Generic;
using FFOne.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FFOne.Editor
{
    // One imported surface can contain disconnected pools at several elevations, with
    // different tessellation for physics. Preserve the topology and deform both in world space.
    sealed class WaterMeshEditor
    {
        const string CopyLabel = "FFOneWaterMesh";

        MeshFilter filter;
        MeshCollider collider;
        Mesh editable, editablePhysics;
        int selected = -1;
        bool editing;
        float radius = 8, elevation;

        Mesh Surface => filter && filter.sharedMesh ? filter.sharedMesh : collider ? collider.sharedMesh : null;

        public void Inspector(WaterShape shape)
        {
            filter = shape.GetComponent<MeshFilter>();
            collider = shape.SurfaceCollider;
            EditorGUILayout.LabelField("Вода • исходная сетка", EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(true))
                EditorGUILayout.ObjectField("Геометрия", Surface, typeof(Mesh), false);
            using var serialized = new SerializedObject(shape);
            var link = serialized.FindProperty(nameof(WaterShape.SurfaceCollider));
            EditorGUILayout.PropertyField(link, new GUIContent("Коллайдер жидкости"));
            if (serialized.ApplyModifiedProperties()) collider = shape.SurfaceCollider;
            if (!Surface)
            {
                EditorGUILayout.HelpBox("Нужен меш поверхности или коллайдер жидкости.", MessageType.Warning);
                return;
            }

            var stage = PrefabStageUtility.GetPrefabStage(shape.gameObject);
            if (stage != null && !PreparePrefab(shape))
            {
                EditorGUILayout.HelpBox("Для префаба сохраните редактируемую копию меша. Правки на участке хранятся прямо в его сцене.", MessageType.Info);
                if (GUILayout.Button("Создать копию для префаба…"))
                {
                    var path = EditorUtility.SaveFilePanelInProject("Сетка воды", shape.name, "asset", "Сохранить копию меша");
                    if (!string.IsNullOrEmpty(path)) PreparePrefab(shape, path);
                }
                return;
            }
            if (EditorUtility.IsPersistent(shape))
            {
                EditorGUILayout.HelpBox("Откройте префаб или выберите экземпляр на участке.", MessageType.Info);
                return;
            }

            EditorGUILayout.HelpBox("Выберите точку мышью в окне сцены и потяните за оси. Радиус задаёт плавный переход к соседним вершинам. При нуле перемещаются только совпадающие точки.", MessageType.None);
            editing = GUILayout.Toggle(editing, "Править сетку", "Button");
            radius = Mathf.Max(0, EditorGUILayout.FloatField("Радиус, м", radius));
            elevation = EditorGUILayout.FloatField("Сдвиг высоты, м", elevation);
            using (new EditorGUI.DisabledScope(Mathf.Approximately(elevation, 0)))
                if (GUILayout.Button("Сдвинуть всю поверхность"))
                {
                    Move(shape, Vector3.zero, Vector3.up * elevation, float.PositiveInfinity);
                    elevation = 0;
                }
        }

        public void SceneGUI(WaterShape shape)
        {
            if (!editing || !Surface || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (PrefabStageUtility.GetPrefabStage(shape.gameObject) && !PreparePrefab(shape)) return;
            var e = Event.current;
            if (e.alt) return;
            var vertices = Surface.vertices;
            var transform = filter && filter.sharedMesh ? filter.transform : collider.transform;
            int closest = -1;
            float best = 16 * 16;
            using var scope = new Handles.DrawingScope(Color.cyan);
            if (e.type is EventType.Repaint or EventType.MouseDown or EventType.Layout)
            {
                for (int i = 0; i < vertices.Length; i++)
                {
                    Vector3 point = transform.TransformPoint(vertices[i]);
                    Vector3 gui = HandleUtility.WorldToGUIPointWithDepth(point);
                    if (gui.z <= 0) continue;
                    float distance = ((Vector2)gui - e.mousePosition).sqrMagnitude;
                    if (distance < best)
                    {
                        best = distance;
                        closest = i;
                    }
                    if (distance < 90 * 90 && e.type == EventType.Repaint)
                        Handles.DotHandleCap(0, point, Quaternion.identity, HandleUtility.GetHandleSize(point) * .035f, EventType.Repaint);
                }
            }

            if (selected >= 0 && selected < vertices.Length)
            {
                var center = transform.TransformPoint(vertices[selected]);
                if (radius > 0) Handles.DrawWireDisc(center, Vector3.up, radius);
                EditorGUI.BeginChangeCheck();
                var moved = Handles.PositionHandle(center, Quaternion.identity);
                if (EditorGUI.EndChangeCheck())
                    Move(shape, center, moved - center, radius);
            }
            if (e.type == EventType.MouseMove) SceneView.RepaintAll();
            int control = GUIUtility.GetControlID(FocusType.Passive);
            if (closest < 0) return;
            if (e.type == EventType.Layout) HandleUtility.AddDefaultControl(control);
            if (e.type == EventType.MouseDown && e.button == 0 && HandleUtility.nearestControl == control)
            {
                selected = closest;
                e.Use();
                SceneView.RepaintAll();
            }
        }

        // Only Prefab Mode can edit a saved copy in place. A placed instance
        // must still detach its own geometry before modifying it.
        internal bool PreparePrefab(WaterShape shape, string path = null)
        {
            filter = shape.GetComponent<MeshFilter>();
            collider = shape.SurfaceCollider;
            bool visual = filter && NeedsCopy(filter.sharedMesh, ref editable);
            bool physics = collider && NeedsCopy(collider.sharedMesh, ref editablePhysics);
            if (!visual && !physics) return true;
            if (string.IsNullOrEmpty(path)) return false;
            if (visual)
            {
                editable = Copy(filter.sharedMesh);
                SaveCopy(filter, editable, path);
            }
            if (physics)
            {
                editablePhysics = Copy(collider.sharedMesh);
                editablePhysics.SetPreBakeCollisionMesh(collider.convex, true);
                SaveCopy(collider, editablePhysics, visual ? path[..^6] + " Collision.asset" : path);
            }
            return true;
        }

        static bool NeedsCopy(Mesh mesh, ref Mesh editable)
        {
            if (!mesh || mesh == editable) return false;
            if (!AssetDatabase.IsMainAsset(mesh) || System.Array.IndexOf(AssetDatabase.GetLabels(mesh), CopyLabel) < 0)
                return true;
            editable = mesh;
            return false;
        }

        static void SaveCopy(Component owner, Mesh mesh, string path)
        {
            AssetDatabase.CreateAsset(mesh, AssetDatabase.GenerateUniqueAssetPath(path));
            AssetDatabase.SetLabels(mesh, new[] { CopyLabel });
            Assign(owner, mesh);
        }

        static Mesh Copy(Mesh original)
        {
            var result = Object.Instantiate(original);
            result.name = original.name;
            result.hideFlags = HideFlags.None;
            return result;
        }

        static void Assign(Component owner, Mesh mesh)
        {
            Undo.RecordObject(owner, "Edit water surface");
            if (owner is MeshFilter filter) filter.sharedMesh = mesh;
            else ((MeshCollider)owner).sharedMesh = mesh;
            WaterEditing.Record(owner);
        }

        internal void Move(WaterShape shape, Vector3 center, Vector3 delta, float falloff)
        {
            if (shape.Shape != WaterShape.Kind.Authored || delta == Vector3.zero || Application.isPlaying) return;
            filter = shape.GetComponent<MeshFilter>();
            collider = shape.SurfaceCollider;
            bool visual = filter && filter.sharedMesh;
            if (visual && editable != filter.sharedMesh)
            {
                editable = Copy(filter.sharedMesh);
                Assign(filter, editable);
            }
            if (collider && collider.sharedMesh)
            {
                if (editablePhysics != collider.sharedMesh)
                {
                    editablePhysics = Copy(collider.sharedMesh);
                    editablePhysics.SetPreBakeCollisionMesh(collider.convex, true);
                }
                // Sample the old surface before moving any of its vertices.
                Deform(editablePhysics, collider.transform, center, delta, falloff, visual ? filter : null);
                Assign(collider, editablePhysics);
            }
            if (visual) Deform(editable, filter.transform, center, delta, falloff);
        }

        static float Weight(Vector3 point, Vector3 center, float radius)
        {
            float distance = Vector3.Distance(point, center);
            return radius > 0 ? Mathf.SmoothStep(1, 0, distance / radius) : distance < .001f ? 1 : 0;
        }

        static void Deform(Mesh mesh, Transform transform, Vector3 center, Vector3 delta, float radius, MeshFilter surface = null)
        {
            Undo.RegisterCompleteObjectUndo(mesh, "Edit water surface");
            var vertices = mesh.vertices;
            Vector3 offset = transform.InverseTransformVector(delta);
            var weights = surface && !float.IsPositiveInfinity(radius)
                ? SurfaceWeights(surface, transform, vertices, center, radius) : null;
            for (int i = 0; i < vertices.Length; i++)
            {
                float weight = weights != null ? weights[i] : Weight(transform.TransformPoint(vertices[i]), center, radius);
                vertices[i] += weight * offset;
            }
            mesh.vertices = vertices;
            mesh.RecalculateBounds();
            if (!float.IsPositiveInfinity(radius) && mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Normal))
                mesh.RecalculateNormals();
            EditorUtility.SetDirty(mesh);
            if (!EditorUtility.IsPersistent(mesh)) EditorSceneManager.MarkSceneDirty(transform.gameObject.scene);
        }

        // A refined collision edge can have several extra vertices beyond the
        // brush radius. They must stay on the deformed triangle, including after
        // another drag. Keep the brush falloff for physics-only parts of a pool.
        static float[] SurfaceWeights(MeshFilter surface, Transform body, Vector3[] vertices, Vector3 center, float radius)
        {
            var points = surface.sharedMesh.vertices;
            var weights = new float[points.Length];
            var byPosition = new Dictionary<Vector3, float>(points.Length);
            for (int i = 0; i < points.Length; i++)
            {
                points[i] = surface.transform.TransformPoint(points[i]);
                weights[i] = Weight(points[i], center, radius);
                byPosition[points[i]] = weights[i];
            }
            var result = new float[vertices.Length];
            var extra = new List<(int index, Vector3 position)>();
            for (int i = 0; i < vertices.Length; i++)
            {
                var p = body.TransformPoint(vertices[i]);
                if (byPosition.TryGetValue(p, out result[i])) continue;
                result[i] = Weight(p, center, radius);
                extra.Add((i, p));
            }
            if (extra.Count == 0) return result;

            const float tolerance = .001f;
            var triangles = surface.sharedMesh.triangles;
            for (int i = 0; i < triangles.Length && extra.Count > 0; i += 3)
            {
                int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                var bounds = new Bounds(points[a], Vector3.zero);
                bounds.Encapsulate(points[b]);
                bounds.Encapsulate(points[c]);
                bounds.Expand(2 * tolerance);
                var ab = points[b] - points[a];
                var ac = points[c] - points[a];
                var normal = Vector3.Cross(ab, ac);
                float areaSquared = normal.sqrMagnitude;
                if (areaSquared <= 0) continue;
                for (int j = extra.Count - 1; j >= 0; j--)
                {
                    var (index, p) = extra[j];
                    if (!bounds.Contains(p)) continue;
                    var ap = p - points[a];
                    float height = Vector3.Dot(ap, normal);
                    if (height * height > tolerance * tolerance * areaSquared) continue;
                    float u = Vector3.Dot(Vector3.Cross(ap, ac), normal) / areaSquared;
                    float v = Vector3.Dot(Vector3.Cross(ab, ap), normal) / areaSquared;
                    if (u < -.00001f || v < -.00001f || u + v > 1.00001f) continue;
                    result[index] = (1 - u - v) * weights[a] + u * weights[b] + v * weights[c];
                    extra.RemoveAt(j);
                }
            }
            return result;
        }
    }
}
