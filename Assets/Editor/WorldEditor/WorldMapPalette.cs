using FFOne.World;
using UnityEngine;

namespace FFOne.Editor
{
    // The painted maps supply paper, ink and routes in the local palette. The
    // geometry pass still determines which surfaces are visible at each point.
    internal sealed class WorldMapPalette
    {
        const int Pixels = WorldMapGenerator.Pixels;
        const int Side = WorldTileReference.GridSize * Pixels;

        internal enum Region { Mainland, Dark, Future }

        internal static Region Area(WorldTileReference cell)
        {
            if (WorldTileReference.IsTutorialOnly(cell.X, cell.Z) || cell.X >= 10 && cell.Z < 5)
                return Region.Future;
            return cell.X is >= 2 and <= 6 && cell.Z is >= 10 and <= 13 ? Region.Dark : Region.Mainland;
        }

        internal readonly Region Zone;
        internal readonly Color32[] Detail;
        readonly Color32[] overview;

        internal WorldMapPalette(Region zone)
        {
            Zone = zone;
            var (local, regional) = zone switch
            {
                Region.Future => ("freezone_002", "freezone_001"),
                Region.Dark => ("darkland_002", "darkland_001"),
                _ => ("payzone_004", "payzone_003")
            };
            Detail = WorldMapGenerator.ReadPaint(local);
            overview = WorldMapGenerator.ReadPaint(regional);
        }

        // Do not rotate a painted grid line onto the opposite edge of a cell.
        static int Inside(int p) => p / Pixels * Pixels + Mathf.Clamp(p % Pixels, 1, Pixels - 2);

        internal Color32 Water(int x, int z)
        {
            // The sea south of the dataset mirrors the bottom row in the UI.
            if (z < 0) z = Mathf.Min(-z - 1, 2 * Pixels + z);
            // The bottom border is inset eight texels on the original sheet.
            // Mirroring it would draw two extra rules on either side of z = 0.
            if (z == 8) z = 9;
            return Detail[Inside(z) * Side + Inside(x)];
        }

        internal static bool Building(Color32 c) => c.g > 66 && c.g > c.r * 1.24f &&
            c.b > c.r * 1.16f && c.b >= c.g * .75f && c.b <= c.g * 1.32f;
        internal static bool Road(Color32 c) => c.r > 150 && c.g > 145 && c.b > 118 && c.b >= c.g * .77f;
        internal static bool Sea(Color32 c) => c.g > 60 && c.g > c.r * 1.19f && c.b < c.g * .6f;
        internal static bool River(Color32 c) => c.b > 18 && c.b > c.g * 1.48f && c.r < 29;

        internal void Paper(int x, int z, out Color32 local, out Color32 regional, out Color32 ground)
        {
            if (Zone == Region.Future && z == 8) z = 9;
            int index = Inside(z) * Side + Inside(x);
            local = Detail[index];
            regional = overview[index];
            ground = local;
            if (Zone == Region.Dark || !Building(local) && !Road(local)) return;

            // Recover the ground beneath the old symbols. Removed buildings must
            // not reappear beneath a different silhouette in a regenerated cell.
            for (int d = 1; d <= 12; d++)
            {
                if (TryGround(index - d, out ground) || TryGround(index + d, out ground) ||
                    TryGround(index - d * Side, out ground) || TryGround(index + d * Side, out ground)) return;
            }
            ground = Zone switch
            {
                Region.Dark => new Color32(18, 14, 11, 255),
                Region.Future => new Color32(121, 98, 68, 255),
                _ => new Color32(37, 50, 67, 255)
            };
        }

        bool TryGround(int index, out Color32 sample)
        {
            sample = (uint)index < Detail.Length ? Detail[index] : default;
            return sample.a != 0 && !Building(sample) && !Road(sample) && !Sea(sample) &&
                !River(sample) && sample.g < 170 && sample.r < 190;
        }
    }
}
