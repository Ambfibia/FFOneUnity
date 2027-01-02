using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using FFOne.Tutorial;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace FFOne.World
{
    // Water meshes extend across cell boundaries. Supply their visible parts
    // until the surrounding scenes take over.
    public sealed class WorldNeighborWater : MonoBehaviour
    {
        sealed class Resident
        {
            public AsyncOperationHandle<IList<GameObject>> Lease;
            public readonly List<GameObject> Instances = new(2);
        }

        public WorldStreamer Stream;
        public string Error { get; private set; }
        public bool Ready => !pending && Error == null;
        public int VisualCount => resident.Values.Sum(r => r.Instances.Count);

        readonly Dictionary<Vector2Int, Resident> resident = new();
        Vector2Int previousCell;
        int previousVersion = -1, previousMap;
        bool pending, reveal;

        internal static string WaterAddress(int x, int z, bool tutorial = false)
        {
            // The original corner is empty. Continue the same open sea east of the spawn.
            if (tutorial && x == 0 && z == 0) x = 1;
            return $"map/tiles/{WorldTileReference.IdAt(x, z)}/water";
        }

        void Awake()
        {
            if (!Stream) TryGetComponent(out Stream);
        }

        void OnEnable() => Error = null;

        void Update()
        {
            if (!Stream || !Stream.isActiveAndEnabled || !string.IsNullOrEmpty(Stream.LastError))
            {
                if (previousVersion != -1) Clear();
                return;
            }
            if (Error != null) return;

            try { UpdateResidents(); }
            catch (System.Exception error)
            {
                Error = error.ToString();
                Clear();
            }
        }

        void UpdateResidents()
        {
            // The authored sea closes the gaps around the rotated shore, including
            // the part south of the grid. The Grove supplies its own coastal water.
            var cell = Stream.Tutorial ? Vector2Int.one : WorldTileReference.Grid(Stream.ViewAnchor);
            if (previousCell != cell || previousVersion != Stream.PresentedVersion || previousMap != Stream.MapNumber)
            {
                previousCell = cell;
                previousVersion = Stream.PresentedVersion;
                previousMap = Stream.MapNumber;
                reveal = Presented(cell);
                Refresh(cell);
            }
            else if (!pending) return;

            // Only current neighbours can be instantiated. A warp can retire
            // a pending handle before its models finish loading.
            pending = false;
            foreach (var pair in resident)
            {
                var item = pair.Value;
                if (!item.Lease.IsDone)
                {
                    pending = true;
                    continue;
                }
                if (item.Lease.Status != AsyncOperationStatus.Succeeded || item.Lease.Result.Count == 0)
                {
                    Error = $"Failed to load {WaterAddress(pair.Key.x, pair.Key.y, Stream.Tutorial)}: {item.Lease.OperationException}";
                    break;
                }
                if (item.Instances.Count == 0) Admit(pair.Key, item);
                foreach (var instance in item.Instances)
                    if (instance.activeSelf != reveal) instance.SetActive(reveal);
            }
            if (Error != null) Clear();
        }

        bool Presented(Vector2Int cell)
        {
            if (Stream.Tutorial) cell = TutorialScenery.WorldGrid(cell);
            return Stream.TilePresented(WorldTileReference.IdAt(cell.x, cell.y));
        }

        bool Needed(int x, int z) => Stream.AllowsWater(x, z) && !Presented(new Vector2Int(x, z));

        void Refresh(Vector2Int cell)
        {
            foreach (var key in resident.Keys.ToArray())
            {
                if (Mathf.Abs(key.x - cell.x) <= 1 && Mathf.Abs(key.y - cell.y) <= 1 && Needed(key.x, key.y)) continue;
                Release(resident[key]);
                resident.Remove(key);
            }
            for (int x = cell.x - 1; x <= cell.x + 1; x++)
            for (int z = cell.y - 1; z <= cell.y + 1; z++)
            {
                var key = new Vector2Int(x, z);
                if (resident.ContainsKey(key) || !Needed(x, z)) continue;
                string label = WaterAddress(x, z, Stream.Tutorial);
                if (!ContentAssets.Known(label)) continue;
                resident.Add(key, new Resident
                {
                    Lease = Addressables.LoadAssetsAsync<GameObject>(label, null, releaseDependenciesOnFailure: false)
                });
            }
        }

        void Admit(Vector2Int cell, Resident item)
        {
            var position = new Vector3(cell.x * WorldTileReference.Size, 0, cell.y * WorldTileReference.Size);
            foreach (var prefab in item.Lease.Result)
            {
                var instance = Instantiate(prefab, transform, false);
                item.Instances.Add(instance);
                instance.transform.localPosition = position;
                instance.name = prefab.transform.childCount == 1 ? prefab.transform.GetChild(0).name : prefab.name;
                WorldMaterialState.Prepare(instance, Stream);
                WorldModelBasis.ApplySource(instance);
                if (Stream.Tutorial) PlaceTutorialWater(instance.transform, cell.y);
                if (!Stream.Optimized) DisableInstancing(instance);
            }
        }

        internal static void DisableInstancing(GameObject instance)
        {
            foreach (var renderer in instance.GetComponentsInChildren<Renderer>(true))
                foreach (var material in WorldRendererMaterials.For(renderer))
                    if (material) material.enableInstancing = false;
        }

        internal static void PlaceTutorialWater(Transform water, int sourceRow)
        {
            var origin = TutorialScenery.TransformPoint(water.position);
            if (sourceRow != 0)
            {
                water.SetPositionAndRotation(origin, TutorialScenery.Rotation * water.rotation);
                return;
            }

            // After the half turn, local Z runs from the Grove back to the square.
            // Fit only the temporary open-water meshes between the two shore levels.
            // NativeWater samples world XZ, so shortening the mesh preserves wave scale.
            const float size = WorldTileReference.Size;
            const float squareLevel = -120, groveLevel = -100;
            var square = origin + new Vector3(0, squareLevel, -size);
            var grove = new Vector3(origin.x, groveLevel, (TutorialScenery.SquareZ + 1) * size);
            var span = square - grove;
            var rotation = Quaternion.LookRotation(span, Vector3.up);
            water.localScale = new Vector3(1, 1, span.magnitude / size);
            water.SetPositionAndRotation(grove - rotation * (Vector3.up * squareLevel), rotation);
        }

        static void Release(Resident item)
        {
            foreach (var instance in item.Instances)
            {
                if (!instance) continue;
                instance.SetActive(false);
                UnityEngine.Rendering.CoreUtils.Destroy(instance);
            }
            if (item.Lease.IsValid()) Addressables.Release(item.Lease);
        }

        void Clear()
        {
            foreach (var item in resident.Values) Release(item);
            resident.Clear();
            previousVersion = -1;
            pending = false;
        }

        void OnDisable() => Clear();
        void OnDestroy() => Clear();
    }
}
