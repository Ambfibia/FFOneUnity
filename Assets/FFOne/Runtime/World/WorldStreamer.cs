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
            internal WorldBehaviour Behaviour;
            internal Terrain[] Terrains;
            internal FFOne.Runtime.World.WorldTerrainGrassVisibility[] Grass;
        }
        public const float LoadDistance = 356, UnloadDistance = 420;
        public const int MaximumRoots = 9;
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
            plan.Refresh(Catalog.Tiles, Anchor, MapNumber);
            bool covered = false;
            foreach (var target in plan.Required)
            {
                if (movement && target.Distance > WorldTilePlan.CollisionMarginSquared) break;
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
            ApplyResidentGraphics();
        }

        void ApplyResidentGraphics()
        {
            if (!View) return;
            float distance = requestedHorizon;
            View.farClipPlane = distance > WorldObjectRange.DefaultHorizon ? distance : GameplayHorizon(visibility);
            foreach (var tile in tiles.Values)
                if (tile.Ready && !tile.Retiring && tile.Root) ApplyTileGraphics(tile);
        }

        void ApplyTileGraphics(Tile tile)
        {
            if (tile.Behaviour) tile.Behaviour.ParticleQuality = particleQuality;
            foreach (var grass in tile.Grass)
                if (grass) grass.Configure(View, vegetation);
            foreach (var terrain in tile.Terrains)
                if (terrain) terrain.drawTreesAndFoliage = vegetation;
            if (View) WorldObjectRange.SetHorizon(tile.Root.transform, View.farClipPlane, visibility);
        }

        public bool TilePresented(string id) => tiles.TryGetValue(id, out var tile) && tile.Ready && !tile.Retiring;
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
            if (!initialized || !Catalog || !string.IsNullOrEmpty(LastError)) return;
            neighborWater.Tick();
            if (!string.IsNullOrEmpty(neighborWater.Error)) { Fail(neighborWater.Error); return; }
            ambienceTarget.position = Anchor;
            UpdateWorldSky();
            Shader.SetGlobalFloat("_FFWorldElapsedSeconds", WorldSimulationClock.Seconds);
            plan.Refresh(Catalog.Tiles, Anchor, MapNumber);
            if (plan.Required.Count > MaximumRoots)
            {
                Fail($"World catalog requires {plan.Required.Count} simultaneous cells at {Anchor}, limit {MaximumRoots}.");
                return;
            }

            retiring.Clear();
            bool unloading = false;
            Tile spare = null;
            float farthest = 0;
            foreach (var tile in tiles.Values)
            {
                if (tile.Retiring) { unloading = true; continue; }
                float distance = tile.Reference.DistanceSquared(Anchor);
                if (!Includes(tile.Reference) || distance > UnloadDistance * UnloadDistance)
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
            if (unloading || retiring.Count != 0 || loading >= 2 || tiles.Count >= MaximumRoots || candidate == null) return;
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
                    { tile.SceneUnloading = true; yield return Addressables.UnloadSceneAsync(tile.SceneLease, true); }
                    else Addressables.Release(tile.SceneLease);
                }
                VisualCount -= tile.Visuals; ColliderCount -= tile.Colliders;
                tiles.Remove(tile.Reference.Id);
                yield break;
            }
            if (tile.Root) Destroy(tile.Root);
            tiles.Remove(tile.Reference.Id);
        }
        void Fail(string error) { LastError = error; Debug.LogError(error); }
        [Conditional("DEBUG")]
        static void TraceScene(string message)
        {
            if (!Application.isEditor && Debug.isDebugBuild && Environment.GetCommandLineArgs().Contains("--world-district-smoke"))
                Debug.Log("WORLD CELL " + message);
        }
        bool quitting;
        void OnApplicationQuit() => quitting = true;
        static void ReleaseScene(AsyncOperationHandle<SceneInstance> handle)
        {
            if (!handle.IsValid()) return;
            if (!handle.IsDone) { handle.Completed += ReleaseScene; return; }
            if (handle.Status == AsyncOperationStatus.Succeeded) Addressables.UnloadSceneAsync(handle, true);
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
        WorldTileReference[] catalog;
        Vector3 anchor;
        int map;

        internal void Refresh(WorldTileReference[] tiles, Vector3 position, int mapNumber)
        {
            if (tiles == catalog && position.x == anchor.x && position.z == anchor.z && mapNumber == map) return;
            Required.Clear();
            (int X, int Z) cell = default;
            bool valid = mapNumber == 0 || WorldTravelCatalog.Load().Maps.TryGetValue(mapNumber, out cell);
            foreach (var tile in tiles)
            {
                if (!valid || mapNumber != 0 && (tile.X != cell.X || tile.Z != cell.Z)) continue;
                float distance = tile.DistanceSquared(position);
                if (distance >= WorldStreamer.LoadDistance * WorldStreamer.LoadDistance) continue;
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
            catalog = tiles;
            anchor = position;
            map = mapNumber;
        }
    }
}
