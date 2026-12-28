using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;

namespace FFOne.World
{
    [DefaultExecutionOrder(-10000)]
    public sealed class WorldStreamer : MonoBehaviour
    {
        sealed class Tile
        {
            internal WorldTileReference Reference;
            internal GameObject Root;
            internal AsyncOperationHandle<SceneInstance> SceneLease;
            internal bool SceneRequested, SceneUnloading;
            internal bool Ready, Retiring;
            internal bool AdmissionFinished;
            internal int Visuals, Colliders;
            internal EnvironmentCellBehaviour Cell;
            internal WorldBehaviour Behaviour;
            internal Terrain[] Terrains;
            internal FFOne.Runtime.World.WorldTerrainGrassVisibility[] Grass;
        }
        public const float LoadDistance = 356, UnloadDistance = 420;
        internal const float MaximumViewRadius = 496;
        public const int MaximumRoots = 9;

        // Tile distance is radial. Camera culling uses eye depth, so the far
        // corners on wide displays reach well past the centre of the frustum.
        internal static float TileRadius(float far, float verticalFov, float aspect)
        {
            float halfWidth = Mathf.Tan(verticalFov * Mathf.Deg2Rad * .5f) * aspect;
            float margin = LoadDistance - WorldObjectRange.DefaultHorizon;
            return Mathf.Clamp(far * Mathf.Sqrt(1 + halfWidth * halfWidth) + margin, LoadDistance, MaximumViewRadius);
        }

        float ViewRadius => MapNumber == 0 && View
            ? TileRadius(View.farClipPlane, View.fieldOfView, View.aspect) : LoadDistance;
        public Camera View;
        public Vector3 Anchor;
        public bool Optimized = true;
        public WorldCatalog CatalogOverride;
        public string CatalogAddress = "World/Catalog";
        public WorldCatalog Catalog { get; private set; }
        public int MapNumber;
        public bool Includes(WorldTileReference tile) => MapNumber == 0 ||
            WorldTravelCatalog.Load().Maps.TryGetValue(MapNumber, out var cell) && tile.X == cell.X && tile.Z == cell.Z;
        public string LastError { get; private set; }
        public int ResidentTiles => tiles.Count;
        public int PendingTiles => tiles.Values.Count(t => !t.Ready || t.Retiring);
        public int PendingSceneLoads => tiles.Values.Count(t => t.SceneRequested && t.SceneLease.IsValid() && !t.SceneLease.IsDone);
        public int VisualCount { get; private set; }
        public int ColliderCount { get; private set; }
        public int MaximumObservedRoots { get; private set; }
        public string[] LoadedTileIds => tiles.Values.Where(t => t.Ready && !t.Retiring).Select(t => t.Reference.Id).OrderBy(id => id).ToArray();
        public string[] LoadedSceneTileIds => tiles.Values.Where(t => t.SceneRequested && t.Ready && !t.Retiring).Select(t => t.Reference.Id).OrderBy(id => id).ToArray();
        public bool IsReady => initialized && Catalog && string.IsNullOrEmpty(LastError) &&
            (neighborWater == null || neighborWater.Ready) && RequiredTilesReady(false);

        // Entry waits for the full horizon. A distant load or retirement must not freeze
        // a running player. Include overflow footprints and both sides of a cell border.
        internal bool CanMove => initialized && Catalog && string.IsNullOrEmpty(LastError) && RequiredTilesReady(true);

        readonly WorldTilePlan plan = new();
        readonly List<Tile> retiring = new(MaximumRoots);

        bool RequiredTilesReady(bool movement)
        {
            plan.Refresh(Catalog.Tiles, Anchor, MapNumber, ViewRadius);
            bool covered = false;
            foreach (var target in plan.Required)
            {
                // Wide-screen prefetch must not extend the loading screen.
                if (target.Distance >= LoadDistance * LoadDistance ||
                    movement && target.Distance > WorldTilePlan.CollisionMarginSquared) break;
                if (!TilePresented(target.Tile.Id)) return false;
                covered = true;
            }
            return covered;
        }

