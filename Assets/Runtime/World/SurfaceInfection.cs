using System.Collections.Generic;
using FFOne.Content;
using UnityEngine;

namespace FFOne.World
{
    // One read-only view of the native surfaces of a loaded tile. The Terrain
    // owns the paint and the supporting liquid collider owns the liquid type.
    internal sealed class SurfaceInfection
    {
        internal const string PoisonTexture = "map/shared/terrain/layers/poison_tile_02/albedo";
        internal const int WaterLayer = 4;
        internal const int FusionMatterLayer = 6;
        const int MinimumWeight = 64; // 25% of an 8-bit alphamap channel.

        readonly Terrain terrain;
        readonly TerrainCollider ground;
        readonly List<int> channels = new();
        readonly List<MeshCollider> liquids = new();

        internal SurfaceInfection(Terrain terrain, TerrainCollider ground)
            : this(terrain, ground, ContentAssets.Load<Texture2D>(PoisonTexture)) { }

        internal SurfaceInfection(Terrain terrain, TerrainCollider ground, Texture2D poison)
        {
            this.terrain = terrain;
            this.ground = ground;
            if (!poison) throw new System.InvalidOperationException("Missing terrain texture " + PoisonTexture);
            var layers = terrain.terrainData.terrainLayers;
            for (int i = 0; i < layers.Length; i++)
                if (layers[i] && layers[i].diffuseTexture == poison) channels.Add(i);
        }

        internal void Include(Collider collider)
        {
            if (collider is MeshCollider mesh && mesh.gameObject.layer is WaterLayer or FusionMatterLayer)
                liquids.Add(mesh);
        }

        internal bool Contains(Vector3 point)
        {
            var local = point - terrain.GetPosition();
            var size = terrain.terrainData.size;
            return local.x >= 0 && local.z >= 0 && local.x < size.x && local.z < size.z;
        }

        internal bool HasTerrainOverhead(Vector3 point)
        {
            // Some indoor warps stay on the overworld map, a full storey or more
            // below its terrain. A painted hole is still open to the sky.
            var local = point - terrain.GetPosition();
            if (local.y + 2 >= terrain.SampleHeight(point)) return false;
            var data = terrain.terrainData;
            int x = Mathf.FloorToInt(local.x * data.holesResolution / data.size.x);
            int z = Mathf.FloorToInt(local.z * data.holesResolution / data.size.z);
            return !data.IsHole(x, z);
        }

        internal bool Painted(Vector3 point)
        {
            var data = terrain.terrainData;
            var local = point - terrain.GetPosition();
            var size = data.size;
            int x = Mathf.FloorToInt(local.x * data.alphamapWidth / size.x);
            int z = Mathf.FloorToInt(local.z * data.alphamapHeight / size.z);
            if ((uint)x >= data.alphamapWidth || (uint)z >= data.alphamapHeight) return false;

            // Read the live splat channels without allocating a float[,,] on each sample.
            int weight = 0;
            foreach (int i in channels)
            {
                var texture = data.GetAlphamapTexture(i / 4);
                weight += texture.GetPixelData<Color32>(0)[z * texture.width + x][i % 4];
            }
            return weight >= MinimumWeight;
        }

        internal bool TouchesInfectedGround(Vector3 point)
        {
            // A thin prop can support the capsule while the feet still touch the ground.
            const float tolerance = .5f;
            var ray = new Ray(point + Vector3.up * tolerance, Vector3.down);
            return ground && ground.enabled && Painted(point) &&
                ground.Raycast(ray, out var hit, tolerance * 2) && Mathf.Abs(hit.point.y - point.y) < tolerance;
        }

        internal bool ExposedAt(Vector3 point)
        {
            // Spores follow the upper surface even when the player is in the air.
            float highest = float.NegativeInfinity;
            MeshCollider surface = null;
            foreach (var liquid in liquids)
            {
                if (!liquid || !liquid.enabled || !liquid.gameObject.activeInHierarchy) continue;
                var bounds = liquid.bounds;
                var ray = new Ray(new Vector3(point.x, bounds.max.y + 1, point.z), Vector3.down);
                if (!liquid.Raycast(ray, out var hit, bounds.size.y + 2) || hit.point.y <= highest) continue;
                highest = hit.point.y;
                surface = liquid;
            }
            if (surface && highest >= terrain.GetPosition().y + terrain.SampleHeight(point))
                return surface.gameObject.layer == FusionMatterLayer;
            return Painted(point);
        }
    }
}
