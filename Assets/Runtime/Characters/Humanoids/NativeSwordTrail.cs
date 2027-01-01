using System;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Tutorial;
using UnityEngine;
using UnityEngine.Rendering;

namespace FFOne.Content
{
    // SwordTrailController stores both edges in avatar space. A camera-facing
    // line would lose the blade's orientation as the wrist rotates.
    internal sealed class NativeSwordTrail : IDisposable
    {
        const int EdgeCount = 30;
        const string ShaderAddress = "World/Particle";
        const string TextureAddress = "map/shared/effects/textures/swordtail";
        readonly Vector3[] vertices = new Vector3[EdgeCount * 2];
        readonly Transform root;
        readonly Mesh mesh;
        readonly Material material;
        Transform top, bottom;

        internal static async Task PreloadAsync(CancellationToken token)
        {
            var shader = ContentAssets.GetAsync<Shader>(ShaderAddress, token);
            var texture = ContentAssets.GetAsync<Texture2D>(TextureAddress, token);
            await Task.WhenAll(shader, texture);
            token.ThrowIfCancellationRequested();
            Validate(shader.Result, texture.Result);
        }

        static void Validate(Shader shader, Texture2D texture)
        {
            if (!shader || !texture) throw new InvalidOperationException("Missing sword trail shader or texture.");
        }

        internal NativeSwordTrail(Transform parent)
        {
            var shader = ContentAssets.Load<Shader>(ShaderAddress);
            var texture = ContentAssets.Load<Texture2D>(TextureAddress);
            Validate(shader, texture);
            material = new Material(shader) { name = "Sword trail", mainTexture = texture };
            material.SetColor("_TintColor", new Color(1, .73f, .95f, 1));
            material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend", (float)BlendMode.One);
            root = new GameObject("Sword trail").transform;
            root.gameObject.layer = parent.gameObject.layer;
            root.SetParent(parent, false);
            mesh = new Mesh { name = "Sword trail" };
            mesh.MarkDynamic();
            root.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = root.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            var uv = new Vector2[vertices.Length];
            var colors = new Color[vertices.Length];
            var triangles = new int[(EdgeCount - 1) * 6];
            for (int i = 0; i < EdgeCount; i++)
            {
                int edge = i * 2;
                float u = (i + 1f) / EdgeCount;
                // SwordTrailMaterial's texture scale is (1, -1).
                uv[edge] = new Vector2(u, 0);
                uv[edge + 1] = new Vector2(u, -1);
                // SwordTrailController.Init fades each strip across the blade into a transparent base.
                colors[edge] = i == EdgeCount - 1 ? Color.white : Color.white * .5f;
                colors[edge + 1] = Color.clear;
                if (i == EdgeCount - 1) break;
                int start = i * 6;
                triangles[start] = edge;
                triangles[start + 1] = triangles[start + 4] = edge + 1;
                triangles[start + 2] = triangles[start + 3] = edge + 2;
                triangles[start + 5] = edge + 3;
            }
            mesh.vertices = vertices;
            mesh.uv = uv;
            mesh.colors = colors;
            mesh.triangles = triangles;
            Stop();
        }

        internal void Start(Transform tip, Transform basePoint)
        {
            top = tip;
            bottom = basePoint;
            Vector3 a = root.InverseTransformPoint(top.position);
            Vector3 b = root.InverseTransformPoint(bottom.position);
            for (int i = 0; i < vertices.Length; i += 2)
            {
                vertices[i] = a;
                vertices[i + 1] = b;
            }
            mesh.vertices = vertices;
            root.gameObject.SetActive(true);
        }

        internal void Stop()
        {
            top = bottom = null;
            if (root) root.gameObject.SetActive(false);
        }

        internal void Sample()
        {
            if (!top || !bottom || !top.gameObject.activeInHierarchy || !bottom.gameObject.activeInHierarchy)
            {
                Stop();
                return;
            }
            Vector3 a = root.InverseTransformPoint(top.position);
            Vector3 b = root.InverseTransformPoint(bottom.position);
            float bend = Vector3.Dot(a - vertices[^2], vertices[^2] - vertices[^4]);
            // The original inserts four curved samples, each advancing the
            // previous edge, and then the exact positions of the two sockets.
            for (float t = .2f; t < 1; t += .2f)
            {
                Vector3 span = vertices[^2] - vertices[^1];
                Vector3 ac = (vertices[^2] + a) * .5f - (1.5f - bend) * span;
                Vector3 bc = (vertices[^1] + b) * .5f - (2f - bend) * span;
                Push(ac + Vector3.Slerp(vertices[^2] - ac, a - ac, t),
                    bc + Vector3.Slerp(vertices[^1] - bc, b - bc, t));
            }
            Push(a, b);
            mesh.vertices = vertices;
            mesh.RecalculateBounds();
        }

        void Push(Vector3 a, Vector3 b)
        {
            Array.Copy(vertices, 2, vertices, 0, vertices.Length - 2);
            vertices[^2] = a;
            vertices[^1] = b;
        }

        public void Dispose()
        {
            Stop();
            if (root) TutorialEffectAssets.Release(root.gameObject);
            TutorialEffectAssets.Release(mesh);
            TutorialEffectAssets.Release(material);
        }
    }
}