        WorldNeighborWater neighborWater;
        public int NeighborWaterVisuals => neighborWater ? neighborWater.VisualCount : 0;
        public int PresentedVersion { get; private set; }
        float visibility = 5, requestedHorizon = WorldObjectRange.DefaultHorizon;
        int particleQuality = 2;
        bool vegetation = true;
        WorldGlowPass glow;

        internal void ApplyGraphics(Newtonsoft.Json.Linq.JToken graphics)
        {
            if (graphics == null || !View) return;
            visibility = Mathf.Clamp((float?)graphics["visibility"] ?? 5, 0, 10);
            vegetation = (bool?)graphics["vegetation"] ?? true;
            particleQuality = Mathf.Clamp((int?)graphics["particles"] ?? 2, 0, 3);
            if ((bool?)graphics["glow"] ?? true) glow ??= new WorldGlowPass(View);
            else { glow?.Dispose(); glow = null; }
            ApplyResidentGraphics();
        }

        // Keep the default 340 m horizon and the authored cinematic override.
        // Higher visibility extends individual prop ranges within resident terrain.
        internal static float GameplayHorizon(float value) =>
            WorldObjectRange.DefaultHorizon * Mathf.Clamp(.5f + value * .1f, .5f, 1);

        internal void SetResidentHorizon(float distance)
        {
            if (requestedHorizon == distance) return;
            requestedHorizon = distance;
            ApplyResidentGraphics(horizonOnly: true);
        }

        void ApplyResidentGraphics(bool horizonOnly = false)
        {
            if (!View) return;
            float distance = requestedHorizon;
            View.farClipPlane = distance > WorldObjectRange.DefaultHorizon ? distance : GameplayHorizon(visibility);
            foreach (var tile in tiles.Values)
            {
                if (!tile.Ready || tile.Retiring || !tile.Root) continue;
                if (horizonOnly) tile.Cell.SetHorizon(View.farClipPlane, visibility);
                else ApplyTileGraphics(tile);
            }
        }

        void ApplyTileGraphics(Tile tile)
        {
            if (tile.Behaviour) tile.Behaviour.ParticleQuality = particleQuality;
            foreach (var grass in tile.Grass)
                if (grass) grass.Configure(View, vegetation);
            foreach (var terrain in tile.Terrains)
                if (terrain) terrain.drawTreesAndFoliage = vegetation;
            if (View) tile.Cell.SetHorizon(View.farClipPlane, visibility);
        }

        public bool TilePresented(string id) => tiles.TryGetValue(id, out var tile) && tile.Ready && !tile.Retiring;
        readonly WorldCastBuffer floorHits = new();

        internal Vector3 VehicleGroundNormal(Vector3 position)
        {
            // The old layer mask excluded actors. Only the active world's authored
            // colliders should tilt the rider, never another player or a trigger.
            var ray = new Ray(position + Vector3.up * 2f, Vector3.down);
            foreach (var hit in floorHits.Ray(ray, 4f, QueryTriggerInteraction.Ignore, sorted: true))
                if (hit.distance > 0 && Owns(hit.collider)) return hit.normal;
            return Vector3.up;
        }

        internal float? NpcFloor(Vector3 position, float height)
        {
            // NpcMoveController casts from the capsule top to ten metres below
            // its base. Only the current map's authored surfaces can support it.
            var ray = new Ray(position + Vector3.up * height, Vector3.down);
            float? floor = null;
            foreach (var hit in floorHits.Ray(ray, height + 10, QueryTriggerInteraction.Ignore))
            {
                if (hit.collider is not (MeshCollider or TerrainCollider) || !Owns(hit.collider)) continue;
                if (!floor.HasValue || hit.point.y > floor.Value) floor = hit.point.y;
            }
            return floor;
        }

        public bool Owns(Collider collider)
        {
            if (!collider) return false;
            var target = collider.transform;
            foreach (var tile in tiles.Values)
                if (tile.Ready && !tile.Retiring && tile.Root && target.IsChildOf(tile.Root.transform)) return true;
            return false;
        }

