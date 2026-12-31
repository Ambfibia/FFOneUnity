using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using FFOne.Tutorial;
using FFOne.World;
using FFOne.UI;
using UnityEditor;
using UnityEngine;

namespace FFOne.Editor
{
    public static partial class WorldMapGenerator
    {
        const string Folder = "Assets/UI/Artwork/en/world-map/maps/";
        internal const string Detail = Folder + "world_detail.png";
        internal const string Overview = Folder + "world_overview.png";
        internal const string TutorialArt = Folder + "tutorial_district.png";
        const int Side = WorldTileReference.GridSize * Pixels;
        const int District = 4 * Pixels;

        [MenuItem("FFOne/World/Пересобрать всю карту", true)]
        static bool CanRebuildAll() => CanRebuild();

        [MenuItem("FFOne/World/Пересобрать всю карту")]
        public static void RebuildAll() => Generate(null);

        [MenuItem("FFOne/World/Пересобрать карту обучения", true)]
        static bool CanRebuildTutorial() => CanRebuild();

        [MenuItem("FFOne/World/Пересобрать карту обучения")]
        public static void RebuildTutorial() => Generate("tutorial");

        public static void RebuildTile(string tile)
        {
            if (!WorldTileReference.TryParse(tile, out var grid) || !WorldTileReference.Published(grid.x, grid.y))
                throw new ArgumentException("Неизвестный тайл мира " + tile, nameof(tile));
            Generate(tile);
        }

        internal static (Texture2D texture, Rect uv) Preview(string tile)
        {
            if (tile == "tutorial")
                return (AssetDatabase.LoadAssetAtPath<Texture2D>(TutorialArt), WorldMapArt.TutorialUv(false));
            if (!WorldTileReference.TryParse(tile, out var grid)) return default;
            if (Lesson(grid))
                return (AssetDatabase.LoadAssetAtPath<Texture2D>(TutorialArt), new Rect((2 - grid.x) * .25f, (2 - grid.y) * .125f, .25f, .125f));
            const float scale = 1f / WorldTileReference.GridSize;
            return (AssetDatabase.LoadAssetAtPath<Texture2D>(Detail), new Rect(grid.x * scale, grid.y * scale, scale, scale));
        }

        static bool Lesson(Vector2Int cell) => WorldTileReference.IsTutorialOnly(cell.x, cell.y);

        static void Generate(string selected)
        {
            if (!CanRebuild()) throw new InvalidOperationException("Выйдите из режима игры перед генерацией карты.");
            bool all = selected == null;
            bool district = selected == "tutorial";
            // The square owns buildings on the north, east and west borders.
            // Repaint their overhangs when the owner changes.
            string[] tiles = all ? EnvironmentWorldWorkspace.TileIds() :
                district ? EnvironmentWorldWorkspace.TileIds().Where(id => WorldTileReference.TryParse(id, out var grid) && Lesson(grid)).ToArray() :
                selected switch
                {
                    "map_01_01" => new[] { selected, "map_01_00", "map_00_01", "map_02_01" },
                    "map_11_00" => new[] { selected, "map_12_00", "map_11_01" },
                    _ => new[] { selected }
                };
            if (tiles.Length == 0) throw new InvalidDataException("Нет опубликованных тайлов мира.");
            WorldTileReference.TryParse(tiles[0], out var first);
            bool lesson = all || Lesson(first);
            bool world = all || !lesson;
            var detail = world ? Canvas(Detail, Side, all) : null;
            var overview = world ? Canvas(Overview, Side, all) : null;
            var tutorial = lesson ? Canvas(TutorialArt, District, all || district, District * 2) : null;
            byte[] flooded = null;
            var palettes = new Dictionary<WorldMapPalette.Region, WorldMapPalette>();
            try
            {
                for (int i = 0; i < tiles.Length; i++)
                {
                    string id = tiles[i];
                    if (!Application.isBatchMode && EditorUtility.DisplayCancelableProgressBar("Генератор карты",
                        $"{id}   ({i + 1} / {tiles.Length})", (float)i / tiles.Length))
                        throw new OperationCanceledException();
                    if (!WorldTileReference.TryParse(id, out var grid)) throw new InvalidDataException(id);
                    var cell = WorldTileReference.At(grid.x, grid.y);
                    var region = WorldMapPalette.Area(cell);
                    if (!palettes.TryGetValue(region, out var palette))
                        palettes[region] = palette = new WorldMapPalette(region);
                    var art = EnvironmentCellBinding.Read(id, scene =>
                    {
                        if (grid.x == TutorialScenery.SquareX && grid.y == TutorialScenery.SquareZ)
                            flooded = RenderFloodedTile(scene, cell);
                        return WorldMapTileRenderer.Render(scene, cell, palette);
                    });
                    if (Lesson(grid))
                    {
                        // Rotate both the order of the cells and the samples within them.
                        // The precise, non-integral world offset is applied by the map view.
                        int left = (2 - grid.x) * Pixels;
                        int bottom = (2 - grid.y) * Pixels;
                        Array.Reverse(art.detail);
                        Array.Reverse(art.overview);
                        CopyTile(art.detail, tutorial, District, left, bottom);
                        CopyTile(art.overview, tutorial, District, left, bottom + District);
                    }
                    else
                    {
                        // Retain the hand-painted boundary of the explorable land.
                        // Dungeon rooms and the flat beds outside it are not public terrain.
                        if (region == WorldMapPalette.Region.Mainland)
                            MaskBoundary(art.detail, art.overview, grid, palette.Detail);
                        GridLines(art.detail);
                        GridLines(art.overview);
                        CopyTile(art.detail, detail, Side, grid.x * Pixels, grid.y * Pixels);
                        CopyTile(art.overview, overview, Side, grid.x * Pixels, grid.y * Pixels);
                    }
                    if (all && (i + 1) % 8 == 0)
                    {
                        Debug.Log($"World map: {i + 1}/{tiles.Length} ({id})");
                        EditorUtility.UnloadUnusedAssetsImmediate();
                    }
                }
                // Finish reading all scenes before publishing. Cancellation or an
                // invalid prefab must leave the previously published layers intact.
                byte[] localPng = world ? EncodeAtlas(detail, Side) : null;
                byte[] regionPng = world ? EncodeAtlas(overview, Side) : null;
                byte[] lessonPng = lesson ? EncodeAtlas(tutorial, District, District * 2) : null;
                if (world)
                {
                    Publish(Detail, localPng);
                    Publish(Overview, regionPng);
                }
                if (lesson) Publish(TutorialArt, lessonPng);
                if (flooded != null) Publish(Output, flooded);
                Debug.Log($"World map generated: {tiles.Length} ({selected ?? "all"})");
            }
            finally
            {
                if (!Application.isBatchMode) EditorUtility.ClearProgressBar();
            }
        }

