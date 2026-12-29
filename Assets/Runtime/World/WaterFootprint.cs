using System.Collections.Generic;
using UnityEngine;

namespace FFOne.World
{
    static class WaterFootprint
    {
        const string InvalidBoundary = "Задайте единый контур берега без самопересечений.";

        public static string Polygon(Vector3[] points, List<Vector3> vertices, List<int> indices)
        {
            if (points == null || points.Length < 3) return "Для контура нужно хотя бы три точки.";
            foreach (var point in points)
            {
                if (!float.IsFinite(point.x) || !float.IsFinite(point.z)) return InvalidBoundary;
                var vertex = new Vector3(point.x, 0, point.z);
                if (vertices.Count == 0 || vertex != vertices[^1]) vertices.Add(vertex);
            }
            if (vertices.Count > 1 && vertices[0] == vertices[^1])
                vertices.RemoveAt(vertices.Count - 1);
            if (vertices.Count < 3) return InvalidBoundary;

            double area = 0;
            for (int i = 0; i < vertices.Count; i++)
            {
                var a = vertices[i];
                var b = vertices[(i + 1) % vertices.Count];
                var c = vertices[(i + 2) % vertices.Count];
                if (Turn(a, b, c) == 0 && Vector3.Dot(b - a, c - b) <= 0) return InvalidBoundary;
                area += Turn(vertices[0], a, b);
                for (int j = i + 2; j < vertices.Count; j++)
                {
                    if (i == 0 && j == vertices.Count - 1) continue;
                    if (Crosses(a, b, vertices[j], vertices[(j + 1) % vertices.Count]))
                        return InvalidBoundary;
                }
            }
            if (area == 0) return InvalidBoundary;

            // Clockwise in XZ gives an upward front face for rendering and raycasts.
            var loop = new List<int>(vertices.Count);
            for (int i = 0; i < vertices.Count; i++)
                loop.Add(area < 0 ? i : vertices.Count - i - 1);
            while (loop.Count >= 3)
            {
                bool clipped = false;
                for (int i = 0; i < loop.Count; i++)
                {
                    int a = loop[(i + loop.Count - 1) % loop.Count];
                    int b = loop[i];
                    int c = loop[(i + 1) % loop.Count];
                    if (!IsEar(vertices, loop, a, b, c)) continue;
                    indices.Add(a);
                    indices.Add(b);
                    indices.Add(c);
                    loop.RemoveAt(i);
                    clipped = true;
                    break;
                }
                if (!clipped) return InvalidBoundary;
            }
            return null;
        }

        static double Turn(Vector3 a, Vector3 b, Vector3 c) =>
            ((double)b.x - a.x) * (c.z - (double)a.z) - ((double)b.z - a.z) * (c.x - (double)a.x);

        static bool Crosses(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            if (Mathf.Max(a.x, b.x) < Mathf.Min(c.x, d.x) || Mathf.Max(c.x, d.x) < Mathf.Min(a.x, b.x) ||
                Mathf.Max(a.z, b.z) < Mathf.Min(c.z, d.z) || Mathf.Max(c.z, d.z) < Mathf.Min(a.z, b.z))
                return false;
            return Turn(a, b, c) * Turn(a, b, d) <= 0 && Turn(c, d, a) * Turn(c, d, b) <= 0;
        }

        static bool IsEar(List<Vector3> vertices, List<int> loop, int a, int b, int c)
        {
            if (Turn(vertices[a], vertices[b], vertices[c]) >= 0) return false;
            foreach (int i in loop)
            {
                if (i == a || i == b || i == c) continue;
                var p = vertices[i];
                if (Turn(vertices[a], vertices[b], p) <= 0 &&
                    Turn(vertices[b], vertices[c], p) <= 0 &&
                    Turn(vertices[c], vertices[a], p) <= 0)
                    return false;
            }
            return true;
        }

        public static string Brush(Vector2Int[] cells, float size, List<Vector3> vertices, List<int> indices)
        {
            if (cells == null || cells.Length == 0) return "Нарисуйте воду кистью.";
            if (!float.IsFinite(size) || size <= 0) return "Размер клетки должен быть больше нуля.";
            var remaining = new HashSet<Vector2Int>(cells);
            foreach (var cell in remaining)
                if (cell.x is int.MaxValue or int.MinValue || cell.y is int.MaxValue or int.MinValue)
                    return "Клетка оказалась за пределами сетки.";
            var corners = new Dictionary<Vector2Int, int>();
            // Merge filled rectangles instead of tessellating every cell. Empty cells
            // remain actual holes in both the visual mesh and the supporting collider.
            foreach (var cell in cells)
            {
                if (!remaining.Contains(cell)) continue;
                int left = cell.x, right = cell.x + 1, near = cell.y, far = cell.y + 1;
                while (remaining.Contains(new Vector2Int(left - 1, cell.y))) left--;
                while (remaining.Contains(new Vector2Int(right, cell.y))) right++;
                while (FullRow(remaining, left, right, near - 1)) near--;
                while (FullRow(remaining, left, right, far)) far++;
                for (int z = near; z < far; z++)
                    for (int x = left; x < right; x++)
                        remaining.Remove(new Vector2Int(x, z));
                int a = Corner(left, near);
                int b = Corner(right, near);
                int c = Corner(left, far);
                int d = Corner(right, far);
                indices.Add(a);
                indices.Add(c);
                indices.Add(b);
                indices.Add(b);
                indices.Add(c);
                indices.Add(d);
            }
            return null;

            int Corner(int x, int z)
            {
                var key = new Vector2Int(x, z);
                if (corners.TryGetValue(key, out int index)) return index;
                index = vertices.Count;
                vertices.Add(new Vector3(x * size, 0, z * size));
                corners.Add(key, index);
                return index;
            }
        }

        static bool FullRow(HashSet<Vector2Int> cells, int left, int right, int z)
        {
            for (int x = left; x < right; x++)
                if (!cells.Contains(new Vector2Int(x, z))) return false;
            return true;
        }
    }
}