        internal WorldSlope FindSlope(Collider surface)
        {
            foreach (var tile in tiles.Values)
                if (tile.Ready && !tile.Retiring && tile.Behaviour && tile.Behaviour.isActiveAndEnabled &&
                    tile.Behaviour.Slopes.TryGetValue(surface, out var route)) return route;
            return null;
        }

        internal WorldJumpPad FindJumpPad(CharacterController motor)
        {
            var midpoint = motor.transform.TransformPoint(motor.center);
            float radius = motor.radius;
            float half = Mathf.Max(0, motor.height * .5f - radius);
            float best = float.PositiveInfinity;
            WorldJumpPad nearest = null;
            foreach (var tile in tiles.Values)
            {
                if (!tile.Ready || tile.Retiring || !tile.Behaviour || !tile.Behaviour.isActiveAndEnabled) continue;
                foreach (var pad in tile.Behaviour.JumpPads)
                {
                    float distance = pad.DistanceSquared(midpoint, half, radius);
                    if (distance >= best) continue;
                    best = distance;
                    nearest = pad;
                }
            }
            return nearest;
        }

        readonly Dictionary<string, Tile> tiles = new Dictionary<string, Tile>();
        int loading;
        ThreadPriority? previousLoadPriority;
        Transform ambienceTarget;
        bool initialized;
        RenderPipelineAsset previousPipeline, worldPipeline;

        Skybox worldSky;
        Material skyInstance, skySource;

        internal static bool FutureSkyAt(Vector3 position) =>
            position.x >= 512 && position.x <= 1024 && position.z >= 512 && position.z <= 1024 ||
            position.x >= 5632 && position.x <= 7680 && position.z >= 512 && position.z <= 2560;

        void UpdateWorldSky()
        {
            if (!worldSky) return;
            var source = FutureSkyAt(Anchor) ? Catalog.FutureSky : Catalog.PastSky;
            if (source != skySource)
            {
                skySource = source;
                if (!skyInstance) worldSky.material = skyInstance = new Material(source);
                else skyInstance.CopyPropertiesFromMaterial(source);
            }
        }