        static void MaskBoundary(Color32[] detail, Color32[] overview, Vector2Int grid, Color32[] stencil)
        {
            // The ink on the old atlas marks inaccessible terrain. Sample a neighbourhood
            // rather than individual pixels so labels and grid lines cannot pierce the edge.
            for (int row = 0; row < Pixels; row++)
            for (int col = 0; col < Pixels; col++)
            {
                int x = grid.x * Pixels + col, y = grid.y * Pixels + row;
                int count = 0;
                for (int v = -6; v <= 6; v += 3)
                for (int u = -6; u <= 6; u += 3)
                {
                    var color = stencil[Mathf.Clamp(y + v, 0, Side - 1) * Side + Mathf.Clamp(x + u, 0, Side - 1)];
                    if (color.g > 24 && color.b < color.g * 1.65f || color.r > 36) count++;
                }
                int index = row * Pixels + col;
                byte alpha = (byte)Mathf.RoundToInt(255 * Mathf.InverseLerp(10, 20, count));
                detail[index].a = overview[index].a = alpha;
            }
        }

        static void GridLines(Color32[] pixels)
        {
            for (int i = 0; i < Pixels; i++)
            {
                pixels[i] = Lighten(pixels[i]);
                if (i > 0) pixels[i * Pixels] = Lighten(pixels[i * Pixels]);
            }
        }

        internal static Color32[] ReadPaint(string name) => Canvas(Folder + name + ".png", Side, false);

        internal static Color32 Lighten(Color32 color) =>
            Color32.Lerp(color, new Color32(255, 255, 255, color.a), .18f);

        static void CopyTile(Color32[] source, Color32[] destination, int width, int left, int bottom)
        {
            for (int row = 0; row < Pixels; row++)
                Array.Copy(source, row * Pixels, destination, (bottom + row) * width + left, Pixels);
        }

        static Color32[] Canvas(string path, int size, bool blank, int height = Side)
        {
            if (blank) return new Color32[size * height];
            var source = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                if (!File.Exists(path) || !source.LoadImage(File.ReadAllBytes(path)) ||
                    source.width != size || source.height != height)
                    throw new InvalidDataException("Сначала пересоберите всю карту. Не найден слой " + path);
                return source.GetPixels32();
            }
            finally { UnityEngine.Object.DestroyImmediate(source); }
        }

        static byte[] EncodeAtlas(Color32[] pixels, int size, int height = Side)
        {
            var texture = new Texture2D(size, height, TextureFormat.RGBA32, false);
            try
            {
                texture.SetPixels32(pixels);
                return texture.EncodeToPNG();
            }
            finally { UnityEngine.Object.DestroyImmediate(texture); }
        }
    }
}
