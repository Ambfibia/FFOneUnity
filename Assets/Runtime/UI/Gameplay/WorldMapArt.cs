using FFOne.Tutorial;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    // Both map views sample the same world coordinates. Project the chapter art
    // through the current crop so zooming, panning and the player pin stay aligned.
    internal static class WorldMapArt
    {
        const int Cell = WorldTileReference.Size;
        const int WorldSize = Cell * WorldTileReference.GridSize;
        const int AtlasSize = WorldSize / 4;
        const string Folder = "ui/en/world-map/maps/";
        internal const string Detail = Folder + "world_detail";
        internal const string Overview = Folder + "world_overview";
        internal const string TutorialArt = Folder + "tutorial_district";
        internal const string FloodedArt = Folder + "tech_square_flooded";

        internal static Vector2 SquareCenter
        {
            get
            {
                var point = TutorialController.ToWorld(1.5f * Cell, 0, 1.5f * Cell);
                return new Vector2(point.x, point.z);
            }
        }

        internal static Rect District
        {
            get
            {
                var min = TutorialController.ToWorld(3 * Cell, 0, 3 * Cell);
                return Rect.MinMaxRect(min.x, min.z, min.x + 3 * Cell, Cell);
            }
        }

        // A 3×3 district occupies the bottom-left of each 4×4 palette.
        // Clip the north strip exactly where Genius Grove starts.
        internal static Rect TutorialUv(bool overview) => new(0, overview ? .5f : 0,
            .75f, District.height / (8 * Cell));

        internal static Rect MinimapWindow(int tile, Rect uv)
        {
            float x = (tile - 1) % 4, z = 3 - (tile - 1) / 4;
            return new Rect((x + uv.x) * AtlasSize, (z + uv.y) * AtlasSize,
                uv.width * AtlasSize, uv.height * AtlasSize);
        }

        internal static void Minimap(MeshGenerationContext context, Image image, int tile, Texture future,
            Texture detail, Texture tutorial)
        {
            if (!image.image || !detail) return;
            Rect window = MinimapWindow(tile, image.uv);
            if (tile == 13)
            {
                // The old island and its yellow perimeter are baked into the shared disk atlas.
                Patch(context, image, window, new Rect(440, 432, 664, 696), image.image, new Rect(.54f, .211f, .324f, .34f));
            }
            if (future)
            {
                // Use a continuous sea across the seam between disk tiles 15 and 16.
                var coast = new Rect(4950, 0, 2890, Cell);
                Patch(context, image, window, coast, future, Uv(coast));
            }
            Draw(context, image, window, detail, tutorial, false, false, future);
        }

        internal static void WorldMap(MeshGenerationContext context, Image image, Texture atlas,
            int zone, Texture tutorial = null, bool overview = false)
        {
            if (!image.image || !atlas || zone == RetrobutionMapLayout.Unavailable) return;
            var window = new Rect(image.uv.position * WorldSize, image.uv.size * WorldSize);
            Draw(context, image, window, atlas, zone == RetrobutionMapLayout.Tutorial ? tutorial : null,
                overview, zone == RetrobutionMapLayout.Overworld, image.image);
        }

        static Rect Uv(Rect rect) => new(rect.position / WorldSize, rect.size / WorldSize);

        static void Draw(MeshGenerationContext context, Image image, Rect window, Texture atlas,
            Texture tutorial, bool overview, bool overworld, Texture sea)
        {
            void Region(int x, int z, int width, int height)
            {
                var rect = new Rect(x * Cell, z * Cell, width * Cell, height * Cell);
                Patch(context, image, window, rect, atlas, Uv(rect));
            }

            if (overworld)
            {
                // Future and Darklands occupy separate regions of the same coordinate
                // space. The regular map shows its own ocean and uncharted areas there.
                Region(0, 0, 10, 5);
                Region(0, 5, 16, 5);
                Region(0, 10, 2, 4);
                Region(7, 10, 9, 4);
                Region(0, 14, 16, 2);
            }
            else if (tutorial)
            {
                // The district is already rotated. Its dry cells replace the
                // flooded ones and extend south of the regular world atlas.
                Region(0, 1, 16, 15);
                // Continue the same sea below the atlas instead of stretching its
                // last row. This is also the sampler used by the district renderer.
                if (sea && window.yMin < 0)
                {
                    var south = new Rect(0, -Cell, WorldSize, Cell);
                    Patch(context, image, window, south, sea, new Rect(0, Cell / (float)WorldSize, 1, -Cell / (float)WorldSize));
                    south.y -= Cell;
                    Patch(context, image, window, south, sea, new Rect(0, 0, 1, Cell / (float)WorldSize));
                }
                if (sea)
                {
                    // In the exposed margins, hide the old inset border at ±32 m.
                    // Keep the world grid at z = 0, as in the generated district.
                    Patch(context, image, window, new Rect(0, -40, WorldSize, 80), sea,
                        new Rect(0, 10.5f / AtlasSize, 1, 0));
                    Patch(context, image, window, new Rect(0, 0, WorldSize, 4), sea,
                        new Rect(0, 8f / AtlasSize, 1, 1f / AtlasSize));
                }
                Region(TutorialScenery.SquareX + 2, 0, WorldTileReference.GridSize - TutorialScenery.SquareX - 2, 1);
                Patch(context, image, window, District, tutorial, TutorialUv(overview));
            }
            else Region(0, 0, 16, 16);
        }

        static void Patch(MeshGenerationContext context, Image image, Rect window, Rect patch, Texture texture, Rect source)
        {
            if (!window.Overlaps(patch)) return;
            var mesh = context.Allocate(4, 6, texture);
            var draw = image.contentRect;
            for (int i = 0; i < 4; i++)
            {
                var point = new Vector2(i is 0 or 3 ? Mathf.Max(patch.xMin, window.xMin) : Mathf.Min(patch.xMax, window.xMax),
                    i < 2 ? Mathf.Min(patch.yMax, window.yMax) : Mathf.Max(patch.yMin, window.yMin));
                var pos = Rect.PointToNormalized(window, point);
                var uv = Rect.PointToNormalized(patch, point);
                mesh.SetNextVertex(new Vertex
                {
                    position = new Vector3(draw.x + pos.x * draw.width, draw.yMax - pos.y * draw.height, Vertex.nearZ),
                    uv = Rect.NormalizedToPoint(source, uv),
                    tint = Color.white
                });
            }
            mesh.SetNextIndex(0);
            mesh.SetNextIndex(1);
            mesh.SetNextIndex(2);
            mesh.SetNextIndex(2);
            mesh.SetNextIndex(3);
            mesh.SetNextIndex(0);
        }
    }
}
