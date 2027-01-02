using FFOne.Content;
using FFOne.World;
using UnityEngine;

namespace FFOne.Tutorial
{
    // The tutorial scenes and Timeline share the original atlas coordinates.
    // Place each scene root before WorldObjectRange measures its models in Awake.
    [DefaultExecutionOrder(-500)]
    [DisallowMultipleComponent]
    public sealed class TutorialScenery : MonoBehaviour
    {
        internal const int SquareX = 11, SquareZ = 0;
        internal const float Yaw = 180f;
        internal static Quaternion Rotation => new(0, 1, 0, 0);

        // DexTech's front faces the opposite way in the Past. Match the same
        // facade (895.1194,714.4419) to (3152.236,2752.5308), then apply the
        // five-cell era shift measured at Dexter's house in Genius Grove.
        internal static Vector3 TransformPoint(Vector3 point) =>
            new(6607.3554f - point.x, point.y, 906.9727f - point.z);

        internal static bool Replaces(int x, int z) =>
            z == SquareZ && Mathf.Abs(x - SquareX) <= 1;

        internal static WorldTileReference Source(WorldTileReference cell) =>
            Replaces(cell.X, cell.Z) ? WorldTileReference.At(SquareX - cell.X + 1, 1) : cell;

        internal static Vector2Int WorldGrid(Vector2Int source) =>
            source.y == 1 && source.x is >= 0 and <= 2 ? new Vector2Int(SquareX + 1 - source.x, SquareZ) : source;

        internal static void FitBounds(WorldTileReference cell)
        {
            if (!Replaces(cell.X, cell.Z)) return;
            var source = Source(cell);
            cell.Minimum = TransformPoint(source.Maximum);
            cell.Maximum = TransformPoint(source.Minimum);
            cell.Minimum.y = source.Minimum.y;
            cell.Maximum.y = source.Maximum.y;
        }

        void Awake()
        {
            var stream = WorldStreamer.ForScene(gameObject.scene);
            if (stream && stream.Tutorial) Place();
        }

        internal void Place()
        {
            var position = TransformPoint(transform.position);
            if (!TryGetComponent<Terrain>(out var terrain))
            {
                transform.SetPositionAndRotation(position, Rotation * transform.rotation);
                return;
            }

            // Unity Terrain is axis-aligned. Reverse the samples on a private
            // copy so the visible slopes, paint and PhysX surface stay together.
            if (!terrain.terrainData || !TryGetComponent<TerrainCollider>(out var ground))
                throw new System.InvalidOperationException($"Tutorial terrain '{name}' requires TerrainData and a TerrainCollider.");
            var rotatedGround = GeneratedRenderResources.For(gameObject).Own(Instantiate(terrain.terrainData));
            var size = rotatedGround.size;
            transform.position = position - new Vector3(size.x, 0, size.z);
            RotateGround(rotatedGround);
            terrain.terrainData = rotatedGround;
            ground.terrainData = rotatedGround;
        }

        static void RotateGround(TerrainData data)
        {
            int height = data.heightmapResolution;
            data.SetHeights(0, 0, Reverse(data.GetHeights(0, 0, height, height)));
            int holes = data.holesResolution;
            data.SetHoles(0, 0, Reverse(data.GetHoles(0, 0, holes, holes)));
            int width = data.alphamapWidth, rows = data.alphamapHeight;
            var weights = data.GetAlphamaps(0, 0, width, rows);
            int layers = weights.GetLength(2);
            for (int z = 0; z < rows / 2; z++)
            for (int x = 0; x < width; x++)
            for (int i = 0; i < layers; i++)
            {
                float other = weights[rows - 1 - z, width - 1 - x, i];
                weights[rows - 1 - z, width - 1 - x, i] = weights[z, x, i];
                weights[z, x, i] = other;
            }
            data.SetAlphamaps(0, 0, weights);
            int details = data.detailPrototypes.Length;
            for (int i = 0; i < details; i++)
                data.SetDetailLayer(0, 0, i, Reverse(data.GetDetailLayer(0, 0, data.detailWidth, data.detailHeight, i)));
            var trees = data.treeInstances;
            for (int i = 0; i < trees.Length; i++)
            {
                var p = trees[i].position;
                trees[i].position = new Vector3(1 - p.x, p.y, 1 - p.z);
                trees[i].rotation += Mathf.PI;
            }
            if (trees.Length > 0) data.SetTreeInstances(trees, false);
        }

        static T[,] Reverse<T>(T[,] samples)
        {
            int rows = samples.GetLength(0), width = samples.GetLength(1);
            for (int i = 0; i < samples.Length / 2; i++)
            {
                int z = i / width, x = i % width;
                T other = samples[rows - 1 - z, width - 1 - x];
                samples[rows - 1 - z, width - 1 - x] = samples[z, x];
                samples[z, x] = other;
            }
            return samples;
        }
    }
}
