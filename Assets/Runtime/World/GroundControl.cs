using System;
using Unity.Collections;
using UnityEngine;

namespace FFOne.World
{
    internal static class GroundControl
    {
        static readonly int RoadEdges = Shader.PropertyToID("_RoadEdges");
        internal const byte Paved = 255;
        internal const byte HardGround = 128;
        const byte EdgeBit = 64;

        // Height range B encodes depth in metres. Its offset marks paving in
        // every terrain pass without changing the material's smoothness.
        static bool IsPaving(TerrainLayer layer) => layer && layer.maskMapTexture && layer.maskMapRemapMin.z >= .5f;

        // Flat plaza tiles have no height map. Their unused height offset
        // marks a hard edge without enabling relief or random UV stamping.
        static bool IsHardSurface(TerrainLayer layer) => layer &&
            (layer.maskMapTexture || layer.maskMapRemapMin.z is > .125f and < .375f);

        internal struct PaintCell
        {
            // RGBA in GroundControl.hlsl. Unmasked excludes both asphalt and
            // paving. Ground excludes only paving. Natural excludes overlays.
            public byte Unmasked, Ground, Flags, Natural;
            public byte Surface => Flags == Paved ? Paved : (byte)(Flags & HardGround);
            public bool IsEdge => Flags != Paved && (Flags & EdgeBit) != 0;
        }

        // The pavement mesh covers complete paint cells. Keep a common edge mask
        // for every four-layer pass, even when asphalt and paving are in different passes.
        internal static Texture2D Bind(Terrain terrain)
        {
            var data = terrain.terrainData;
            var layers = data.terrainLayers;
            if (!Array.Exists(layers, IsHardSurface)) return null;

            int width = data.alphamapWidth, height = data.alphamapHeight;
            var mask = new Texture2D(width, height, TextureFormat.RGBA32, false, true)
            {
                name = "Road edges",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point
            };
            try
            {
                WriteRoadEdges(data, layers, mask.GetPixelData<PaintCell>(0).AsSpan());
                mask.Apply(false, true);
                var properties = new MaterialPropertyBlock();
                terrain.GetSplatMaterialPropertyBlock(properties);
                properties.SetTexture(RoadEdges, mask);
                terrain.SetSplatMaterialPropertyBlock(properties);
                return mask;
            }
            catch
            {
                UnityEngine.Rendering.CoreUtils.Destroy(mask);
                throw;
            }
        }

        internal static void WriteRoadEdges(TerrainData data, TerrainLayer[] layers, Span<PaintCell> cells)
        {
            cells.Clear();
            // At intersections there can be three or more materials with none above 50%.
            using var weights = new NativeArray<byte>(cells.Length, Allocator.Temp);
            var strongest = weights.AsSpan();
            for (int layer = 0; layer < layers.Length; layer++)
            {
                var material = layers[layer];
                bool paving = IsPaving(material);
                bool hard = IsHardSurface(material);
                bool natural = material && !hard && material.maskMapRemapMin.z >= .5f;
                byte surface = paving ? Paved : hard ? HardGround : (byte)0;
                var paint = data.GetAlphamapTexture(layer / 4).GetPixelData<byte>(0).AsReadOnlySpan();
                for (int i = 0, channel = layer % 4; i < cells.Length; i++, channel += 4)
                {
                    byte amount = paint[channel];
                    if (amount == 0) continue;
                    // Sum before Unity splits the layers into groups of four.
                    // Rounding the individual channels can give a total over 255.
                    ref var cell = ref cells[i];
                    if (!hard) cell.Unmasked = (byte)Math.Min(255, cell.Unmasked + amount);
                    if (!paving) cell.Ground = (byte)Math.Min(255, cell.Ground + amount);
                    if (natural) cell.Natural = (byte)Math.Min(255, cell.Natural + amount);
                    if (amount <= strongest[i]) continue;
                    strongest[i] = amount;
                    cell.Flags = surface;
                }
            }

            MarkNeighbours(cells, data.alphamapWidth);
        }

        static void MarkNeighbours(Span<PaintCell> cells, int width)
        {
            // A bilinear footprint can touch a mixed cell even one row past
            // the kerb. Include diagonal neighbours and open ends of roads.
            for (int i = 0; i < cells.Length; i++)
            {
                var source = cells[i];
                if (source.Unmasked == 255) continue;
                int x = i % width;
                int left = x > 0 ? -1 : 0, right = x + 1 < width ? 1 : 0;
                for (int row = i - width; row <= i + width; row += width)
                {
                    if ((uint)row >= cells.Length) continue;
                    for (int j = row + left; j <= row + right; j++)
                    {
                        ref var neighbour = ref cells[j];
                        if (neighbour.Surface == 0 || (neighbour.Surface == HardGround && source.Ground < 255))
                            neighbour.Flags |= EdgeBit;
                    }
                }
            }
        }
    }
}