        IEnumerator Start()
        {
            previousPipeline = QualitySettings.renderPipeline;
            var pipelineRequest = FFOne.Content.ContentAssets.LoadAsync<RenderPipelineAsset>("World/RenderPipeline");
            yield return pipelineRequest;
            worldPipeline = pipelineRequest.asset as RenderPipelineAsset;
            if (worldPipeline) QualitySettings.renderPipeline = worldPipeline;
            if (CatalogOverride) Catalog = CatalogOverride;
            else
            {
                var catalogRequest = FFOne.Content.ContentAssets.LoadAsync<WorldCatalog>(CatalogAddress);
                yield return catalogRequest;
                Catalog = catalogRequest.asset as WorldCatalog;
            }
            if (!Catalog || Catalog.Tiles.Length == 0) LastError = "World catalog missing. Run FFOne → World → Import Entire Native World.";
            if (Catalog) { neighborWater = gameObject.AddComponent<WorldNeighborWater>(); neighborWater.Stream = this; }
            if (Catalog)
                foreach (var atmosphere in Catalog.Atmospheres)
                    FFOne.Runtime.World.WorldTerrainEnvironment.Register(atmosphere.Grid, atmosphere.FogDepth, atmosphere.Fog, atmosphere.Sky, atmosphere.Light);
            if (!View) View = Camera.main;
            if (View && Catalog && Catalog.FutureSky && Catalog.PastSky && !View.TryGetComponent<Skybox>(out _))
            {
                worldSky = View.gameObject.AddComponent<Skybox>();
                UpdateWorldSky();
            }
            if (View) View.clearFlags = View.TryGetComponent<Skybox>(out var skybox) && skybox.material
                ? CameraClearFlags.Skybox : CameraClearFlags.SolidColor;
            if (View && !View.GetComponent<WorldCameraProjection>()) View.gameObject.AddComponent<WorldCameraProjection>();
            ambienceTarget = new GameObject("World ambience anchor").transform; ambienceTarget.SetParent(transform, false);
            FFOne.Runtime.World.WorldTerrainEnvironment.SamplingTarget = ambienceTarget;
            initialized = true;
        }
        void Update()
        {
            WorldSimulationClock.Advance();
            if (previousLoadPriority.HasValue && (loading == 0 || !CanMove)) RestoreLoadPriority();
            if (!initialized || !Catalog || !string.IsNullOrEmpty(LastError)) return;
            neighborWater.Tick();
            if (!string.IsNullOrEmpty(neighborWater.Error)) { Fail(neighborWater.Error); return; }
            ambienceTarget.position = Anchor;
            UpdateWorldSky();
            Shader.SetGlobalFloat("_FFWorldElapsedSeconds", WorldSimulationClock.Seconds);
            plan.Refresh(Catalog.Tiles, Anchor, MapNumber, ViewRadius);
            if (plan.Required.Count > MaximumRoots)
            {
                Fail($"World catalog requires {plan.Required.Count} simultaneous cells at {Anchor}, limit {MaximumRoots}.");
                return;
            }

            retiring.Clear();
            bool unloading = false;
            float retireDistance = plan.Radius + (UnloadDistance - LoadDistance);
            Tile spare = null;
            float farthest = 0;
            foreach (var tile in tiles.Values)
            {
                if (tile.Retiring) { unloading = true; continue; }
                float distance = tile.Reference.DistanceSquared(Anchor);
                if (!Includes(tile.Reference) || distance > retireDistance * retireDistance)
                    retiring.Add(tile);
                else if (distance >= LoadDistance * LoadDistance && distance > farthest)
                {
                    spare = tile;
                    farthest = distance;
                }
            }

            WorldTileReference candidate = null;
            foreach (var target in plan.Required)
                if (!tiles.ContainsKey(target.Tile.Id)) { candidate = target.Tile; break; }

            // The unload band is optional. Give up one slot before admitting a missing
            // cell, including the case where two opposite corners enter together.
            if (!unloading && retiring.Count == 0 && candidate != null && tiles.Count >= MaximumRoots && spare != null)
                retiring.Add(spare);
            foreach (var tile in retiring)
            {
                tile.Retiring = true;
                PresentedVersion++;
                tile.Root.SetActive(false);
                StartCoroutine(Retire(tile));
            }
            if (unloading || retiring.Count != 0 || tiles.Count >= MaximumRoots || candidate == null) return;
            // Keep the entry/teleport path parallel. At a traversable border, avoid
            // activating and binding two additive scenes in the same frame.
            if (loading >= 2 || loading > 0 && CanMove) return;
            var pending = new Tile { Reference = candidate, Root = new GameObject(candidate.Id) };
            pending.Root.transform.SetParent(transform, false);
            tiles.Add(candidate.Id, pending); loading++;
            MaximumObservedRoots = Mathf.Max(MaximumObservedRoots, tiles.Count);
            StartCoroutine(Admit(pending));
        }
        IEnumerator Admit(Tile tile)
        {
            // Physics belongs to the authored Unity scene. Reconstructing an
            // absent cell from legacy meshes silently restores broken winding.
            if (string.IsNullOrEmpty(tile.Reference.SceneAddress))
            {
                Fail("Missing authored Unity scene for world tile " + tile.Reference.Id);
                tile.AdmissionFinished = true; loading--; yield break;
            }
            yield return AdmitScene(tile);
        }
        IEnumerator AdmitScene(Tile tile)
        {
            TraceScene("request " + tile.Reference.Id);
            // Unity integrates additive scenes on the main thread. Use its smallest
            // integration budget only for background loads while the player can move.
            if (CanMove && !previousLoadPriority.HasValue && Application.backgroundLoadingPriority != ThreadPriority.Low)
            {
                previousLoadPriority = Application.backgroundLoadingPriority;
                Application.backgroundLoadingPriority = ThreadPriority.Low;
            }
            tile.SceneRequested = true;
            tile.SceneLease = Addressables.LoadSceneAsync(tile.Reference.SceneAddress, LoadSceneMode.Additive, true);
            yield return tile.SceneLease;
            TraceScene("loaded " + tile.Reference.Id + " " + tile.SceneLease.Status);
            if (tile.SceneLease.Status != AsyncOperationStatus.Succeeded)
            {
                Fail("Cannot load authored cell " + tile.Reference.Id + ": " + tile.SceneLease.OperationException);
                tile.AdmissionFinished = true; loading--; yield break;
            }
            var roots = tile.SceneLease.Result.Scene.GetRootGameObjects();
            var cell = roots.SelectMany(r => r.GetComponentsInChildren<EnvironmentCellBehaviour>(true)).SingleOrDefault();
            if (!cell || cell.TileId != tile.Reference.Id)
            {
                Fail("Invalid authored cell root: " + tile.Reference.Id);
                tile.AdmissionFinished = true; loading--; yield break;
            }
            Destroy(tile.Root); tile.Root = cell.gameObject;
            cell.View = View;
            if (!tile.Retiring)
            {
                yield return cell.Initialize();
                TraceScene("initialized " + tile.Reference.Id);
                if (!string.IsNullOrEmpty(cell.LastError) || !cell.Runtime || !cell.Runtime.Ready || cell.Runtime.Errors.Count > 0)
                    Fail("Authored cell behaviour failed: " + tile.Reference.Id + ": " + (cell.LastError ?? (cell.Runtime ? string.Join("; ",cell.Runtime.Errors.Take(10)) : "missing behaviour")));
                tile.Visuals = cell.Bindings.Count(b => b.Visual && b.Target);
                tile.Colliders = tile.Root.GetComponentsInChildren<Collider>(true).Length;
                VisualCount += tile.Visuals; ColliderCount += tile.Colliders;
                tile.Cell = cell;
                tile.Behaviour = cell.Runtime;
                tile.Terrains = tile.Root.GetComponentsInChildren<Terrain>(true);
                tile.Grass = tile.Root.GetComponentsInChildren<FFOne.Runtime.World.WorldTerrainGrassVisibility>(true);
                ApplyTileGraphics(tile);
                tile.Ready = string.IsNullOrEmpty(LastError); PresentedVersion++;
            }
            if (tile.Retiring) tile.Root.SetActive(false);
            tile.AdmissionFinished = true; loading--;
        }
        IEnumerator Retire(Tile tile)
        {
            // The request owns its root until admission observes cancellation.
            while (!tile.AdmissionFinished) yield return null;
            if (tile.SceneRequested)
            {
                if (tile.SceneLease.IsValid())
                {
                    if (tile.SceneLease.Status == AsyncOperationStatus.Succeeded)
                    {
                        tile.SceneUnloading = true;
                        yield return UnloadCellScene(tile.SceneLease);
                    }
                    else Addressables.Release(tile.SceneLease);
                }
                VisualCount -= tile.Visuals; ColliderCount -= tile.Colliders;
                tiles.Remove(tile.Reference.Id);
                yield break;
            }
            if (tile.Root) Destroy(tile.Root);
            tiles.Remove(tile.Reference.Id);
        }
        void RestoreLoadPriority()
        {
            if (previousLoadPriority.HasValue && Application.backgroundLoadingPriority == ThreadPriority.Low)
                Application.backgroundLoadingPriority = previousLoadPriority.Value;
            previousLoadPriority = null;
        }
        void OnDisable() => RestoreLoadPriority();
        void Fail(string error) { LastError = error; Debug.LogError(error); }
        [Conditional("DEBUG")]
        static void TraceScene(string message)
        {
            if (!Application.isEditor && Debug.isDebugBuild && Environment.GetCommandLineArgs().Contains("--world-district-smoke"))
                Debug.Log("WORLD CELL " + message);
        }
        bool quitting;
        void OnApplicationQuit() => quitting = true;
        // The cell owns its embedded collision meshes. Leaving them loaded retains
        // another copy on every visit until a global unused-asset sweep.
        internal static AsyncOperationHandle<SceneInstance> UnloadCellScene(AsyncOperationHandle<SceneInstance> handle) =>
            Addressables.UnloadSceneAsync(handle, UnloadSceneOptions.UnloadAllEmbeddedSceneObjects, autoReleaseHandle: true);

