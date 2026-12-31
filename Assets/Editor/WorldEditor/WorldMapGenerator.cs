using System;
using System.IO;
using System.Linq;
using FFOne.Tutorial;
using FFOne.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FFOne.Editor
{
    public static partial class WorldMapGenerator
    {
        internal const string Output = "Assets/UI/Artwork/en/world-map/maps/tech_square_flooded.png";
        const string Menu = "FFOne/World/Пересобрать карту затопленного Сквера";
        const int Size = WorldTileReference.Size;
        // Both the 2048 px world atlas and the 512 px disk tiles use 4 metres per texel.
        const int Samples = 4;
        internal const int Pixels = Size / Samples;

        [MenuItem(Menu, true)]
        static bool CanRebuild() => !EditorApplication.isPlayingOrWillChangePlaymode;

        [MenuItem(Menu)]
        public static void RebuildTechSquare()
        {
            RebuildTile(WorldTileReference.IdAt(TutorialScenery.SquareX, TutorialScenery.SquareZ));
        }

        static void Publish(string path, byte[] png)
        {
            if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(png)) return;
            File.WriteAllBytes(path, png);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.textureType = TextureImporterType.Default;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.mipmapEnabled = false;
            importer.filterMode = FilterMode.Bilinear;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.alphaIsTransparency = true;
            importer.SaveAndReimport();
        }

        internal static byte[] RenderFloodedTile(Scene scene, WorldTileReference cell)
        {
            // Orthographic +X right, +Z up. Use the actual water surface and the
            // highest visible triangle, independent of fog, lighting and camera LOD.
            var water = new float[Size * Size];
            var roofs = new float[water.Length];
            Array.Fill(water, float.NegativeInfinity);
            Array.Fill(roofs, float.NegativeInfinity);
            var origin = new Vector3(cell.Minimum.x, 0, cell.Minimum.z);
            foreach (var liquid in scene.GetComponentsInChildren<MeshCollider>())
            {
                if (!liquid.enabled || liquid.gameObject.layer is not
                    (SurfaceInfection.FusionMatterLayer or SurfaceInfection.WaterLayer)) continue;
                using var source = new EnvironmentCellBinding.CollisionSource(liquid, scene.name);
                Project(source.Mesh, liquid.transform, origin, water);
            }
            if (!water.Any(float.IsFinite)) throw new InvalidDataException("No water in " + cell.Id);
            foreach (var group in scene.GetComponentsInChildren<WorldObjectRange>())
            foreach (var renderer in group.GetComponentsInChildren<MeshRenderer>())
            {
                if (!renderer.enabled || renderer.gameObject.layer is
                    SurfaceInfection.FusionMatterLayer or SurfaceInfection.WaterLayer) continue;
                if (renderer.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh)
                    Project(filter.sharedMesh, filter.transform, origin, roofs);
            }
            for (int i = 0; i < roofs.Length; i++)
                roofs[i] = float.IsFinite(water[i]) ? Mathf.Max(0, roofs[i] - water[i]) : 0;
            return Encode(roofs);
        }

        // One sample per square metre. Rasterize both windings so mirrored prefabs
        // and the underside of a listing ship project to the same solid silhouette.
        internal static void Project(Mesh mesh, Transform placement, Vector3 origin, float[] heights)
        {
            var vertices = mesh.vertices;
            var matrix = placement.localToWorldMatrix;
            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = matrix.MultiplyPoint3x4(vertices[i]) - origin;
            var indices = mesh.triangles;
            for (int i = 0; i < indices.Length; i += 3)
            {
                var a = vertices[indices[i]];
                var b = vertices[indices[i + 1]];
                var c = vertices[indices[i + 2]];
                var min = Vector3.Min(a, Vector3.Min(b, c));
                var max = Vector3.Max(a, Vector3.Max(b, c));
                var u = b - a;
                var v = c - a;
                float area = u.x * v.z - u.z * v.x;
                if (Mathf.Abs(area) < .00001f) continue;
                int left = Mathf.Max(0, Mathf.FloorToInt(min.x)), right = Mathf.Min(Size, Mathf.CeilToInt(max.x));
                int bottom = Mathf.Max(0, Mathf.FloorToInt(min.z)), top = Mathf.Min(Size, Mathf.CeilToInt(max.z));
                for (int z = bottom; z < top; z++)
                for (int x = left; x < right; x++)
                {
                    float dx = x + .5f - a.x, dz = z + .5f - a.z;
                    float s = (dx * v.z - dz * v.x) / area;
                    float t = (dz * u.x - dx * u.z) / area;
                    if (s < 0 || t < 0 || s + t > 1) continue;
                    int index = z * Size + x;
                    heights[index] = Mathf.Max(heights[index], a.y + s * u.y + t * v.y);
                }
            }
        }

        static byte[] Encode(float[] heights)
        {
            // Lower half for local views, upper half for the muted region overview.
            var pixels = new Color32[Pixels * Pixels * 2];
            for (int row = 0; row < Pixels; row++)
            for (int col = 0; col < Pixels; col++)
            {
                int count = 0, edge = 0;
                float height = 0;
                for (int z = row * Samples; z < (row + 1) * Samples; z++)
                for (int x = col * Samples; x < (col + 1) * Samples; x++)
                {
                    float sample = heights[z * Size + x];
                    if (sample <= 0) continue;
                    height += sample;
                    count++;
                    if (Sea(x - 3, z) || Sea(x + 3, z) || Sea(x, z - 3) || Sea(x, z + 3)) edge++;
                }
                if (count == 0) continue;
                float coverage = count / (float)(Samples * Samples);
                float rim = edge / (float)count;
                float light = Mathf.InverseLerp(0, 40, height / count);
                int index = row * Pixels + col;
                Color32 roof = Color32.Lerp(new Color32(44, 99, 94, 255), new Color32(74, 124, 115, 255), light);
                Color32 detail = Color32.Lerp(roof, new Color32(33, 203, 198, 255), rim);
                detail.a = (byte)Mathf.RoundToInt(coverage * 235);
                pixels[index] = detail;
                Color32 overview = Color32.Lerp(new Color32(58, 89, 68, 255), new Color32(81, 132, 105, 255),
                    light * .6f + rim * .4f);
                overview.a = (byte)Mathf.RoundToInt(coverage * 225);
                pixels[index + Pixels * Pixels] = overview;
            }
            var texture = new Texture2D(Pixels, Pixels * 2, TextureFormat.RGBA32, false);
            try
            {
                texture.SetPixels32(pixels);
                return texture.EncodeToPNG();
            }
            finally { UnityEngine.Object.DestroyImmediate(texture); }

            bool Sea(int x, int z) => (uint)x < Size && (uint)z < Size && heights[z * Size + x] <= 0;
        }
    }
}
