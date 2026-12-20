using System.Collections.Generic;
using UnityEngine;

namespace FFOne.World
{
    [ExecuteAlways, DisallowMultipleComponent, RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public sealed class WaterShape : MonoBehaviour
    {
        public enum Kind { Surface, River, Waterfall, Foam, Splash }

        public Kind Shape;
        [Min(.01f)] public float Width = 8;
        [Min(.01f)] public float Length = 12;
        [Range(1, 24)] public int Subdivisions = 6;
        [Min(0)] public float SprayHeight = .65f;
        public float FlowSpeed = 2;
        [Min(.01f)] public float RepeatLength = 6;
        public Vector3[] Points = { Vector3.zero, Vector3.forward * 10 };

        Mesh mesh;
        MeshFilter filter;
#if UNITY_EDITOR
        [System.NonSerialized] volatile bool dirty;

        void OnValidate()
        {
            dirty = true;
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
            if (!filter) filter = GetComponent<MeshFilter>();
            if (!mesh)
            {
                if (filter.sharedMesh && (filter.sharedMesh.hideFlags & HideFlags.DontSave) == 0)
                {
                    Debug.LogError("WaterShape requires an empty MeshFilter.", this);
                    return;
                }
                mesh = new Mesh { name = "Water " + Shape, hideFlags = HideFlags.HideAndDontSave };
            }
            mesh.Clear();
            filter.sharedMesh = mesh;

            bool flat = Shape == Kind.Surface || Shape == Kind.Splash;
            if (!flat && (Points == null || Points.Length < 2)) return;
            int steps = Mathf.Clamp(Subdivisions, 1, 24);
            int count = flat ? 1 : (Points.Length - 1) * steps;
            var vertices = new List<Vector3>();
            var uv = new List<Vector2>();
            var flow = new List<Vector2>();
            var indices = new List<int>();
            var right = Vector3.right;
            var previous = Vector3.zero;
            float distance = 0;
            for (int i = 0; i <= count; i++)
            {
                var center = flat ? Vector3.forward * ((i - .5f) * Length) : Sample(i, steps);
                if (i > 0)
                    distance += Vector3.Distance(previous, center);
                previous = center;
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
                }
                for (int side = 0; side < 2; side++)
                {
                    vertices.Add(center + right * ((side - .5f) * Width));
                    uv.Add(new Vector2(side, flat ? i : distance / Mathf.Max(.01f, RepeatLength)));
                    flow.Add(new Vector2(FlowSpeed / Mathf.Max(.01f, RepeatLength), (float)i / count));
                }
                if (i == 0) continue;
                int a = i * 2 - 2;
                indices.Add(a); indices.Add(a + 2); indices.Add(a + 1);
                indices.Add(a + 1); indices.Add(a + 2); indices.Add(a + 3);
            }
            if (Shape == Kind.Splash && SprayHeight > 0)
                AddSpray(vertices, uv, flow, indices);
            mesh.indexFormat = vertices.Count > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uv);
            mesh.SetUVs(1, flow);
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateNormals();
            if (Shape == Kind.Splash && SprayHeight > 0)
            {
                var bounds = mesh.bounds;
                bounds.Expand(2 * SprayHeight);
                mesh.bounds = bounds;
            }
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
            int k = Mathf.Min(i / steps, Points.Length - 2);
            float t = (float)(i - k * steps) / steps;
            var a = Points[Mathf.Max(k - 1, 0)];
            var b = Points[k];
            var c = Points[k + 1];
            var d = Points[Mathf.Min(k + 2, Points.Length - 1)];
            return b + .5f * t * (c - a + t * (2 * a - 5 * b + 4 * c - d + t * (3 * (b - c) + d - a)));
        }
    }
}
