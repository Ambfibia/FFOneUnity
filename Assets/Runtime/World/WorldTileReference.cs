using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace FFOne.World
{
    // A coordinate and its derived bounds, never a serialized list of scenes.
    public sealed class WorldTileReference
    {
        public const int GridSize = 16;
        public const int Size = 512;
        public const string NoCollisionLabel = "World/NoCollision";

        public string Id { get; private set; }
        public int X { get; private set; }
        public int Z { get; private set; }
        public Vector3 Minimum, Maximum;
        public string SceneAddress => SceneKey(Id);
        public static string SceneKey(string id) => $"map/tiles/{id}/unity";
        public static string IdAt(int x, int z) => $"map_{x:00}_{z:00}";
        public static Vector2Int Grid(Vector3 point) =>
            new(Mathf.FloorToInt(point.x / Size), Mathf.FloorToInt(point.z / Size));

        // The editor uses the source filename. Packed Addressables can expose the scene's GUID instead.
        static readonly Dictionary<string, string> packedSceneIds = new(StringComparer.Ordinal);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetSceneIds() => packedSceneIds.Clear();

        internal static string SceneId(string name) =>
            name != null && packedSceneIds.TryGetValue(name, out string id) ? id : name;

        public static bool TryParse(string id, out Vector2Int grid)
        {
            id = SceneId(id);
            grid = default;
            if (id == null || id.Length != 9 || !id.StartsWith("map_", StringComparison.Ordinal) || id[6] != '_' ||
                !int.TryParse(id.AsSpan(4, 2), out int x) || !int.TryParse(id.AsSpan(7, 2), out int z) ||
                id != IdAt(x, z)) return false;
            grid = new Vector2Int(x, z);
            return true;
        }

        public static WorldTileReference At(int x, int z) => new()
        {
            Id = IdAt(x, z), X = x, Z = z,
            Minimum = new Vector3(x * Size, -10000, z * Size),
            Maximum = new Vector3((x + 1) * Size, 10000, (z + 1) * Size)
        };

        public static bool Published(int x, int z) =>
            (uint)x < GridSize && (uint)z < GridSize && Matches(IdAt(x, z), null);

        // The original square and its neighbours remain editable sources for the tutorial.
        public static bool IsTutorialOnly(int x, int z) => (uint)x < 3 && (uint)z < 3;

        public static bool HasCollision(int x, int z) => Published(x, z) && !Matches(IdAt(x, z), NoCollisionLabel);

        // Unity can hold the asset loader lock while it reads the packed scene.
        // Warm only this cell's local scene file before handing it to Addressables.
        internal Task PrefetchSceneAsync(CancellationToken cancellation)
        {
            foreach (var locator in Addressables.ResourceLocators)
            {
                if (!locator.Locate(SceneAddress, typeof(SceneInstance), out var scenes) ||
                    scenes.Count != 1 || !scenes[0].HasDependencies) continue;
                foreach (var dependency in scenes[0].Dependencies)
                {
                    if (dependency.Data is not AssetBundleRequestOptions) continue;
                    var path = Addressables.ResourceManager.TransformInternalId(dependency);
                    // Packed Play Mode uses a project-relative path. Remote and archive
                    // URLs must go through their own providers without a file probe.
                    if (string.IsNullOrEmpty(path) || path.Contains("://") ||
                        !path.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase) ||
                        Path.GetFileName(path).IndexOf("_scenes_", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    return Task.Run(() => ReadAhead(path, cancellation), cancellation);
                }
            }
            return Task.CompletedTask;
        }

        static void ReadAhead(string path, CancellationToken cancellation)
        {
            try
            {
                using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (file.Length > 16 * 1024 * 1024) return;
                var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
                try
                {
                    while (!cancellation.IsCancellationRequested && file.Read(buffer, 0, buffer.Length) != 0) { }
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
            }
            // Read-ahead is optional. The scene provider owns loading and diagnostics.
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

#if UNITY_EDITOR
        internal static Func<string, string, bool> EditorSceneMatches;
#endif

        static bool Matches(string id, string label)
        {
#if UNITY_EDITOR
            if (!Application.isPlaying) return EditorSceneMatches(id, label);
#endif
            string key = SceneKey(id);
            if (!Content.ContentAssets.Known(key)) return false;
            foreach (var locator in Addressables.ResourceLocators)
            {
                if (!locator.Locate(key, typeof(SceneInstance), out var scenes) || scenes.Count != 1) continue;
                if (label == null)
                {
                    // Published runs before loading. Scene components need this mapping during Awake.
                    string internalId = scenes[0].InternalId;
                    if (Guid.TryParseExact(internalId, "N", out _)) packedSceneIds[internalId] = id;
                    return true;
                }
                if (!locator.Locate(label, typeof(SceneInstance), out var tagged)) continue;
                foreach (var scene in tagged)
                    if (scene.PrimaryKey == scenes[0].PrimaryKey) return true;
            }
            return false;
        }

        // Only authoring, validation and the debug viewer enumerate the full grid.
        public static WorldTileReference[] All()
        {
            var cells = new List<WorldTileReference>();
            for (int x = 0; x < GridSize; x++)
                for (int z = 0; z < GridSize; z++)
                    if (Published(x, z)) cells.Add(At(x, z));
            return cells.ToArray();
        }

        public float DistanceSquared(Vector3 point)
        {
            float x = Mathf.Max(Mathf.Max(Minimum.x - point.x, 0f), point.x - Maximum.x);
            float z = Mathf.Max(Mathf.Max(Minimum.z - point.z, 0f), point.z - Maximum.z);
            return x * x + z * z;
        }
    }
}
