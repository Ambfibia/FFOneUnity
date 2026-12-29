using System.Collections.Generic;
using FFOne.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Kind = FFOne.World.WaterShape.Kind;

namespace FFOne.Editor
{
    public sealed partial class WaterShapeEditor
    {
        int strokeControl;
        Vector2Int previousCell;
        HashSet<Vector2Int> stroke;

        void OnSceneGUI()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorUtility.IsPersistent(target)) return;
            var shape = (WaterShape)target;
            if (shape.Shape == Kind.Authored)
            {
                meshEditor.SceneGUI(shape);
                return;
            }
            if (mode != Mode.Edit)
            {
                DrawingInput(shape);
                return;
            }
            if (shape.Shape is Kind.Surface or Kind.Polygon or Kind.Brush)
            {
                var position = shape.transform.position;
                EditorGUI.BeginChangeCheck();
                var moved = Handles.Slider(position, Vector3.up);
                if (EditorGUI.EndChangeCheck())
                {
                    firstHeight = false;
                    WaterEditing.SetLevel(shape, moved.y);
                }
            }
            using var scope = new Handles.DrawingScope(Color.cyan, shape.transform.localToWorldMatrix);
            if (shape.Shape is Kind.Surface or Kind.Splash)
            {
                EditorGUI.BeginChangeCheck();
                var x = Handles.Slider(Vector3.right * (shape.Width / 2), Vector3.right);
                var z = Handles.Slider(Vector3.forward * (shape.Length / 2), Vector3.forward);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(shape, "Resize water");
                    shape.Width = Mathf.Max(.01f, x.x * 2);
                    shape.Length = Mathf.Max(.01f, z.z * 2);
                    WaterEditing.Changed(shape);
                }
            }
            else if (shape.Shape != Kind.Brush) PathHandles(shape);
        }

        void PathHandles(WaterShape shape)
        {
            var points = shape.Points;
            if (points.Length == 0) return;
            selected = Mathf.Clamp(selected, 0, points.Length - 1);
            bool lake = shape.Shape == Kind.Polygon;
            for (int i = 0; i < points.Length; i++)
            {
                var p = points[i];
                float size = HandleUtility.GetHandleSize(p);
                if (i != selected && Handles.Button(p, Quaternion.identity, size * .12f, size * .14f, Handles.CubeHandleCap))
                {
                    selected = i;
                    Repaint();
                    return;
                }
                if (i == 0 && !lake) continue;
                var previous = points[i == 0 ? points.Length - 1 : i - 1];
                Handles.DrawDottedLine(previous, p, 4);
                var mid = (previous + p) * .5f;
                if (shape.Shape == Kind.Waterfall && points.Length == 2) mid.y = Mathf.Lerp(previous.y, p.y, .25f);
                float dot = HandleUtility.GetHandleSize(mid) * .075f;
                if (Handles.Button(mid, Quaternion.identity, dot, dot, Handles.SphereHandleCap))
                {
                    selected = i == 0 ? points.Length : i;
                    WaterEditing.Insert(shape, selected, mid);
                    Repaint();
                    return;
                }
            }
            var center = points[selected];
            float scale = HandleUtility.GetHandleSize(center);
            EditorGUI.BeginChangeCheck();
            var moved = lake
                ? Handles.Slider2D(center, Vector3.up, Vector3.right, Vector3.forward, scale * .09f, Handles.RectangleHandleCap, Vector2.zero)
                : Handles.PositionHandle(center, Quaternion.identity);
            if (EditorGUI.EndChangeCheck()) MovePoint(shape, moved);
            if (lake) return;
            var right = shape.GetRight(selected);
            var banks = shape.GetBanks(selected);
            var leftEdge = center - right * banks.x;
            var rightEdge = center + right * banks.y;
            Handles.DrawLine(leftEdge, rightEdge);
            using var tint = new Handles.DrawingScope(Color.yellow);
            EditorGUI.BeginChangeCheck();
            leftEdge = Handles.Slider(leftEdge, -right, scale * .12f, Handles.CubeHandleCap, 0);
            rightEdge = Handles.Slider(rightEdge, right, scale * .12f, Handles.CubeHandleCap, 0);
            if (EditorGUI.EndChangeCheck())
                WaterEditing.SetBanks(shape, selected, new Vector2(Vector3.Dot(center - leftEdge, right), Vector3.Dot(rightEdge - center, right)));
        }

        void MovePoint(WaterShape shape, Vector3 point)
        {
            Undo.RecordObject(shape, "Move water point");
            if (shape.Shape == Kind.Polygon) point.y = 0;
            shape.Points[selected] = point;
            WaterEditing.Changed(shape);
        }

        void DrawingInput(WaterShape shape)
        {
            var e = Event.current;
            int id = GUIUtility.GetControlID(FocusType.Passive);
            if (e.type == EventType.KeyDown)
            {
                if (e.keyCode == KeyCode.Escape) SetMode(Mode.Edit);
                else if (mode == Mode.Draw && e.keyCode is KeyCode.Return or KeyCode.KeypadEnter) FinishPath(shape);
                else if (mode == Mode.Draw && e.keyCode == KeyCode.Backspace && path.Count > 0)
                {
                    path.RemoveAt(path.Count - 1);
                    error = null;
                }
                else return;
                e.Use();
                Repaint();
                HandleUtility.Repaint();
                return;
            }
            if (strokeControl != 0 && (e.rawType == EventType.MouseUp || e.type == EventType.Ignore))
            {
                ReleaseStroke();
                if (e.type == EventType.MouseUp) e.Use();
                return;
            }
            if (e.alt) return;
            if (e.type == EventType.Layout) HandleUtility.AddDefaultControl(id);
            if (e.type == EventType.MouseMove) HandleUtility.Repaint();
            if (e.type is not (EventType.Repaint or EventType.MouseDown or EventType.MouseDrag)) return;
            Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
            bool valid = TryPick(shape, ray, out var point);
            bool brush = mode is Mode.Paint or Mode.Erase;
            bool erase = (mode == Mode.Erase) != e.shift;
            if (e.type == EventType.Repaint)
            {
                DrawPreview(shape, point, valid, brush && erase);
                return;
            }
            if (e.button != 0) return;
            if (e.type == EventType.MouseDown && HandleUtility.nearestControl == id)
            {
                e.Use();
                if (!valid)
                    error = "Выберите точку на поверхности с коллайдером.";
                else if (brush)
                {
                    error = null;
                    strokeControl = GUIUtility.hotControl = id;
                    stroke = new HashSet<Vector2Int>(shape.Cells);
                    Undo.RegisterCompleteObjectUndo(shape, "Paint water");
                    previousCell = Cell(shape, point);
                    Paint(shape, previousCell, erase);
                }
                else Click(shape, point);
                Repaint();
                HandleUtility.Repaint();
            }
            else if (brush && strokeControl == id && e.type == EventType.MouseDrag)
            {
                if (valid) Paint(shape, Cell(shape, point), erase);
                e.Use();
            }
        }

        bool TryPick(WaterShape shape, Ray ray, out Vector3 point)
        {
            var t = shape.transform;
            bool waterPlane = mode is Mode.Paint or Mode.Erase or Mode.Fill ||
                (mode == Mode.Draw && shape.Shape == Kind.Polygon && (!firstHeight || path.Count > 0));
            if (!waterPlane)
            {
                int mask = Physics.DefaultRaycastLayers;
                if (shape.Shape != Kind.Waterfall)
                    mask &= ~((1 << SurfaceInfection.WaterLayer) | (1 << SurfaceInfection.FusionMatterLayer));
                var scene = shape.gameObject.scene.GetPhysicsScene();
                if (scene.Raycast(ray.origin, ray.direction, out var hit, Mathf.Infinity, mask, QueryTriggerInteraction.Ignore))
                {
                    point = hit.point;
                    return true;
                }
            }
            var origin = mode == Mode.Draw && shape.Shape == Kind.Polygon && firstHeight && path.Count > 0 ? path[0] : t.position;
            var plane = new Plane(t.up, origin);
            bool intersects = plane.Raycast(ray, out float distance);
            point = ray.GetPoint(distance);
            // Near the horizon a tiny pointer motion can jump kilometres on the drawing plane.
            return mode != Mode.Level && intersects && distance <= SceneView.currentDrawingSceneView.camera.farClipPlane;
        }

        void DrawPreview(WaterShape shape, Vector3 cursor, bool valid, bool erase)
        {
            using var scope = new Handles.DrawingScope(erase ? Color.red : Color.cyan);
            var t = shape.transform;
            for (int i = 0; i < path.Count; i++)
            {
                if (i > 0) Handles.DrawLine(path[i - 1], path[i], 3);
                Handles.DotHandleCap(0, path[i], Quaternion.identity, HandleUtility.GetHandleSize(path[i]) * .075f, EventType.Repaint);
            }
            if (!valid) return;
            if (mode is Mode.Paint or Mode.Erase)
            {
                var cell = Cell(shape, cursor);
                using var local = new Handles.DrawingScope(t.localToWorldMatrix);
                var center = new Vector3(cell.x + .5f, 0, cell.y + .5f) * shape.CellSize;
                Handles.DrawWireDisc(center, Vector3.up, (radius - .5f) * shape.CellSize);
                return;
            }
            Handles.DrawWireDisc(cursor, Vector3.up, HandleUtility.GetHandleSize(cursor) * .1f);
            if (path.Count > 0)
            {
                Handles.DrawLine(path[^1], cursor, 2);
                if (shape.Shape == Kind.Polygon) Handles.DrawDottedLine(cursor, path[0], 5);
            }
            if ((mode == Mode.Branch || mode == Mode.Extend) && shape.Points.Length > 0)
                Handles.DrawLine(t.TransformPoint(shape.Points[mode == Mode.Branch ? selected : shape.Points.Length - 1]), cursor, 2);
        }

        void Click(WaterShape shape, Vector3 point)
        {
            error = null;
            var local = shape.transform.InverseTransformPoint(point);
            switch (mode)
            {
                case Mode.Level:
                    WaterEditing.SetLevel(shape, point.y);
                    firstHeight = false;
                    SetMode(Mode.Edit);
                    break;
                case Mode.Fill:
                    if (!WaterTerrainTools.TryFill(shape, point, out var region, out error)) break;
                    var cells = new HashSet<Vector2Int>(shape.Cells);
                    cells.UnionWith(region);
                    Undo.RecordObject(shape, "Fill water basin");
                    CommitCells(shape, cells);
                    SetMode(Mode.Edit);
                    break;
                case Mode.Branch:
                    if (shape.Points[selected] == local) break;
                    SetMode(Mode.Edit);
                    WaterEditing.Branch(shape, selected, local);
                    break;
                case Mode.Extend:
                    if (shape.Points.Length > 0 && shape.Points[^1] == local) break;
                    selected = shape.Points.Length;
                    WaterEditing.Insert(shape, selected, local);
                    break;
                case Mode.Draw:
                    if (shape.Shape == Kind.Waterfall && path.Count == 1 && point.y >= path[0].y)
                    {
                        error = "Укажите основание ниже начала водопада.";
                        break;
                    }
                    if (shape.Shape == Kind.Polygon && path.Count >= 3 &&
                        Vector2.Distance(HandleUtility.WorldToGUIPoint(path[0]), Event.current.mousePosition) < 10)
                    {
                        FinishPath(shape);
                        break;
                    }
                    if (path.Count == 0 || path[^1] != point) path.Add(point);
                    if (shape.Shape == Kind.Waterfall && path.Count == 2) FinishPath(shape);
                    break;
            }
        }

        void FinishPath(WaterShape shape)
        {
            bool lake = shape.Shape == Kind.Polygon;
            if (path.Count < (lake ? 3 : 2)) return;
            var points = path.ConvertAll(shape.transform.InverseTransformPoint).ToArray();
            if (lake)
            {
                for (int i = 0; i < points.Length; i++) points[i].y = 0;
                error = WaterFootprint.Polygon(points, new List<Vector3>(), new List<int>());
                if (error != null) return;
                if (firstHeight) WaterEditing.SetLevel(shape, path[0].y);
            }
            Undo.RecordObject(shape, "Draw water path");
            shape.Points = points;
            shape.Banks = System.Array.Empty<Vector2>();
            WaterEditing.Changed(shape);
            selected = points.Length - 1;
            SetMode(Mode.Edit);
        }

        static Vector2Int Cell(WaterShape shape, Vector3 point)
        {
            var local = shape.transform.InverseTransformPoint(point) / shape.CellSize;
            return new Vector2Int(Mathf.FloorToInt(local.x), Mathf.FloorToInt(local.z));
        }

        void Paint(WaterShape shape, Vector2Int cell, bool erase)
        {
            // Mouse drag events can be farther apart than the brush diameter.
            int steps = Mathf.Max(1, Mathf.CeilToInt(Vector2Int.Distance(previousCell, cell) / radius));
            if (steps > 65536 / (radius * radius))
            {
                error = "Слишком длинный мазок. Приблизьте вид Scene или увеличьте размер клетки.";
                ReleaseStroke();
                Repaint();
                return;
            }
            bool changed = false;
            for (int i = 1; i <= steps; i++)
            {
                var center = Vector2Int.RoundToInt(Vector2.Lerp(previousCell, cell, (float)i / steps));
                changed |= Stamp(stroke, center, radius, erase);
            }
            previousCell = cell;
            if (changed) CommitCells(shape, stroke);
        }

        internal static bool Stamp(HashSet<Vector2Int> cells, Vector2Int center, int radius, bool erase)
        {
            bool changed = false;
            for (int x = 1 - radius; x < radius; x++)
            for (int z = 1 - radius; z < radius; z++)
            {
                if (x * x + z * z > (radius - .5f) * (radius - .5f)) continue;
                var cell = new Vector2Int(center.x + x, center.y + z);
                changed |= erase ? cells.Remove(cell) : cells.Add(cell);
            }
            return changed;
        }

        static void CommitCells(WaterShape shape, HashSet<Vector2Int> cells)
        {
            shape.Cells = new Vector2Int[cells.Count];
            cells.CopyTo(shape.Cells);
            WaterEditing.Changed(shape);
        }

        void ReleaseStroke()
        {
            if (strokeControl == 0) return;
            if (GUIUtility.hotControl == strokeControl) GUIUtility.hotControl = 0;
            strokeControl = 0;
            stroke = null;
        }
    }
}