        static void ReleaseScene(AsyncOperationHandle<SceneInstance> handle)
        {
            if (!handle.IsValid()) return;
            if (!handle.IsDone) { handle.Completed += ReleaseScene; return; }
            if (handle.Status == AsyncOperationStatus.Succeeded) UnloadCellScene(handle);
            else Addressables.Release(handle);
        }
        void OnDestroy()
        {
            glow?.Dispose();
            if (worldSky) Destroy(worldSky);
            if (skyInstance) Destroy(skyInstance);
            if (!quitting && worldPipeline && (QualitySettings.renderPipeline == worldPipeline || GetComponent<WorldBenchmark>()?.Running == true))
                QualitySettings.renderPipeline = previousPipeline;
            StopAllCoroutines();
            if (neighborWater) Destroy(neighborWater);
            foreach (var tile in tiles.Values) if (tile.SceneRequested && !tile.SceneUnloading && !quitting) ReleaseScene(tile.SceneLease);
            if (FFOne.Runtime.World.WorldTerrainEnvironment.SamplingTarget == ambienceTarget) FFOne.Runtime.World.WorldTerrainEnvironment.SamplingTarget = null;
        }
    }

    internal sealed class WorldTilePlan
    {
        // Larger than a single capped movement step, including a dash and the capsule.
        internal const float CollisionMarginSquared = 16f * 16f;
        internal readonly List<(WorldTileReference Tile, float Distance)> Required = new(WorldStreamer.MaximumRoots);
        const float CandidateMargin = 64;
        readonly List<WorldTileReference> candidates = new();
        Vector2 candidateCenter;
        float candidateRadius;
        WorldTileReference[] catalog;
        Vector3 anchor;
        int map;
        internal float Radius { get; private set; }

