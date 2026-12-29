using System;
using System.Collections.Generic;
using FFOne.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace FFOne.Editor
{
    public static class WaterTerrainTools
    {
        const int FillLimit = 65536;

        readonly struct Tile
        {
            public readonly Terrain Terrain;
            public readonly TerrainData Data;
            public readonly Vector3 Origin;
            public readonly Vector3 Size;

            public Tile(Terrain terrain)
            {
                Terrain = terrain;
                Data = terrain.terrainData;
                Origin = terrain.GetPosition();
                Size = Data.size;
            }

            // Samples on a shared edge belong to one tile for filling, but both
            // heightmaps store that edge and must receive the cut when carving.
            public bool Submerged(Vector3 point)
            {
                var p = point - Origin;
                if (p.x < 0 || p.z < 0 || p.x >= Size.x || p.z >= Size.z) return false;
                float u = p.x / Size.x, v = p.z / Size.z;
                int n = Data.holesResolution;
                return !Data.IsHole(Mathf.Min(n - 1, (int)(u * n)), Mathf.Min(n - 1, (int)(v * n))) &&
                       Data.GetInterpolatedHeight(u, v) < p.y;
            }
        }

        static List<Tile> LoadedTiles(WaterShape shape)
        {
            var stage = StageUtility.GetStageHandle(shape.gameObject);
            var tiles = new List<Tile>();
            foreach (var terrain in Terrain.activeTerrains)
                if (terrain.terrainData && stage.Contains(terrain.gameObject))
                    tiles.Add(new Tile(terrain));
            return tiles;
        }

        static bool Fail(string message, out string error)
        {
            error = message;
            return false;
        }

        public static bool TryFill(WaterShape shape, Vector3 seedWorld, out Vector2Int[] cells, out string error)
        {
            cells = Array.Empty<Vector2Int>();
            if (!shape || shape.Shape != WaterShape.Kind.Brush || !(shape.CellSize > 0) || float.IsInfinity(shape.CellSize))
                return Fail("Выберите кисть воды и задайте положительный размер клетки.", out error);
            var matrix = shape.transform.localToWorldMatrix;
            if (Mathf.Abs(matrix.determinant) < 1e-8f || Mathf.Abs(matrix.m10) + Mathf.Abs(matrix.m12) > .0001f)
                return Fail("Перед заливкой выровняйте кисть по горизонтали и задайте ненулевой масштаб.", out error);

            var tiles = LoadedTiles(shape);
            float size = shape.CellSize;
            seedWorld.y = shape.transform.position.y;
            var seed = shape.transform.InverseTransformPoint(seedWorld);
            var first = new Vector2Int(Mathf.FloorToInt(seed.x / size), Mathf.FloorToInt(seed.z / size));
            var visited = new HashSet<Vector2Int>();
            var region = new List<Vector2Int>();
            void Visit(Vector2Int cell)
            {
                if (!visited.Add(cell)) return;
                var center = matrix.MultiplyPoint3x4(new Vector3((cell.x + .5f) * size, 0, (cell.y + .5f) * size));
                foreach (var tile in tiles)
                {
                    if (!tile.Submerged(center)) continue;
                    region.Add(cell);
                    return;
                }
            }

            Visit(first);
            if (region.Count == 0)
                return Fail("Укажите низину на открытом Terrain ниже уровня воды. Проверьте высоту кисти.", out error);
            for (int i = 0; i < region.Count; i++)
            {
                var cell = region[i];
                Visit(cell + Vector2Int.left);
                Visit(cell + Vector2Int.right);
                Visit(cell + Vector2Int.down);
                Visit(cell + Vector2Int.up);
                if (region.Count > FillLimit)
                    return Fail("Заливка превышает 65 536 клеток. Увеличьте размер клетки или понизьте уровень воды.", out error);
            }
            cells = region.ToArray();
            error = null;
            return true;
        }

        public static bool TryCarve(WaterShape shape, float depth, float bankBlend, out string error)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || !shape ||
                shape.Shape != WaterShape.Kind.River || !shape.isActiveAndEnabled ||
                !shape.gameObject.scene.isLoaded || EditorSceneManager.IsPreviewScene(shape.gameObject.scene) ||
                !shape.TryGetComponent<MeshFilter>(out var filter))
                return Fail("Выберите активную реку в открытой сцене.", out error);
            if (!(depth > 0) || !(bankBlend >= 0) || float.IsInfinity(depth) || float.IsInfinity(bankBlend))
                return Fail("Глубина должна быть больше нуля, а ширина сглаживания берегов не меньше нуля.", out error);

            shape.Rebuild();
            var mesh = filter.sharedMesh;
            if (!mesh || mesh.vertexCount < 3 || !string.IsNullOrEmpty(shape.GeometryError))
                return Fail("Закончите рисование реки перед вырезанием русла.", out error);
            var vertices = mesh.vertices;
            var triangles = mesh.triangles;
            var matrix = shape.transform.localToWorldMatrix;
            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = matrix.MultiplyPoint3x4(vertices[i]);

            var tiles = LoadedTiles(shape);
            var cuts = new List<(TerrainData data, RectInt area, float[,] heights)>();
            foreach (var tile in tiles)
            {
                var area = SampleArea(tile, vertices, bankBlend);
                if (area.width <= 0 || area.height <= 0) continue;
                var heights = Cut(tile, area, vertices, triangles, depth, bankBlend);
                if (heights == null) continue;
                if (tiles.Exists(other => other.Data == tile.Data && other.Terrain != tile.Terrain))
                    return Fail("Два открытых участка используют один TerrainData. Для вырезания нужны независимые данные.", out error);
                cuts.Add((tile.Data, area, heights));
            }
            if (cuts.Count == 0)
                return Fail("Под рекой нет точек Terrain для понижения. Проверьте положение, ширину и глубину реки.", out error);

            // Record the whole operation before the first SetHeights. One Undo
            // must restore both copies of a tile boundary, including the collider.
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            const string action = "Carve river bed";
            Undo.SetCurrentGroupName(action);
            try
            {
                foreach (var cut in cuts)
                {
                    Undo.RegisterCompleteObjectUndo(cut.data, action);
                    cut.data.SetHeights(cut.area.x, cut.area.y, cut.heights);
                    EditorUtility.SetDirty(cut.data);
                }
                Undo.CollapseUndoOperations(group);
            }
            catch
            {
                Undo.RevertAllDownToGroup(group);
                throw;
            }
            error = null;
            return true;
        }

        static RectInt SampleArea(Tile tile, Vector3[] vertices, float blend)
        {
            var bounds = new Bounds(vertices[0], Vector3.zero);
            foreach (var p in vertices) bounds.Encapsulate(p);
            bounds.Expand(2 * blend);
            var step = tile.Data.heightmapScale;
            var low = bounds.min - tile.Origin;
            var high = bounds.max - tile.Origin;
            int last = tile.Data.heightmapResolution - 1;
            int x = Mathf.Max(0, Mathf.CeilToInt(low.x / step.x));
            int z = Mathf.Max(0, Mathf.CeilToInt(low.z / step.z));
            int right = Mathf.Min(last, Mathf.FloorToInt(high.x / step.x));
            int top = Mathf.Min(last, Mathf.FloorToInt(high.z / step.z));
            return new RectInt(x, z, right - x + 1, top - z + 1);
        }

        static float[,] Cut(Tile tile, RectInt area, Vector3[] vertices, int[] triangles, float depth, float blend)
        {
            var original = tile.Data.GetHeights(area.x, area.y, area.width, area.height);
            var result = (float[,])original.Clone();
            var weights = new float[area.height, area.width];
            var step = tile.Data.heightmapScale;
            bool changed = false;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                var a = vertices[triangles[i]];
                var b = vertices[triangles[i + 1]];
                var c = vertices[triangles[i + 2]];
                var ab = b - a;
                var ac = c - a;
                float determinant = CrossXZ(ab, ac);
                if (Mathf.Abs(determinant) < 1e-7f) continue;
                var lo = Vector3.Min(a, Vector3.Min(b, c)) - tile.Origin;
                var hi = Vector3.Max(a, Vector3.Max(b, c)) - tile.Origin;
                int x0 = Mathf.Max(area.x, Mathf.CeilToInt((lo.x - blend) / step.x));
                int x1 = Mathf.Min(area.xMax - 1, Mathf.FloorToInt((hi.x + blend) / step.x));
                int z0 = Mathf.Max(area.y, Mathf.CeilToInt((lo.z - blend) / step.z));
                int z1 = Mathf.Min(area.yMax - 1, Mathf.FloorToInt((hi.z + blend) / step.z));
                for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    var p = tile.Origin + new Vector3(x * step.x, 0, z * step.z);
                    float u = CrossXZ(p - a, ac) / determinant;
                    float v = CrossXZ(ab, p - a) / determinant;
                    float level = a.y + ab.y * u + ac.y * v;
                    float weight = 1;
                    if (u < 0 || v < 0 || u + v > 1)
                    {
                        if (blend == 0) continue;
                        float nearest = blend * blend;
                        ProjectEdge(p, a, b, ref nearest, ref level);
                        ProjectEdge(p, b, c, ref nearest, ref level);
                        ProjectEdge(p, c, a, ref nearest, ref level);
                        weight = Mathf.SmoothStep(1, 0, Mathf.Sqrt(nearest) / blend);
                        if (weight <= 0) continue;
                    }

                    // Use the nearest triangle's surface and the original height
                    // so adjacent triangles cannot multiply the bank falloff.
                    int row = z - area.y, col = x - area.x;
                    if (weight < weights[row, col]) continue;
                    float target = Mathf.Clamp01((level - depth - tile.Origin.y) / tile.Size.y);
                    float old = original[row, col];
                    float next = Mathf.Lerp(old, Mathf.Min(old, target), weight);
                    if (weight == weights[row, col] && next >= result[row, col]) continue;
                    weights[row, col] = weight;
                    result[row, col] = next;
                    if (next < old) changed = true;
                }
            }
            return changed ? result : null;
        }

        static float CrossXZ(Vector3 a, Vector3 b) => a.x * b.z - a.z * b.x;

        static void ProjectEdge(Vector3 p, Vector3 a, Vector3 b, ref float nearest, ref float level)
        {
            var d = b - a;
            float length = d.x * d.x + d.z * d.z;
            if (length == 0) return;
            float t = Mathf.Clamp01(((p.x - a.x) * d.x + (p.z - a.z) * d.z) / length);
            var delta = a + t * d - p;
            float distance = delta.x * delta.x + delta.z * delta.z;
            if (distance >= nearest) return;
            nearest = distance;
            level = a.y + t * d.y;
        }

        public static bool TryTraceFall(WaterShape shape, float clearance, out Vector3[] points, out string error)
        {
            points = Array.Empty<Vector3>();
            if (!shape || shape.Shape != WaterShape.Kind.Waterfall || shape.Points == null ||
                shape.Points.Length < 2 || !shape.gameObject.scene.isLoaded || !(clearance >= 0) || float.IsInfinity(clearance))
                return Fail("Укажите начало и конец водопада и задайте отступ не меньше нуля.", out error);
            var tr = shape.transform;
            var lip = tr.TransformPoint(shape.Points[0]);
            var foot = tr.TransformPoint(shape.Points[^1]);
            float drop = lip.y - foot.y;
            if (drop <= .01f) return Fail("Начало водопада должно быть выше его основания.", out error);
            var forward = Vector3.ProjectOnPlane(foot - lip, Vector3.up);
            if (forward.sqrMagnitude < .0001f) forward = Vector3.ProjectOnPlane(tr.forward, Vector3.up);
            if (forward.sqrMagnitude < .0001f) forward = Vector3.forward;
            forward.Normalize();
            var right = Vector3.Cross(Vector3.up, forward);
            float widthScale = tr.InverseTransformVector(right).magnitude;
            if (!(widthScale > 0) || float.IsInfinity(widthScale))
                return Fail("Проверьте масштаб объекта водопада.", out error);
            right /= widthScale;
            var physics = shape.gameObject.scene.GetPhysicsScene();
            const int mask = Physics.DefaultRaycastLayers & ~(1 << SurfaceInfection.WaterLayer | 1 << SurfaceInfection.FusionMatterLayer);
            float reach = Mathf.Clamp(drop, 2, 24) + clearance;
            int steps = Mathf.Clamp(Mathf.CeilToInt(drop * 2), 8, 64);
            var path = new List<Vector3> { shape.Points[0] };
            Physics.SyncTransforms();
            // Cast towards the cliff at successive heights, checking both banks
            // as well as the centre. Project only obstructed sections outwards.
            for (int i = 1; i < steps; i++)
            {
                float fraction = i / (float)steps;
                float t = Mathf.Sqrt(fraction);
                var p = Vector3.Lerp(lip, foot, t);
                p.y = lip.y - fraction * drop;
                var banks = Vector2.Lerp(shape.GetBanks(0), shape.GetBanks(shape.Points.Length - 1), fraction);
                float offset = 0;
                for (int lane = -1; lane <= 1; lane++)
                {
                    float side = lane * (lane < 0 ? banks.x : banks.y);
                    var sample = p + right * side;
                    // Stop before any detached scenery in front of the fall.
                    float distance = physics.Raycast(sample, forward, out var obstacle, reach, mask, QueryTriggerInteraction.Ignore)
                        ? Mathf.Max(0, obstacle.distance - .01f) : reach;
                    var origin = sample + forward * distance;
                    if (physics.Raycast(origin, -forward, out var hit, distance + clearance, mask, QueryTriggerInteraction.Ignore))
                        offset = Mathf.Max(offset, distance - hit.distance + clearance);
                }
                path.Add(tr.InverseTransformPoint(p + forward * offset));
            }
            path.Add(shape.Points[^1]);
            points = path.ToArray();
            error = null;
            return true;
        }
    }
}
