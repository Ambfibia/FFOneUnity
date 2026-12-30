using System;
using Unity.Collections;
using UnityEngine;

namespace FFOne.World
{
    internal static class GroundControl
    {
        static readonly int RoadEdges = Shader.PropertyToID("_RoadEdges");

        static bool IsRoad(TerrainLayer layer) => layer && (layer.name.StartsWith("TileRoad", StringComparison.Ordinal) ||
            layer.name.StartsWith("Tile_SDDE_02", StringComparison.Ordinal));

        static bool IsPaving(TerrainLayer layer) => layer && (layer.name.StartsWith("TileBlockStone", StringComparison.Ordinal) ||
            layer.name.StartsWith("SurfaceF_05", StringComparison.Ordinal));

        // The pavement mesh covers complete paint cells. Keep a common edge mask
        // for every four-layer pass, even when asphalt and paving are in different passes.
        internal static Texture2D Bind(Terrain terrain)
        {
            var data = terrain.terrainData;
            var layers = data.terrainLayers;
            if (!Array.Exists(layers, IsRoad) || !Array.Exists(layers, IsPaving)) return null;

            int width = data.alphamapWidth, height = data.alphamapHeight;
            var mask = new Texture2D(width, height, TextureFormat.R8, false, true)
            {
                name = "Road edges",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point
            };
            WriteRoadEdges(data, layers, mask.GetPixelData<byte>(0).AsSpan());
            mask.Apply(false, true);
            var properties = new MaterialPropertyBlock();
            terrain.GetSplatMaterialPropertyBlock(properties);
            properties.SetTexture(RoadEdges, mask);
            terrain.SetSplatMaterialPropertyBlock(properties);
            return mask;
        }

        internal static void WriteRoadEdges(TerrainData data, TerrainLayer[] layers, Span<byte> cells)
        {
            const byte road = 1, paving = 2;
            cells.Clear();
            // Use the strongest channel just like the sidewalk mesh. At intersections
            // there can be three or more materials with none above 50%.
            using var weights = new NativeArray<byte>(cells.Length, Allocator.Temp);
            var strongest = weights.AsSpan();
            for (int layer = 0; layer < layers.Length; layer++)
            {
                byte kind = IsRoad(layers[layer]) ? road : IsPaving(layers[layer]) ? paving : (byte)0;
                var paint = data.GetAlphamapTexture(layer / 4).GetPixelData<byte>(0).AsReadOnlySpan();
                for (int i = 0, channel = layer % 4; i < cells.Length; i++, channel += 4)
                {
                    if (paint[channel] <= strongest[i]) continue;
                    strongest[i] = paint[channel];
                    cells[i] = kind;
                }
            }

            int width = data.alphamapWidth;
            for (int i = 0; i < cells.Length; i++)
            {
                if (cells[i] != road) continue;
                int x = i % width;
                // Bilinear filtering also pulls in the diagonal neighbour at corners.
                int left = x > 0 ? -1 : 0, right = x + 1 < width ? 1 : 0;
                for (int row = i - width; row <= i + width; row += width)
                {
                    if ((uint)row >= cells.Length) continue;
                    if (cells.Slice(row + left, right - left + 1).IndexOf(paving) < 0) continue;
                    cells[i] = 255;
                    break;
                }
            }
            for (int i = 0; i < cells.Length; i++)
                if (cells[i] != 255) cells[i] = 0;
        }
    }
}