        void CollectCandidates(WorldTileReference[] tiles, Vector3 position, int mapNumber, float radius)
        {
            candidates.Clear();
            candidateCenter = new Vector2(position.x, position.z);
            candidateRadius = Mathf.Max(radius, WorldStreamer.MaximumViewRadius);
            // DistanceSquared includes overflow footprints. Nothing outside this larger
            // disk can enter the view until the anchor has travelled at least the margin.
            float limit = candidateRadius + CandidateMargin;
            (int X, int Z) cell = default;
            if (mapNumber != 0 && !WorldTravelCatalog.Load().Maps.TryGetValue(mapNumber, out cell)) return;
            foreach (var tile in tiles)
            {
                if (mapNumber != 0 && (tile.X != cell.X || tile.Z != cell.Z)) continue;
                if (tile.DistanceSquared(position) <= limit * limit) candidates.Add(tile);
            }
        }

        internal void Refresh(WorldTileReference[] tiles, Vector3 position, int mapNumber, float radius = WorldStreamer.LoadDistance)
        {
            if (tiles == catalog && position.x == anchor.x && position.z == anchor.z && mapNumber == map && radius == Radius) return;
            if (tiles != catalog || mapNumber != map || radius > candidateRadius ||
                (new Vector2(position.x, position.z) - candidateCenter).sqrMagnitude >= CandidateMargin * CandidateMargin)
                CollectCandidates(tiles, position, mapNumber, radius);
            Radius = radius;
            Required.Clear();
            foreach (var tile in candidates)
            {
                float distance = tile.DistanceSquared(position);
                if (distance >= radius * radius) continue;
                int index = Required.Count;
                while (index > 0)
                {
                    var previous = Required[index - 1];
                    if (previous.Distance < distance || previous.Distance == distance &&
                        (previous.Tile.Z < tile.Z || previous.Tile.Z == tile.Z && previous.Tile.X <= tile.X)) break;
                    index--;
                }
                Required.Insert(index, (tile, distance));
            }
            // Overflow footprints can require additional roots. Only drop
            // optional prefetch cells, never suppress a core coverage failure.
            while (Required.Count > WorldStreamer.MaximumRoots &&
                Required[^1].Distance >= WorldStreamer.LoadDistance * WorldStreamer.LoadDistance)
                Required.RemoveAt(Required.Count - 1);
            catalog = tiles;
            anchor = position;
            map = mapNumber;
        }
    }
}
