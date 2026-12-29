using System.IO;
using UnityEngine;
using UnityEngine.Pool;
using UnityEngine.SceneManagement;

namespace FFOne.World
{
    public static class WorldSceneExtensions
    {
        public static T[] GetComponentsInChildren<T>(this Scene scene, bool includeInactive = false) where T : Component
        {
            using var rootPool = ListPool<GameObject>.Get(out var roots);
            using var resultPool = ListPool<T>.Get(out var results);
            using var childPool = ListPool<T>.Get(out var children);
            scene.GetRootGameObjects(roots);
            foreach (var root in roots)
            {
                // Unity always checks the object receiving GetComponentsInChildren,
                // even if it is inactive. Scene roots follow the same rules as children.
                if (!includeInactive && !root.activeInHierarchy) continue;
                root.GetComponentsInChildren(includeInactive, children);
                results.AddRange(children);
            }
            return results.ToArray();
        }

        public static T GetComponentInChildren<T>(this Scene scene, bool includeInactive = false) where T : Component
        {
            using var rootPool = ListPool<GameObject>.Get(out var roots);
            scene.GetRootGameObjects(roots);
            foreach (var root in roots)
            {
                if (!includeInactive && !root.activeInHierarchy) continue;
                var match = root.GetComponentInChildren<T>(includeInactive);
                if (match) return match;
            }
            return null;
        }

        // Count authored geometry directly, including inactive prefab instances.
        // Effect instances are created at runtime and terrain has its own validation.
        internal static (int visuals, int colliders) GeometryCounts(this Scene scene)
        {
            int visuals = 0, colliders = 0;
            foreach (var renderer in scene.GetComponentsInChildren<Renderer>(true))
                if (renderer is MeshRenderer or SkinnedMeshRenderer && !renderer.GetComponentInParent<WorldSceneEffect>(true))
                    visuals++;
            foreach (var collider in scene.GetComponentsInChildren<Collider>(true))
                if (collider is not TerrainCollider && !collider.GetComponentInParent<WorldSceneEffect>(true))
                    colliders++;
            return (visuals, colliders);
        }

        internal static Terrain RequireTerrain(this Scene scene, out TerrainCollider ground)
        {
            var terrains = scene.GetComponentsInChildren<Terrain>(true);
            var colliders = scene.GetComponentsInChildren<TerrainCollider>(true);
            if (terrains.Length != 1 || colliders.Length != 1)
                throw new InvalidDataException($"{scene.name} needs one Terrain and one TerrainCollider, found {terrains.Length} and {colliders.Length}.");
            var terrain = terrains[0];
            ground = colliders[0];
            if (!terrain.enabled || !terrain.gameObject.activeInHierarchy || !terrain.terrainData ||
                !ground.enabled || ground.gameObject != terrain.gameObject || ground.terrainData != terrain.terrainData)
                throw new InvalidDataException($"Inactive or mismatched Terrain and TerrainCollider in {scene.name}.");
            return terrain;
        }
    }
}
