using System;
using System.Collections.Generic;
using FFOne.World;
using FFOne.Tutorial;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FFOne.Editor
{
    internal static class WorldMapTileRenderer
    {
        const int Size = WorldTileReference.Size;
        const int Samples = 4;
        const int Pixels = Size / Samples;

        enum Surface : byte
        {
            Soil, Grass, Sand, Rock, City, Trail, Road, Pavement, Water, FusionMatter, Roof, Interior
        }

        internal static (Color32[] detail, Color32[] overview) Render(Scene scene, WorldTileReference cell, WorldMapPalette palette = null)
        {
            var terrain = scene.RequireTerrain(out _);
            var origin = new Vector3(cell.Minimum.x, 0, cell.Minimum.z);
            var water = EmptyProjection();
            var fusion = EmptyProjection();
            var roads = EmptyProjection();
            var roofs = EmptyProjection();
            foreach (var liquid in scene.GetComponentsInChildren<MeshCollider>())
            {
                int layer = liquid.gameObject.layer;
                if (!liquid.enabled || layer is not (SurfaceInfection.FusionMatterLayer or SurfaceInfection.WaterLayer)) continue;
                using var source = new EnvironmentCellBinding.CollisionSource(liquid, scene.name);
                WorldMapGenerator.Project(source.Mesh, liquid.transform, origin,
                    layer == SurfaceInfection.FusionMatterLayer ? fusion : water);
            }
            bool tutorial = WorldTileReference.IsTutorialOnly(cell.X, cell.Z);
            // The centre scene owns the northern apartments and some towers crossing
            // the two side seams. Project their overhangs into the adjoining water.
            bool north = tutorial && cell.X == 1 && cell.Z == 0;
            var interiors = north ? null : ProjectScenery(scene, origin, roads, roofs);
            if (north || tutorial && cell.Z == 1 && cell.X != 1)
                EnvironmentCellBinding.Read("map_01_01", owner => ProjectScenery(owner, origin, roads, roofs));
            // Buildings above the floodline can cross into the sea east of the
            // square and into the channel along the south shore of Genius Grove.
            if (cell.X == TutorialScenery.SquareX + 1 && cell.Z == TutorialScenery.SquareZ ||
                cell.X == TutorialScenery.SquareX && cell.Z == TutorialScenery.SquareZ + 1)
            {
                var square = WorldTileReference.IdAt(TutorialScenery.SquareX, TutorialScenery.SquareZ);
                EnvironmentCellBinding.Read(square, owner => ProjectScenery(owner, origin, roads, roofs));
            }
            bool emptySea = cell.X == 0 && cell.Z == 0;

            var data = terrain.terrainData;
            var paint = TerrainPaint(data);
            int width = data.alphamapWidth, height = data.alphamapHeight;
            int resolution = data.heightmapResolution;
            var samples = data.GetHeights(0, 0, resolution, resolution);
            float scale = data.size.y, bottom = terrain.GetPosition().y;
            var surface = new Surface[Size * Size];
            // Reuse the projection buffers for terrain elevation and feature height.
            var elevation = water;
            var featureHeight = roofs;
            for (int z = 0; z < Size; z++)
            for (int x = 0; x < Size; x++)
            {
                int i = z * Size + x;
                // The blank corner of the original map contains only a default plane.
                if (emptySea)
                {
                    surface[i] = Surface.FusionMatter;
                    featureHeight[i] = 30;
                    elevation[i] = -150;
                    continue;
                }
                int u = x * (resolution - 1) / Size, v = z * (resolution - 1) / Size;
                float ground = bottom + scale * .25f *
                    (samples[v, u] + samples[v + 1, u] + samples[v, u + 1] + samples[v + 1, u + 1]);
                var kind = paint[(z * height / Size) * width + x * width / Size];
                float level = Mathf.Max(ground, Mathf.Max(water[i], fusion[i]));
                if (level > ground) kind = fusion[i] > water[i] ? Surface.FusionMatter : Surface.Water;
                if (roads[i] >= level - .3f)
                {
                    kind = Surface.Pavement;
                    level = roads[i];
                }
                float rise = roofs[i] - level;
                if (rise > 1.25f) kind = Surface.Roof;
                surface[i] = kind;
                elevation[i] = ground;
                featureHeight[i] = kind == Surface.Roof ? rise : level - ground;
            }
            if (tutorial && interiors != null) HideInteriors(surface, featureHeight, interiors);
            return Shade(surface, elevation, featureHeight, origin, tutorial, palette ?? new WorldMapPalette(WorldMapPalette.Area(cell)));
        }

        // Lairs cut holes through the sea. Trace the connected floor and walls
        // out to the waterline, leaving other islands and visible rooftops intact.
        static void HideInteriors(Surface[] surface, float[] height, bool[] interiors)
        {
            var pending = new Stack<int>();
            for (int i = 0; i < surface.Length; i++)
                if (interiors[i]) Visit(i);
            while (pending.TryPop(out int i))
            {
                if (i % Size > 0) Visit(i - 1);
                if (i % Size < Size - 1) Visit(i + 1);
                if (i >= Size) Visit(i - Size);
                if (i < surface.Length - Size) Visit(i + Size);
            }

            void Visit(int index)
            {
                if (surface[index] == Surface.Roof || Liquid(surface[index])) return;
                surface[index] = Surface.FusionMatter;
                height[index] = 30;
                pending.Push(index);
                // The artificial shoreline also has a narrow band of shallow liquid.
                // Remove its highlight without crossing the channel to a real island.
                int column = index % Size;
                if (column > 0) ClearShoal(index, -1, column);
                if (column < Size - 1) ClearShoal(index, 1, Size - 1 - column);
                ClearShoal(index, -Size, index / Size);
                ClearShoal(index, Size, Size - 1 - index / Size);
            }

            void ClearShoal(int start, int step, int available)
            {
                if (available == 0 || surface[start + step] != Surface.FusionMatter) return;
                for (int n = 1; n <= Mathf.Min(available, 24); n++)
                {
                    int i = start + step * n;
                    if (surface[i] != Surface.FusionMatter) break;
                    height[i] = 30;
                }
            }
        }

        static float[] EmptyProjection()
        {
            var heights = new float[Size * Size];
            Array.Fill(heights, float.NegativeInfinity);
            return heights;
        }

        static bool[] ProjectScenery(Scene scene, Vector3 origin, float[] roads, float[] roofs)
        {
            bool[] interiors = null;
            // Many instances share one imported mesh. Classify that asset once, without
            // depending on the placement's display name, model orientation or material.
            var kinds = new Dictionary<Mesh, Surface>();
            foreach (var renderer in scene.GetComponentsInChildren<MeshRenderer>())
            {
                if (!renderer.enabled || !renderer.TryGetComponent<MeshFilter>(out var filter) || !filter.sharedMesh) continue;
                var mesh = filter.sharedMesh;
                if (!kinds.TryGetValue(mesh, out var kind))
                {
                    string path = AssetDatabase.GetAssetPath(mesh);
                    kind = Surface.Soil;
                    if ((path.Length == 0 && mesh.name == "Sidewalk") ||
                        path.StartsWith("Assets/Environment/Infrastructure/Roads/", StringComparison.Ordinal) ||
                        path.StartsWith("Assets/Environment/Infrastructure/Bridges/", StringComparison.Ordinal))
                        kind = Surface.Pavement;
                    // Black dungeon ceilings hide interiors from the player camera.
                    // They are not buildings on the surface map.
                    else if (path.StartsWith("Assets/Environment/Structures/Roofs/DungeonRoofBlack/", StringComparison.Ordinal))
                        kind = Surface.Interior;
                    else if (path.StartsWith("Assets/Environment/Buildings/", StringComparison.Ordinal) ||
                        path.StartsWith("Assets/Environment/Structures/Roofs/", StringComparison.Ordinal) ||
                        path.StartsWith("Assets/Environment/Structures/BuildingParts/", StringComparison.Ordinal) ||
                        path.StartsWith("Assets/Environment/Vehicles/Spacecraft/", StringComparison.Ordinal))
                        kind = Surface.Roof;
                    kinds.Add(mesh, kind);
                }
                if (kind == Surface.Soil) continue;
                var extent = renderer.bounds;
                if (extent.max.x < origin.x || extent.max.z < origin.z ||
                    extent.min.x >= origin.x + Size || extent.min.z >= origin.z + Size) continue;
                if (kind == Surface.Interior)
                {
                    // Seed the fill under the actual room, never on a neighbouring island.
                    interiors ??= new bool[Size * Size];
                    var bounds = renderer.bounds;
                    var min = Vector3Int.FloorToInt(bounds.min - origin);
                    var max = Vector3Int.CeilToInt(bounds.max - origin);
                    for (int z = Mathf.Max(0, min.z); z < Mathf.Min(Size, max.z); z++)
                    for (int x = Mathf.Max(0, min.x); x < Mathf.Min(Size, max.x); x++)
                        interiors[z * Size + x] = true;
                    continue;
                }
                var span = renderer.bounds.size;
                if (kind == Surface.Roof && (span.x * span.z < 12 || span.x > Size / 2 || span.z > Size / 2)) continue;
                WorldMapGenerator.Project(mesh, filter.transform, origin, kind == Surface.Roof ? roofs : roads);
            }
            return interiors;
        }

        static Surface[] TerrainPaint(TerrainData data)
        {
            // Road shoulders often blend several paints. Preserve continuous routes
            // even where no individual asphalt or paving channel wins the texel.
            // Read the original RGBA bytes instead of allocating a float volume for every layer.
            var layers = data.terrainLayers;
            var paint = new Surface[data.alphamapWidth * data.alphamapHeight];
            var weights = new byte[paint.Length];
            var road = new byte[paint.Length];
            for (int layer = 0; layer < layers.Length; layer++)
            {
                var kind = Ground(layers[layer]);
                var pixels = data.GetAlphamapTexture(layer / 4).GetPixelData<byte>(0).AsReadOnlySpan();
                for (int i = 0, channel = layer % 4; i < paint.Length; i++, channel += 4)
                {
                    byte amount = pixels[channel];
                    if (kind is Surface.Pavement or Surface.Road)
                        road[i] = (byte)Math.Min(255, road[i] + amount);
                    if (amount <= weights[i]) continue;
                    paint[i] = kind;
                    weights[i] = amount;
                }
            }
            for (int i = 0; i < paint.Length; i++)
                if (road[i] >= 80 && paint[i] != Surface.Pavement) paint[i] = Surface.Road;
            return paint;
        }

        static Surface Ground(TerrainLayer layer)
        {
            if (!layer) return Surface.Soil;
            if (layer.maskMapTexture && layer.maskMapRemapMin.z >= .5f) return Surface.Pavement;
            // The same albedo is reused by layers with different tiling and by
            // numbered local TerrainLayers. Classify once by the shared material family.
            string name = layer.diffuseTexture ? layer.diffuseTexture.name : layer.name;
            bool Starts(string prefix) => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
            if (Starts("TileRoad")) return Surface.Road;
            if (Starts("TileBlockStone")) return Surface.Pavement;
            if (Starts("PoisonTile")) return Surface.FusionMatter;
            if (Starts("BeachTile")) return Surface.Sand;
            if (Starts("TileGround") || Starts("TileSoil") || Starts("GroundTile") ||
                Starts("Tile_Wilds_03") || Starts("Naturetile_Wilds_07")) return Surface.Trail;
            if (name.Contains("Downtown") || Starts("TileDt") || Starts("Surface") ||
                Starts("IndumSurface") || Starts("Tile_SBPG") || Starts("Tile_SDDE")) return Surface.City;
            if (name.Contains("Grass") || Starts("Ttop") || Starts("ArboretumTile") || Starts("Land_Wilds_C") ||
                Starts("Tile_Wilds_14") || Starts("Tile_07") || Starts("Tile_08") || Starts("Swamp") ||
                Starts("Tfnaturetile") || Starts("Naturetile_Wilds_01") || Starts("Naturetile_Wilds_04") ||
                Starts("Naturetile_Wilds_05") || Starts("Naturetile_Wilds_17")) return Surface.Grass;
            if (name.Contains("Rock") || name.Contains("Stone") || Starts("Darkland") || Starts("Tile_DL") ||
                Starts("Tile_09") || Starts("Tile_10") || Starts("Ruins") || Starts("WlddcTile")) return Surface.Rock;
            return Surface.Soil;
        }

        static (Color32[], Color32[]) Shade(Surface[] surface, float[] ground, float[] rise, Vector3 origin,
            bool tutorial, WorldMapPalette palette)
        {
            var detail = new Color32[Pixels * Pixels];
            var overview = new Color32[detail.Length];
            for (int row = 0; row < Pixels; row++)
            for (int col = 0; col < Pixels; col++)
            {
                int left = col * Samples, lower = row * Samples;
                float wx = origin.x + left, wz = origin.z + lower;
                // World-space sampling keeps the colour variation continuous at cell seams.
                float mottling = Mathf.PerlinNoise(wx / 32, wz / 32) + .4f * Mathf.PerlinNoise(wx / 10, wz / 10) - .7f;
                float current = Mathf.PerlinNoise(wx / 154, wz / 154);
                int centre = (lower + 2) * Size + left + 2;
                float slope = ground[centre - 2] - ground[centre + 1] + ground[centre + Size] - ground[centre - 2 * Size];
                float shade = Mathf.Clamp01(.5f + mottling * .58f + Mathf.Clamp(slope * .045f, -.3f, .3f)
                    + Mathf.Clamp((ground[centre] + 58) * .002f, -.2f, .2f));
                int sourceX = (int)wx / Samples, sourceZ = (int)wz / Samples;
                palette.Paper(sourceX, sourceZ, out var paper, out var faded, out var groundInk);
                bool buildingInk = WorldMapPalette.Building(paper);
                bool roadInk = WorldMapPalette.Road(paper);
                bool oldSea = WorldMapPalette.Sea(groundInk);
                int worldX = sourceX, worldZ = sourceZ;
                if (tutorial)
                {
                    var p = TutorialScenery.TransformPoint(new Vector3(wx + Samples, 0, wz + Samples));
                    worldX = Mathf.RoundToInt(p.x / Samples);
                    worldZ = Mathf.RoundToInt(p.z / Samples);
                }

                bool future = palette.Zone == WorldMapPalette.Region.Future;
                bool dark = palette.Zone == WorldMapPalette.Region.Dark;
                var sea = future ? palette.Water(worldX, worldZ) : default;
                bool seaInk = WorldMapPalette.Sea(sea);
                // Current terrain sets the coast. Read its colours from the old paper,
                // using local ink for newly exposed land and flooded foundations.
                bool river = WorldMapPalette.River(groundInk);
                if (future && oldSea || river)
                    groundInk = future ? new Color32(118, 97, 66, 255) : new Color32(37, 49, 67, 255);
                var roofBase = future && seaInk && (oldSea || sourceZ < Pixels && !tutorial) ? sea : groundInk;
                int red = 0, green = 0, blue = 0, mutedRed = 0, mutedGreen = 0, mutedBlue = 0;
                for (int z = lower; z < lower + Samples; z++)
                for (int x = left; x < left + Samples; x++)
                {
                    int i = z * Size + x;
                    var kind = surface[i];
                    int pen = kind is Surface.Road or Surface.Pavement ? 2 : 3;
                    bool edge = x >= pen && surface[i - pen] != kind || x < Size - pen && surface[i + pen] != kind ||
                        z >= pen && surface[i - pen * Size] != kind || z < Size - pen && surface[i + pen * Size] != kind;
                    Color32 tint, muted;
                    switch (kind)
                    {
                        case Surface.Water:
                        case Surface.FusionMatter:
                            if (future && kind == Surface.FusionMatter)
                            {
                                // Only the shore gets a light fringe. Do not ring every
                                // drowned roof with the much brighter coastal contour.
                                var deep = seaInk ? sea : new Color32(76, 115, 39, 255);
                                float shallow = Mathf.Clamp01(1 - rise[i] / 28);
                                tint = muted = Color32.Lerp(deep, new Color32(130, 185, 71, 255), shallow * .94f);
                                // Only inland pools share their tint with the surrounding
                                // ground. The displaced island has different shores.
                                if (!tutorial && !oldSea && !buildingInk && !roadInk && !river && sourceZ >= Pixels)
                                    tint = muted = Color32.Lerp(tint, groundInk, .55f);
                            }
                            else
                            {
                                var water = kind == Surface.Water
                                    ? Color32.Lerp(new Color32(0, 10, 25, 255), new Color32(8, 33, 75, 255), current)
                                    : Color32.Lerp(new Color32(22, 56, 13, 255), new Color32(54, 95, 31, 255), current);
                                if (oldSea || river) water = paper;
                                else if (dark) water = Color32.Lerp(groundInk, water, .12f);
                                tint = muted = water;
                            }
                            break;
                        case Surface.Roof:
                            float light = Mathf.Clamp01(rise[i] / 45);
                            var fill = Color32.Lerp(new Color32(37, 82, 86, 255), new Color32(60, 109, 107, 255), light);
                            if (!future) fill = Color32.Lerp(roofBase, fill, dark ? .26f : .45f);
                            tint = edge ? new Color32(33, 192, 195, 255) : fill;
                            muted = Color32.Lerp(roofBase, tint, future ? .28f : .52f);
                            break;
                        case Surface.Pavement:
                        case Surface.Road:
                            var chalk = future ? new Color32(199, 183, 166, 255) : new Color32(184, 189, 202, 255);
                            tint = edge ? Color32.Lerp(groundInk, chalk, dark ? .18f : .52f) : groundInk;
                            muted = Color32.Lerp(groundInk, tint, future ? .32f : .78f);
                            break;
                        default:
                            if (future && oldSea && edge && (x >= 3 && Liquid(surface[i - 3]) || x < Size - 3 && Liquid(surface[i + 3]) ||
                                z >= 3 && Liquid(surface[i - 3 * Size]) || z < Size - 3 && Liquid(surface[i + 3 * Size])))
                            {
                                tint = muted = new Color32(52, 45, 28, 255);
                                break;
                            }
                            var relief = kind switch
                            {
                                Surface.Grass => Color32.Lerp(new Color32(65, 66, 36, 255), new Color32(157, 147, 81, 255), shade),
                                Surface.Sand => Color32.Lerp(new Color32(136, 109, 71, 255), new Color32(219, 194, 146, 255), shade),
                                Surface.City => Color32.Lerp(new Color32(29, 42, 60, 255), new Color32(73, 92, 113, 255), shade),
                                Surface.Rock => Color32.Lerp(new Color32(40, 35, 33, 255), new Color32(96, 93, 79, 255), shade),
                                Surface.Trail => Color32.Lerp(new Color32(124, 81, 32, 255), new Color32(183, 132, 61, 255), shade),
                                _ => Color32.Lerp(new Color32(74, 53, 30, 255), new Color32(149, 126, 74, 255), shade)
                            };
                            // Keep the cartographer's route lines and district colours
                            // while using the terrain paint and slope for the relief.
                            tint = muted = Color32.Lerp(groundInk, relief, dark ? .05f : .15f);
                            break;
                    }
                    red += tint.r; green += tint.g; blue += tint.b;
                    mutedRed += muted.r; mutedGreen += muted.g; mutedBlue += muted.b;
                }
                int index = row * Pixels + col;
                detail[index] = Average(red, green, blue);
                overview[index] = Average(mutedRed, mutedGreen, mutedBlue);
                // Reuse a fine painted stroke only where its feature is still
                // present. The original roads and roof outlines are one pixel wide.
                if ((buildingInk || roadInk) && HasFeature(surface, left, lower, buildingInk))
                {
                    detail[index] = Color32.Lerp(detail[index], paper, .91f);
                    overview[index] = Color32.Lerp(overview[index], faded, .91f);
                }
                if (tutorial && (worldX % Pixels == 0 || worldZ % Pixels == 0))
                {
                    detail[index] = WorldMapGenerator.Lighten(detail[index]);
                    overview[index] = WorldMapGenerator.Lighten(overview[index]);
                }
            }
            return (detail, overview);
        }

        static bool HasFeature(Surface[] surface, int left, int lower, bool building)
        {
            // Allow one texel around the surveyed position for the width of the pen.
            int right = Mathf.Min(Size, left + 2 * Samples);
            int top = Mathf.Min(Size, lower + 2 * Samples);
            for (int z = Mathf.Max(0, lower - Samples); z < top; z++)
            for (int x = Mathf.Max(0, left - Samples); x < right; x++)
            {
                var kind = surface[z * Size + x];
                if (building ? kind == Surface.Roof : kind is Surface.Road or Surface.Pavement) return true;
            }
            return false;
        }

        static bool Liquid(Surface kind) => kind is Surface.FusionMatter or Surface.Water;

        static Color32 Average(int r, int g, int b)
        {
            const int count = Samples * Samples;
            return new Color32((byte)(r / count), (byte)(g / count), (byte)(b / count), 255);
        }
    }
}
