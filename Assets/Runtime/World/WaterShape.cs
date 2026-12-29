using System.Collections.Generic;
using UnityEngine;

namespace FFOne.World
{
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class WaterShape : MonoBehaviour
    {
        public enum Kind { Surface, River, Waterfall, Foam, Splash, Polygon, Brush, Authored }

        public Kind Shape;
        [Min(.01f)] public float Width = 8;
        [Min(.01f)] public float Length = 12;
        [Range(1, 24)] public int Subdivisions = 6;
        [Min(0)] public float SprayHeight = .65f;
        public float FlowSpeed = 2;
        [Min(.01f)] public float RepeatLength = 6;
        public bool FollowRiver;
        public Vector3[] Points = { Vector3.zero, Vector3.forward * 10 };
        public Vector2[] Banks = System.Array.Empty<Vector2>();
        [Min(.01f)] public float CellSize = 1;
        public Vector2Int[] Cells = System.Array.Empty<Vector2Int>();
        public MeshCollider SurfaceCollider;
        [HideInInspector] public WaterShape LinkedSplash, LinkedFoam;
        public string GeometryError { get; private set; }
        internal bool SupportsLiquid => Shape is Kind.Surface or Kind.River or Kind.Polygon or Kind.Brush;

        Mesh mesh;
        MeshFilter filter;
        MeshCollider liquid;
        Vector3[] rightAtPoint;
#if UNITY_EDITOR
        [System.NonSerialized] volatile bool dirty;
        internal Mesh GeneratedMesh => mesh;

        void Reset()
        {
            TryGetComponent(out filter);
            TryGetComponent(out liquid);
            if ((filter && filter.sharedMesh && filter.sharedMesh != mesh) || (!filter && liquid))
            {
                Shape = Kind.Authored;
                SurfaceCollider = liquid;
                return;
            }
            if (!filter) filter = gameObject.AddComponent<MeshFilter>();
            if (!TryGetComponent<MeshRenderer>(out _)) gameObject.AddComponent<MeshRenderer>();
            Rebuild();
        }

        void OnValidate()
        {
            dirty = Shape != Kind.Authored;
        }

        void Update()
        {
            if (dirty)
                Rebuild();
        }
#endif

        void OnEnable()
        {
            Rebuild();
        }

        void OnDisable()
        {
            if (!mesh) return;
            if (filter && filter.sharedMesh == mesh)
                filter.sharedMesh = null;
            if (liquid && liquid.sharedMesh == mesh)
                liquid.sharedMesh = null;
            if (Application.IsPlaying(gameObject))
                Destroy(mesh);
            else
                DestroyImmediate(mesh);
            mesh = null;
        }

        public void Rebuild()
        {
            if (!isActiveAndEnabled) return;
#if UNITY_EDITOR
            dirty = false;
#endif
            GeometryError = null;
            // Authored assets keep their own mesh, including any independently refined collider.
            if (Shape == Kind.Authored) return;
            if (!filter && !TryGetComponent(out filter))
            {
                GeometryError = "Добавьте компонент MeshFilter для создания воды.";
                return;
            }
            if (!mesh)
            {
                if (filter.sharedMesh && (filter.sharedMesh.hideFlags & HideFlags.DontSave) == 0)
                {
                    GeometryError = "Для создания воды нужен пустой MeshFilter.";
                    return;
                }
                mesh = new Mesh { name = "Water " + Shape, hideFlags = HideFlags.HideAndDontSave };
            }
            if (!liquid) TryGetComponent(out liquid);
            if (liquid && liquid.sharedMesh == mesh)
                liquid.sharedMesh = null;
            filter.sharedMesh = mesh;
            var collision = SupportsLiquid ? liquid : null;
            BuildMesh(mesh, collision);
            if (collision && GeometryError == null)
                collision.sharedMesh = mesh;
        }

        // Cell validation can build the same geometry for inactive objects without
        // enabling their hierarchy or assigning a temporary mesh to scene components.
        internal void BuildMesh(Mesh output, MeshCollider collision)
        {
            GeometryError = null;
            // Drop old vertex channels when switching from a flowing river to another shape.
            output.Clear(keepVertexLayout: false);

            var vertices = new List<Vector3>();
            var uv = new List<Vector2>();
            var flow = new List<Vector2>();
            var river = Shape == Kind.River && FollowRiver ? new List<Vector4>() : null;
            var indices = new List<int>();
            if (Shape is Kind.Polygon or Kind.Brush)
            {
                GeometryError = Shape == Kind.Polygon
                    ? WaterFootprint.Polygon(Points, vertices, indices)
                    : WaterFootprint.Brush(Cells, CellSize, vertices, indices);
                if (GeometryError != null) return;
                foreach (var vertex in vertices)
                    uv.Add(new Vector2(vertex.x, vertex.z) / Mathf.Max(.01f, RepeatLength));
            }
            else
            {
                BuildStrip(vertices, uv, flow, river, indices);
                if (GeometryError != null) return;
            }
            if (vertices.Exists(v => !float.IsFinite(v.x) || !float.IsFinite(v.y) || !float.IsFinite(v.z)))
            {
                GeometryError = "Проверьте координаты точек, ширину и длину поверхности.";
                return;
            }
            if (collision)
            {
                CollisionTriangles.Refine(vertices, indices, addMidpointAttributes: (a, b) =>
                {
                    uv.Add((uv[a] + uv[b]) * .5f);
                    if (flow.Count > 0) flow.Add((flow[a] + flow[b]) * .5f);
                    river?.Add((river[a] + river[b]) * .5f);
                });
            }
            output.indexFormat = vertices.Count > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            output.SetVertices(vertices);
            output.SetUVs(0, uv);
            if (flow.Count > 0) output.SetUVs(1, flow);
            if (river != null) output.SetUVs(2, river);
            output.SetTriangles(indices, 0);
            output.RecalculateNormals();
            if (Shape == Kind.Splash && SprayHeight > 0)
            {
                var bounds = output.bounds;
                bounds.Expand(2 * SprayHeight);
                output.bounds = bounds;
            }
#if UNITY_EDITOR
            if (collision)
                UnityEditor.PhysicsEditorMeshExtensions.SetPreBakeCollisionMesh(output, collision.convex, true);
#endif
        }

        public Vector2 GetBanks(int index)
        {
            var banks = Banks != null && (uint)index < Banks.Length ? Banks[index] : default;
            if (banks.x <= 0) banks.x = Width / 2;
            if (banks.y <= 0) banks.y = Width / 2;
            return banks;
        }

        public Vector3 GetRight(int index) =>
            rightAtPoint != null && (uint)index < rightAtPoint.Length ? rightAtPoint[index] : Vector3.right;

        void BuildStrip(List<Vector3> vertices, List<Vector2> uv, List<Vector2> flow, List<Vector4> river, List<int> indices)
        {
            bool flat = Shape is Kind.Surface or Kind.Splash;
            if (!flat && (Points == null || Points.Length < 2))
            {
                GeometryError = "Для пути нужно хотя бы две точки.";
                return;
            }
            if (!flat)
            {
                for (int i = 1; i < Points.Length; i++)
                {
                    if (Points[i] != Points[i - 1]) continue;
                    GeometryError = "Соседние точки пути не должны совпадать.";
                    return;
                }
            }
            if (!flat && rightAtPoint?.Length != Points.Length)
                rightAtPoint = new Vector3[Points.Length];
            int steps = Mathf.Clamp(Subdivisions, 1, 24);
            int count = flat ? 1 : (Points.Length - 1) * steps;
            var right = Vector3.right;
            var previous = Vector3.zero;
            float repeat = Mathf.Max(.01f, RepeatLength);
            float distance = 0;
            for (int i = 0; i <= count; i++)
            {
                var center = flat ? Vector3.forward * ((i - .5f) * Length) : Sample(i, steps);
                if (i > 0)
                    distance += Vector3.Distance(previous, center);
                previous = center;
                var banks = new Vector2(Width / 2, Width / 2);
                if (!flat)
                {
                    var tangent = Sample(Mathf.Min(count, i + 1), steps) - Sample(Mathf.Max(0, i - 1), steps);
                    // A vertical drop keeps the bank direction of the incoming stream.
                    var axis = Vector3.Cross(Vector3.up, tangent);
                    if (axis.sqrMagnitude > .000001f)
                    {
                        if (i > 0 && Vector3.Dot(right, axis) < 0) axis = -axis;
                        right = axis.normalized;
                    }
                    int k = i / steps;
                    if (i % steps == 0) rightAtPoint[k] = right;
                    banks = Vector2.Lerp(GetBanks(k), GetBanks(k + 1), (float)(i % steps) / steps);
                }
                for (int side = 0; side < 2; side++)
                {
                    float offset = side == 0 ? -banks.x : banks.y;
                    vertices.Add(center + right * offset);
                    uv.Add(new Vector2(side, flat ? i : distance / repeat));
                    flow.Add(new Vector2(FlowSpeed / repeat, (float)i / count));
                    // Signed bank offset keeps the UV origin on the path when one bank moves.
                    river?.Add(new Vector4(offset, distance, 1 / repeat, FlowSpeed));
                }
                if (i == 0) continue;
                int a = i * 2 - 2;
                indices.Add(a); indices.Add(a + 2); indices.Add(a + 1);
                indices.Add(a + 1); indices.Add(a + 2); indices.Add(a + 3);
            }
            if (Shape == Kind.Splash && SprayHeight > 0)
                AddSpray(vertices, uv, flow, indices);
        }

        // A negative second flow coordinate marks a spray quad. The shader uses
        // its seed and peak height to animate the entire arc without per-frame mesh edits.
        void AddSpray(List<Vector3> vertices, List<Vector2> uv, List<Vector2> flow, List<int> indices)
        {
            int count = Mathf.Clamp(Mathf.CeilToInt(Width * 12), 12, 256);
            float speed = FlowSpeed / Mathf.Max(.01f, RepeatLength);
            for (int i = 0; i < count; i++)
            {
                int start = vertices.Count;
                float x = ((i + .5f) / count - .5f) * Width * .76f;
                float z = (Mathf.Repeat(i * .618034f, 1) - .5f) * Length * .105f;
                for (int corner = 0; corner < 4; corner++)
                {
                    vertices.Add(new Vector3(x, SprayHeight, z));
                    uv.Add(new Vector2(corner & 1, corner >> 1));
                    flow.Add(new Vector2(speed, -1 - i));
                }
                indices.Add(start);
                indices.Add(start + 2);
                indices.Add(start + 1);
                indices.Add(start + 1);
                indices.Add(start + 2);
                indices.Add(start + 3);
            }
        }

        Vector3 Sample(int i, int steps)
        {
            if (i % steps == 0) return Points[i / steps];
            int k = Mathf.Min(i / steps, Points.Length - 2);
            float t = (float)(i - k * steps) / steps;
            var a = Points[Mathf.Max(k - 1, 0)];
            var b = Points[k];
            var c = Points[k + 1];
            var d = Points[Mathf.Min(k + 2, Points.Length - 1)];
            if (Shape == Kind.Waterfall && Points.Length == 2 && b.y > c.y)
            {
                // Constant horizontal velocity and uniform acceleration under gravity.
                var p = Vector3.Lerp(b, c, t);
                p.y = Mathf.Lerp(b.y, c.y, t * t);
                return p;
            }
            return b + .5f * t * (c - a + t * (2 * a - 5 * b + 4 * c - d + t * (3 * (b - c) + d - a)));
        }
    }
}
