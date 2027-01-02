using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Tutorial;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;

namespace FFOne.World
{
    [DefaultExecutionOrder(-10000)]
    [RequireComponent(typeof(WorldNeighborWater))]
    public sealed class WorldStreamer : MonoBehaviour
    {
        // The lease only tracks readiness. Each enabled component owns its
        // registration and does its own work in the Unity player loop.
        internal sealed class CellPreparation
        {
            internal readonly WorldStreamer Stream;
            internal int Pending { get; private set; }
            internal Exception Error { get; private set; }
            int activationFrame = -1;

            internal CellPreparation(WorldStreamer stream) => Stream = stream;

            internal void Register()
            {
                if (activationFrame < 0) activationFrame = Time.frameCount;
                Pending++;
            }

            internal void Unregister(Exception error = null)
            {
                Error ??= error;
                Pending--;
            }

            internal bool TryBegin() => Error == null && Time.frameCount != activationFrame && Stream.TryBeginScenePreparation();
        }

        sealed class Tile
        {
            internal WorldTileReference Reference, Source;
            internal CellPreparation Preparation;
            internal Scene Scene;
            internal GameObject[] Roots = Array.Empty<GameObject>();
            internal AsyncOperationHandle<SceneInstance> SceneLease;
            internal bool SceneRequested, SceneUnloading;
            internal bool Ready, Retiring;
            internal bool AdmissionFinished;
            internal int Visuals, Colliders;
            internal Terrain Terrain;
            internal Texture2D RoadEdges;
            internal SurfaceInfection Surface;

            internal void Deactivate()
            {
                foreach (var root in Roots)
                    if (root) root.SetActive(false);
                ReleaseRoadEdges();
            }

            internal void ReleaseRoadEdges()
            {
                if (RoadEdges) CoreUtils.Destroy(RoadEdges);
                RoadEdges = null;
            }

            internal void ReleaseScene(AsyncOperationHandle<SceneInstance> handle)
            {
                if (!handle.IsValid()) return;
                if (!handle.IsDone) { handle.Completed += ReleaseScene; return; }
                if (handle.Status != AsyncOperationStatus.Succeeded)
                {
                    Addressables.Release(handle);
                    return;
                }
                // A destroyed streamer can still have a scene waiting for activation.
                if (Roots.Length == 0 && handle.Result.Scene.isLoaded)
                    Roots = handle.Result.Scene.GetRootGameObjects();
                Deactivate();
                UnloadCellScene(handle);
            }
        }
        public const float LoadDistance = 356, UnloadDistance = 420;
        internal const float MaximumViewRadius = 496;
        const float PrefetchMargin = LoadDistance - WorldObjectRange.DefaultHorizon;
        const float MaximumTerrainDistance = MaximumViewRadius - PrefetchMargin;
        // The benchmark's historical "roots" counter measures resident cells.
        public const int MaximumRoots = 9;

        // Tile distance is radial. Camera culling uses eye depth, so the far
        // corners on wide displays reach well past the centre of the frustum.
        static float CornerScale(float verticalFov, float aspect)
        {
            float halfWidth = Mathf.Tan(verticalFov * Mathf.Deg2Rad * .5f) * aspect;
            return Mathf.Sqrt(1 + halfWidth * halfWidth);
        }

        internal static float TileRadius(float far, float verticalFov, float aspect) =>
            Mathf.Clamp(far * CornerScale(verticalFov, aspect) + PrefetchMargin, LoadDistance, MaximumViewRadius);

        // Keep the low presets, isolated instances and cinematic camera cuts intact.
        // Above low visibility, use the rest of the nine-cell budget for the skyline.
        internal float TerrainHorizon
        {
            get
            {
                if (!View) return WorldObjectRange.DefaultHorizon;
                float far = View.farClipPlane;
                if (MapNumber != 0 || View.orthographic || far > WorldObjectRange.DefaultHorizon) return far;
                float extension = Mathf.InverseLerp(WorldCameraProjection.GameplayHorizon(2.5f),
                    WorldObjectRange.DefaultHorizon, far);
                return far + extension * (MaximumTerrainDistance - WorldObjectRange.DefaultHorizon);
            }
        }

        // Fade the last patches at the screen edges before a neighbouring cell
        // can enter view. Never shorten the original view on ultrawide displays.
        internal float FogHorizon
        {
            get
            {
                float far = TerrainHorizon;
                if (!View || far <= View.farClipPlane) return far;
                float covered = MaximumTerrainDistance / CornerScale(View.fieldOfView, View.aspect);
                return Mathf.Clamp(covered, View.farClipPlane, far);
            }
        }

        float ViewRadius => MapNumber == 0 && View
            ? TileRadius(TerrainHorizon, View.fieldOfView, View.aspect) : LoadDistance;
        // Awake runs before the Addressables completion callback. The pending request
        // supplies the view until the exact additive scene is available.
        static readonly List<WorldStreamer> active = new();

        void OnEnable()
        {
            active.Add(this);
            lifetime = new System.Threading.CancellationTokenSource();
            plan = new WorldTilePlan();
            LastError = null;
            MaximumObservedRoots = 0;
            StartCoroutine(LoadPipeline());
        }

        internal static WorldStreamer ForScene(Scene scene) => PreparationFor(scene)?.Stream;

        internal static CellPreparation PreparationFor(Scene scene)
        {
            string id = WorldTileReference.SceneId(scene.name);
            CellPreparation pending = null;
            foreach (var stream in active)
            {
                foreach (var tile in stream.tiles.Values)
                {
                    if (tile.Scene != default)
                    {
                        if (tile.Scene == scene) return tile.Preparation;
                    }
                    else if (tile.Source.Id == id) pending = tile.Preparation;
                }
            }
            return pending;
        }

        internal static Camera ViewFor(Scene scene)
        {
            var stream = ForScene(scene);
            return stream && stream.View ? stream.View : Camera.main;
        }

        internal int ParticleQuality => particleQuality;
        internal float Visibility => visibility;
        internal IEnumerable<Scene> PresentedScenes => tiles.Values
            .Where(tile => tile.Ready && !tile.Retiring && tile.Scene.isLoaded).Select(tile => tile.Scene);
        internal bool Tutorial { get; set; }
        internal bool WindEnabled { get; set; }

        public Camera View;
        [SerializeField] internal Material terrainMaterial;
        [SerializeField] internal Light sun;
        Quaternion authoredRotation;
        float authoredStrength;
        LightShadows authoredShadows;
        bool sunInUse;

        internal void SetSun(Camera camera, WorldDaylight daylight, LightShadows shadows)
        {
            if (!sun || View != camera) return;
            if (!sunInUse)
            {
                authoredRotation = sun.transform.rotation;
                authoredStrength = sun.shadowStrength;
                authoredShadows = sun.shadows;
                sunInUse = true;
            }
            bool day = daylight.Active && daylight.Day;
            var rotation = day && daylight.Shadow != Vector3.zero
                ? Quaternion.LookRotation(-daylight.Shadow) : authoredRotation;
            float strength = day ? authoredStrength * Mathf.SmoothStep(0, 1, daylight.Sun.y * 12) : authoredStrength;
            if (daylight.Active && !daylight.Day) shadows = LightShadows.None;
            if (!sun.transform.rotation.Equals(rotation)) sun.transform.rotation = rotation;
            if (sun.shadowStrength != strength) sun.shadowStrength = strength;
            if (sun.shadows != shadows) sun.shadows = shadows;
        }

        internal void ReleaseSun(Camera camera)
        {
            if (!sunInUse || View && View != camera) return;
            sunInUse = false;
            if (!sun) return;
            sun.shadows = authoredShadows;
            sun.shadowStrength = authoredStrength;
            sun.transform.rotation = authoredRotation;
        }

        public Vector3 Anchor;
        internal Transform DetachedView { get; set; }
        internal Vector3 ViewAnchor => DetachedView ? DetachedView.position : Anchor;
        public bool Optimized = true;
        public bool NeighborhoodOnly;
        Vector2Int districtCenter;

        void Awake()
        {
            districtCenter = WorldTileReference.Grid(Anchor);
            neighborWater = GetComponent<WorldNeighborWater>();
        }

        public int MapNumber;

        bool InDistrict(int x, int z) => !NeighborhoodOnly ||
            Math.Abs(x - districtCenter.x) <= 1 && Math.Abs(z - districtCenter.y) <= 1;

        internal bool AllowsWater(int x, int z)
        {
            if (MapNumber != 0 || (uint)x >= WorldTileReference.GridSize || (uint)z >= WorldTileReference.GridSize)
                return false;
            // During the lesson WorldNeighborWater reads the original eight neighbours
            // and rotates them. The square always supplies its own water.
            if (WorldTileReference.IsTutorialOnly(x, z)) return Tutorial && (x != 1 || z != 1);
            return InDistrict(x, z) && (!Tutorial || !TutorialScenery.Replaces(x, z));
        }

        internal bool Includes(int x, int z)
        {
            if (!InDistrict(x, z)) return false;
            if (Tutorial) return Math.Abs(x - TutorialScenery.SquareX) <= 1 &&
                Math.Abs(z - TutorialScenery.SquareZ) <= 1;
            if (MapNumber == 0) return !WorldTileReference.IsTutorialOnly(x, z);
            return WorldTravelCatalog.Load().Maps.TryGetValue(MapNumber, out var cell) && x == cell.X && z == cell.Z;
        }

        public bool Includes(WorldTileReference tile) => Includes(tile.X, tile.Z);
        public WorldTileReference[] AvailableTiles() => WorldTileReference.All().Where(Includes).ToArray();

        public string LastError { get; private set; }
        public int ResidentTiles => tiles.Count;
        public int PendingTiles => tiles.Values.Count(t => !t.Ready || t.Retiring);
        public int PendingSceneLoads => tiles.Values.Count(t => t.SceneRequested && t.SceneLease.IsValid() && !t.SceneLease.IsDone);
        // All incoming cells share one window per frame, including the two
        // parallel loads at entry or after a teleport.
        const double PreparationSeconds = .002;
        int preparationFrame = -1;
        double preparationDeadline;

        bool TryBeginScenePreparation()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            if (preparationFrame != Time.frameCount)
            {
                preparationFrame = Time.frameCount;
                preparationDeadline = now + PreparationSeconds;
            }
            return now < preparationDeadline;
        }

        public int VisualCount { get; private set; }
        public int ColliderCount { get; private set; }
        public int MaximumObservedRoots { get; private set; }
        public string[] LoadedTileIds => tiles.Values.Where(t => t.Ready && !t.Retiring).Select(t => t.Reference.Id).OrderBy(id => id).ToArray();
        public string[] LoadedSceneTileIds => PresentedScenes.Select(scene => WorldTileReference.SceneId(scene.name)).OrderBy(id => id).ToArray();
        bool EnvironmentReady => initialized && string.IsNullOrEmpty(LastError) &&
            (neighborWater == null || neighborWater.Ready);
        public bool IsReady => EnvironmentReady && ViewTilesReady(fullView: false);
        // A teleport must also cover the far corners of a wide camera frustum.
        internal bool DestinationReady => EnvironmentReady && ViewTilesReady(fullView: true);

        // Entry waits for the full horizon. A distant load or retirement must not freeze
        // a running player. Check both sides of a cell border.
        internal bool CanMove => CollisionAreaReady(WorldTilePlan.CollisionMargin);

        WorldTilePlan plan;
        readonly List<Tile> retiring = new(MaximumRoots);

        bool ViewTilesReady(bool fullView)
        {
            plan.Refresh(this, ViewRadius);
            if (View && TerrainHorizon > View.farClipPlane) fullView = true;
            bool covered = false;
            foreach (var target in plan.Required)
            {
                if (!fullView && target.Distance >= LoadDistance * LoadDistance) break;
                if (!TilePresented(target.Tile.Id)) return false;
                covered = true;
            }
            return covered;
        }

        internal bool CollisionAreaReady(float radius)
        {
            if (!initialized || !string.IsNullOrEmpty(LastError)) return false;
            plan.Refresh(this, ViewRadius);
            bool covered = false;
            foreach (var target in plan.MotorCells)
            {
                if (target.Distance > radius * radius) break;
                if (!TilePresented(target.Tile.Id)) return false;
                covered = true;
            }
            return covered;
        }

        // Check a single capped physics step. The plan is ordered by distance to
        // Anchor, so a farther cell can be the first one reached by the next step.
        internal bool CanMoveTo(Vector3 next)
        {
            if (!CanMove) return false;
            var grid = WorldTileReference.Grid(next);
            bool covered = false;
            foreach (var (tile, _) in plan.MotorCells)
            {
                if (tile.DistanceSquared(next) > WorldTilePlan.CollisionMarginSquared) continue;
                if (!TilePresented(tile.Id)) return false;
                if (tile.X == grid.x && tile.Z == grid.y) covered = true;
            }
            return covered;
        }

        WorldNeighborWater neighborWater;
        public int NeighborWaterVisuals => neighborWater ? neighborWater.VisualCount : 0;
        public int PresentedVersion { get; private set; }
        float visibility = 5;
        int particleQuality = 2;
        bool vegetation = true;

        internal void ApplyGraphics(Newtonsoft.Json.Linq.JToken graphics)
        {
            if (graphics == null) return;
            upscaling.Configure((int?)graphics["upscaler"] ?? 0, (int?)graphics["upscale_preset"] ?? 1);
            int quality = (int?)graphics["shadow"] ?? 2;
            if (quality != shadowQuality)
            {
                shadowQuality = quality;
                ApplyShadowQuality();
            }
            visibility = Mathf.Clamp((float?)graphics["visibility"] ?? 5, 0, 10);
            vegetation = (bool?)graphics["vegetation"] ?? true;
            particleQuality = Mathf.Clamp((int?)graphics["particles"] ?? 2, 0, 3);
            foreach (var tile in tiles.Values)
                if (tile.Ready && !tile.Retiring) ApplyTileGraphics(tile);
        }

        void ApplyTileGraphics(Tile tile)
        {
            if (tile.Terrain) tile.Terrain.drawTreesAndFoliage = vegetation;
        }

        public bool TilePresented(string id) => tiles.TryGetValue(id, out var tile) && tile.Ready && !tile.Retiring;
        readonly WorldCastBuffer floorHits = new();

        internal static bool UnevenVehicleContact(RaycastHit center, RaycastHit sample)
        {
            // Equal normals can still describe separate steps. Test distance
            // to the centre plane so a smooth incline never counts as a bump.
            return Vector3.Dot(center.normal, sample.normal) < .9998f ||
                Mathf.Abs(Vector3.Dot(center.normal, sample.point - center.point)) > .03f;
        }

        internal bool UnevenVehicleFloor(RaycastHit contact, Vector3 heading)
        {
            bool Uneven(Vector3 offset) => TryVehicleFloor(contact.point + offset, out var sample) &&
                UnevenVehicleContact(contact, sample);
            var forward = heading * .55f;
            var right = Vector3.Cross(Vector3.up, heading) * .3f;
            return Uneven(forward) || Uneven(-forward) || Uneven(right) || Uneven(-right);
        }

        internal Vector3 VehicleGroundNormal(Vector3 position) =>
            TryVehicleFloor(position, out var contact) ? contact.normal : Vector3.up;

        internal bool TryVehicleFloor(Vector3 position, out RaycastHit contact)
        {
            // The old layer mask excluded actors. Only the active world's authored
            // colliders should tilt the rider, never another player or a trigger.
            var ray = new Ray(position + Vector3.up * 2f, Vector3.down);
            foreach (var hit in floorHits.Ray(ray, 4f, QueryTriggerInteraction.Ignore, sorted: true))
            {
                if (hit.distance <= 0 || !Owns(hit.collider)) continue;
                contact = hit;
                return true;
            }
            contact = default;
            return false;
        }

        // Packet heights are rounded independently of the collision mesh. Treat a
        // shallow step above the packet as ground, but never a low overhead deck.
        const float NpcStep = .25f;

        internal float? NpcFloor(Vector3 position, float height)
        {
            var ray = new Ray(position + Vector3.up * height, Vector3.down);
            float? floor = null;
            foreach (var hit in floorHits.Ray(ray, height + 10, QueryTriggerInteraction.Ignore))
            {
                if (hit.collider is not (MeshCollider or TerrainCollider) || !Owns(hit.collider)) continue;
                // A trunk or a steep side of a prop can intersect the ray above
                // the ground. Terrain itself still supports creatures on slopes.
                if (hit.collider is MeshCollider && hit.normal.y < .5f) continue;
                if (!floor.HasValue || hit.point.y > floor.Value) floor = hit.point.y;
            }
            return floor ?? IsolatedNpcTerrain(position, 25);
        }

        // Some authored altitudes refer to terrain before a district was reshaped.
        // Only recover across large gaps if there is a single unambiguous terrain
        // surface. A mesh, including a bridge or liquid, rules out this fallback.
        float? IsolatedNpcTerrain(Vector3 position, float depth)
        {
            const float rise = 5;
            var ray = new Ray(position + Vector3.up * rise, Vector3.down);
            float? terrain = null;
            foreach (var hit in floorHits.Ray(ray, rise + depth, QueryTriggerInteraction.Ignore))
            {
                if (!Owns(hit.collider)) continue;
                if (hit.collider is not TerrainCollider || terrain.HasValue) return null;
                terrain = hit.point.y;
            }
            return terrain;
        }

        internal float? StandingNpcFloor(Vector3 position, float height, bool vehicle = false, bool summoned = false,
            float? previousFloor = null)
        {
            // A speaker's spawn can be slightly underground. Prefer nearby
            // support below the feet to a low canopy, and never climb a storey.
            float rise = Mathf.Min(height * .5f, 1f);
            float reach = vehicle ? height : height * .5f + NpcStep;
            // Some overworld spawns carry the altitude of an adjacent deck.
            // Look farther down for decks. A larger correction onto terrain
            // requires a separate check for intervening structures below.
            float depth = summoned || !vehicle && MapNumber == 0 ? Mathf.Max(reach, 10f) : reach;
            var ray = new Ray(position + Vector3.up * rise, Vector3.down);
            float? above = null;
            Collider platform = null;
            foreach (var hit in floorHits.Ray(ray, rise + depth, QueryTriggerInteraction.Ignore, sorted: true))
            {
                if (hit.normal.y < .5f || hit.collider is not (MeshCollider or TerrainCollider) || !Owns(hit.collider)) continue;
                // A gate base or sidewalk can cover terrain even when both
                // surfaces are above the packet. A canopy has clearance below.
                if (platform && above.Value - hit.point.y <= rise && platform.bounds.min.y <= hit.point.y + .05f)
                    return above;
                float drop = position.y - hit.point.y;
                if (drop < -NpcStep)
                {
                    above = hit.point.y;
                    platform = hit.collider is MeshCollider && hit.normal.y >= .85f &&
                        hit.collider.gameObject.layer is not (SurfaceInfection.WaterLayer or SurfaceInfection.FusionMatterLayer)
                        ? hit.collider : null;
                    continue;
                }
                if (summoned || drop <= reach) return hit.point.y;
                if (above.HasValue) return above;
                if (drop <= height || hit.collider is MeshCollider) return hit.point.y;
                break;
            }
            if (above.HasValue || vehicle) return above;
            var recovered = IsolatedNpcTerrain(position, 5);
            // After initial placement a loaded floor can change or disappear.
            // Don't transfer an already supported speaker to a different storey.
            if (recovered.HasValue && previousFloor.HasValue &&
                Mathf.Abs(previousFloor.Value - recovered.Value) > NpcStep) return null;
            return recovered;
        }

        internal SurfaceInfection SurfaceAt(Vector3 point)
        {
            foreach (var tile in tiles.Values)
                if (tile.Ready && !tile.Retiring && tile.Terrain && tile.Surface.Contains(point))
                    return tile.Surface;
            return null;
        }

        public bool Owns(Collider collider) => collider && Owns(collider.transform);

        internal bool Owns(Transform target)
        {
            if (!target) return false;
            var scene = target.gameObject.scene;
            foreach (var tile in tiles.Values)
                if (tile.Ready && !tile.Retiring && tile.Scene == scene) return true;
            return false;
        }

        readonly Dictionary<string, Tile> tiles = new Dictionary<string, Tile>();
        int loading;
        ThreadPriority? previousLoadPriority;
        System.Threading.CancellationTokenSource lifetime;
        bool initialized;
        RenderPipelineAsset previousPipeline;
        UniversalRenderPipelineAsset worldPipeline, pipelineSource;
        GeneratedRenderResources pipelineOwner;
        readonly List<UpscalerOptions> clonedOptions = new();
        WorldUpscaling upscaling = new();
        int shadowQuality = 2;
        internal LightShadows ShadowMode => shadowQuality switch
        {
            0 => LightShadows.None,
            1 => LightShadows.Hard,
            _ => LightShadows.Soft
        };

        internal int ApplyUpscaling(Camera camera) =>
            worldPipeline && camera == View ? upscaling.Apply(camera, worldPipeline, pipelineSource) : 0;

        ContentAssets.Request pipelineRequest, poisonRequest;

        IEnumerator LoadPipeline()
        {
            pipelineRequest = ContentAssets.AcquireAsync<RenderPipelineAsset>("World/RenderPipeline");
            poisonRequest = ContentAssets.AcquireAsync<Texture2D>(SurfaceInfection.PoisonTexture);
            yield return pipelineRequest;
            yield return poisonRequest;
            if (pipelineRequest.asset is UniversalRenderPipelineAsset source) UsePipeline(source);
            initialized = true;
        }

        internal void UsePipeline(UniversalRenderPipelineAsset source)
        {
            if (worldPipeline && source == worldPipeline) return;
            ClearPipeline();
            previousPipeline = QualitySettings.renderPipeline;
            pipelineSource = source;
            if (!pipelineOwner) pipelineOwner = GeneratedRenderResources.For(gameObject);
            pipelineOwner.Destroyed += ClearPipeline;
            try
            {
                worldPipeline = Instantiate(source);
                // Keep a separate list of the options we actually cloned. The
                // pipeline can still reference original sub-assets during a failed setup.
                var options = worldPipeline.upscalerOptions;
                for (int i = 0; i < options.Count; i++)
                {
                    if (!options[i]) continue;
                    var copy = Instantiate(options[i]);
                    clonedOptions.Add(copy);
                    options[i] = copy;
                }
                ApplyShadowQuality();
                QualitySettings.renderPipeline = worldPipeline;
            }
            catch
            {
                ClearPipeline();
                throw;
            }
        }

        void ClearPipeline()
        {
            if (pipelineOwner) pipelineOwner.Destroyed -= ClearPipeline;
            if (!quitting && worldPipeline && (QualitySettings.renderPipeline == worldPipeline ||
                this && TryGetComponent<WorldBenchmark>(out var benchmark) && benchmark.Running))
                QualitySettings.renderPipeline = previousPipeline;
            foreach (var option in clonedOptions) CoreUtils.Destroy(option);
            clonedOptions.Clear();
            if (worldPipeline) CoreUtils.Destroy(worldPipeline);
            previousPipeline = worldPipeline = pipelineSource = null;
        }

        internal void ReleasePipeline()
        {
            ClearPipeline();
            upscaling = new WorldUpscaling();
            shadowQuality = 2;
        }

        // URP allocates the shadow atlas before renderer features run. Configure
        // the world's own pipeline once, including preferences set during loading.
        void ApplyShadowQuality()
        {
            if (!worldPipeline) return;
            (int resolution, int cascades, float distance) = shadowQuality switch
            {
                1 => (1024, 2, 30f),
                3 => (4096, 4, 80f),
                _ => (2048, 4, 50f)
            };
            worldPipeline.mainLightShadowmapResolution = resolution;
            worldPipeline.shadowCascadeCount = cascades;
            worldPipeline.shadowDistance = distance;
        }

        void Update()
        {
            WorldSimulationClock.Advance();
            if (previousLoadPriority.HasValue && (loading == 0 || !CanMove)) RestoreLoadPriority();
            if (!initialized || !string.IsNullOrEmpty(LastError)) return;
            if (!string.IsNullOrEmpty(neighborWater.Error)) { Fail(neighborWater.Error); return; }
            Shader.SetGlobalFloat("_FFWorldElapsedSeconds", WorldSimulationClock.Seconds);
            plan.Refresh(this, ViewRadius);
            if (plan.Required.Count > MaximumRoots)
            {
                Fail($"World streaming requires {plan.Required.Count} simultaneous cells at {Anchor}, limit {MaximumRoots}.");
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
                float distance = tile.Reference.DistanceSquared(ViewAnchor);
                if (DetachedView && plan.Contains(tile.Reference)) continue;
                if (!Includes(tile.Reference) || distance > retireDistance * retireDistance)
                    retiring.Add(tile);
                else if ((DetachedView || distance >= LoadDistance * LoadDistance) && (spare == null || distance > farthest))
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
                StartCoroutine(Retire(tile));
            if (unloading || retiring.Count != 0 || tiles.Count >= MaximumRoots || candidate == null) return;
            // Keep the entry/teleport path parallel. At a traversable border, avoid
            // activating two additive scenes in the same frame.
            if (loading >= 2 || loading > 0 && CanMove) return;
            // Distances, readiness and retirement use the occupied grid cell. Only
            // the Addressables lease and scene identity depend on the chapter.
            var pending = new Tile
            {
                Reference = candidate,
                Source = Tutorial ? TutorialScenery.Source(candidate) : candidate,
                Preparation = new CellPreparation(this)
            };
            tiles.Add(candidate.Id, pending);
            loading++;
            MaximumObservedRoots = Mathf.Max(MaximumObservedRoots, tiles.Count);
            _ = AdmitAsync(pending);
        }

        async Task AdmitAsync(Tile tile)
        {
            string id = tile.Source.Id;
            var cancellation = lifetime.Token;
            try
            {
                TraceScene("request " + id);
                if (CanMove)
                {
                    await tile.Source.PrefetchSceneAsync(cancellation);
                    if (tile.Retiring || cancellation.IsCancellationRequested) return;
                }
                // Keep scene integration cheap during background loads at a traversable border.
                if (CanMove && !previousLoadPriority.HasValue && Application.backgroundLoadingPriority != ThreadPriority.Low)
                {
                    previousLoadPriority = Application.backgroundLoadingPriority;
                    Application.backgroundLoadingPriority = ThreadPriority.Low;
                }

                tile.SceneLease = Addressables.LoadSceneAsync(tile.Source.SceneAddress, LoadSceneMode.Additive, true);
                tile.SceneRequested = true;
                // The tile retains its handle until UnloadAllEmbeddedSceneObjects, even on cancellation.
                var instance = await tile.SceneLease.Task;
                if (cancellation.IsCancellationRequested) return;
                TraceScene("loaded " + id + " " + tile.SceneLease.Status);
                if (tile.SceneLease.Status != AsyncOperationStatus.Succeeded)
                    throw new InvalidOperationException("Cannot load authored cell " + id, tile.SceneLease.OperationException);

                tile.Scene = instance.Scene;
                tile.Roots = tile.Scene.GetRootGameObjects();
                if (tile.Retiring)
                {
                    tile.Deactivate();
                    return;
                }

                if (WorldTileReference.SceneId(tile.Scene.name) != id)
                    throw new InvalidOperationException($"Expected authored scene {id}, loaded {tile.Scene.name}.");
                if (!tile.Roots.Any(root => root.activeInHierarchy))
                    throw new InvalidOperationException($"Authored scene {id} has no active roots ({tile.Roots.Length} total).");

                // The terrain is already visible while the scenery prepares. Use world
                // fog from the first frame instead of showing the scene's default material.
                PrepareTerrain(tile);
                // Allow Start and rig parenting to finish before counting each
                // root. A model moving between roots must only be counted once.
                if (!await WaitForGeometryAsync(tile, cancellation)) return;
                await MeasureGeometryAsync(tile, cancellation);
                if (tile.Retiring || cancellation.IsCancellationRequested) return;
                TraceScene("activated " + id);
                Present(tile);
            }
            catch (Exception error)
            {
                if (tile.Retiring || cancellation.IsCancellationRequested) return;
                Fail($"World cell {id}: {error}");
                StartCoroutine(Retire(tile));
            }
            finally
            {
                tile.AdmissionFinished = true;
                if (!cancellation.IsCancellationRequested) loading--;
            }
        }

        void PrepareTerrain(Tile tile)
        {
            tile.Terrain = tile.Scene.RequireRootTerrain(tile.Roots, out var ground);
            if (terrainMaterial)
            {
                tile.Terrain.materialTemplate = terrainMaterial;
                tile.RoadEdges = GroundControl.Bind(tile.Terrain);
            }
            // TerrainLit is packed separately from the scenes. A material built without
            // instancing can lack the instanced pass even when the terrain requests it.
            var material = tile.Terrain.materialTemplate;
            if (!Application.isEditor && tile.Terrain.drawInstanced && material && !material.enableInstancing)
                tile.Terrain.drawInstanced = false;
            tile.Surface = new SurfaceInfection(tile.Terrain, ground, poisonRequest.asset as Texture2D);
        }

        async Awaitable<bool> WaitForGeometryAsync(Tile tile, System.Threading.CancellationToken cancellation)
        {
            do
            {
                await Awaitable.NextFrameAsync(cancellation);
                if (tile.Retiring || cancellation.IsCancellationRequested) return false;
                if (tile.Preparation.Error != null)
                    throw new InvalidOperationException("Failed to prepare " + tile.Source.Id, tile.Preparation.Error);
            }
            while (tile.Preparation.Pending != 0 || !TryBeginScenePreparation());
            return true;
        }

        async Awaitable MeasureGeometryAsync(Tile tile, System.Threading.CancellationToken cancellation)
        {
            using var rendererPool = UnityEngine.Pool.ListPool<Renderer>.Get(out var renderers);
            using var colliderPool = UnityEngine.Pool.ListPool<Collider>.Get(out var colliders);
            foreach (var root in tile.Roots)
            {
                if (!TryBeginScenePreparation() && !await WaitForGeometryAsync(tile, cancellation)) return;
                root.GetComponentsInChildren(true, renderers);
                foreach (var renderer in renderers)
                {
                    if (!TryBeginScenePreparation() && !await WaitForGeometryAsync(tile, cancellation)) return;
                    if (renderer is MeshRenderer or SkinnedMeshRenderer) tile.Visuals++;
                }
                if (!TryBeginScenePreparation() && !await WaitForGeometryAsync(tile, cancellation)) return;
                root.GetComponentsInChildren(true, colliders);
                foreach (var collider in colliders)
                {
                    if (!TryBeginScenePreparation() && !await WaitForGeometryAsync(tile, cancellation)) return;
                    if (!collider || collider.isTrigger) continue;
                    tile.Colliders++;
                    tile.Surface.Include(collider);
                }
            }
        }

        void Present(Tile tile)
        {
            ApplyTileGraphics(tile);
            VisualCount += tile.Visuals;
            ColliderCount += tile.Colliders;
            tile.Ready = true;
            PresentedVersion++;
        }

        IEnumerator Retire(Tile tile)
        {
            tile.Retiring = true;
            if (tile.Ready)
            {
                VisualCount -= tile.Visuals;
                ColliderCount -= tile.Colliders;
            }
            PresentedVersion++;
            tile.Deactivate();

            // A pending request deactivates the new roots when activation finishes.
            while (!tile.AdmissionFinished) yield return null;
            if (tile.SceneRequested && tile.SceneLease.IsValid())
            {
                if (tile.SceneLease.Status == AsyncOperationStatus.Succeeded)
                {
                    tile.SceneUnloading = true;
                    yield return UnloadCellScene(tile.SceneLease);
                }
                else Addressables.Release(tile.SceneLease);
            }
            tiles.Remove(tile.Reference.Id);
        }

        void RestoreLoadPriority()
        {
            if (previousLoadPriority.HasValue && Application.backgroundLoadingPriority == ThreadPriority.Low)
                Application.backgroundLoadingPriority = previousLoadPriority.Value;
            previousLoadPriority = null;
        }
        void OnDisable()
        {
            ReleaseSun(View);
            DetachedView = null;
            active.Remove(this);
            // The same scene object is used again after leaving a character or
            // completing the tutorial. A pending activation still owns its handle.
            initialized = false;
            lifetime.Cancel();
            lifetime.Dispose();
            lifetime = null;
            StopAllCoroutines();
            RestoreLoadPriority();
            ReleasePipeline();
            pipelineRequest?.Dispose(); pipelineRequest = null;
            poisonRequest?.Dispose(); poisonRequest = null;
            foreach (var tile in tiles.Values)
            {
                tile.ReleaseRoadEdges();
                if (!quitting && tile.SceneRequested && !tile.SceneUnloading) tile.ReleaseScene(tile.SceneLease);
            }
            tiles.Clear();
            retiring.Clear();
            loading = VisualCount = ColliderCount = 0;
            PresentedVersion++;
            visibility = 5;
            particleQuality = 2;
            vegetation = true;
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
        // The cell owns its embedded collision meshes. Leaving them loaded retains
        // another copy on every visit until a global unused-asset sweep.
        internal static AsyncOperationHandle<SceneInstance> UnloadCellScene(AsyncOperationHandle<SceneInstance> handle) =>
            Addressables.UnloadSceneAsync(handle, UnloadSceneOptions.UnloadAllEmbeddedSceneObjects, autoReleaseHandle: true);
    }

    internal sealed class WorldTilePlan
    {
        // Larger than a single capped movement step, including a dash and the capsule.
        internal const float CollisionMargin = 16f;
        internal const float CollisionMarginSquared = CollisionMargin * CollisionMargin;
        internal readonly List<(WorldTileReference Tile, float Distance)> Required = new(WorldStreamer.MaximumRoots);
        readonly List<WorldTileReference> candidates = new(WorldStreamer.MaximumRoots);
        Vector2Int center;
        Vector3 anchor;
        int map;
        bool initialized;
        internal float Radius { get; private set; }
        WorldTilePlan motor;
        internal List<(WorldTileReference Tile, float Distance)> MotorCells => motor?.Required ?? Required;

        internal bool Contains(WorldTileReference tile)
        {
            foreach (var target in Required)
                if (target.Tile.Id == tile.Id) return true;
            return false;
        }

        internal void Refresh(WorldStreamer stream, float radius)
        {
            if (!stream.DetachedView)
            {
                if (motor != null) { motor = null; initialized = false; }
                RefreshAt(stream, radius, stream.Anchor);
                return;
            }

            // Reserve collision coverage around the real player even if the camera
            // crosses the map. Only the remaining slots follow the view.
            motor ??= new WorldTilePlan();
            motor.RefreshAt(stream, 32, stream.Anchor);
            RefreshAt(stream, radius, stream.ViewAnchor, rebuild: true);
            for (int i = motor.Required.Count - 1; i >= 0; i--)
            {
                var cell = motor.Required[i];
                for (int j = 0; j < Required.Count; j++)
                    if (Required[j].Tile.Id == cell.Tile.Id) { Required.RemoveAt(j); break; }
                Required.Insert(0, cell);
            }
            if (Required.Count > WorldStreamer.MaximumRoots)
                Required.RemoveRange(WorldStreamer.MaximumRoots, Required.Count - WorldStreamer.MaximumRoots);
        }

        void RefreshAt(WorldStreamer stream, float radius, Vector3 position, bool rebuild = false)
        {
            int mapNumber = stream.MapNumber;
            // The lair extends south of the regular grid. It still belongs
            // to Tech Square, along with the entire route back to the bridge.
            var grid = stream.Tutorial ? new Vector2Int(TutorialScenery.SquareX, TutorialScenery.SquareZ)
                : WorldTileReference.Grid(position);
            if (!initialized || map != mapNumber || grid != center)
            {
                // Both streaming radii fit inside one 512 m cell. Probe at most nine
                // addresses, and only when crossing a boundary or changing maps.
                candidates.Clear();
                for (int x = Math.Max(0, grid.x - 1); x <= Math.Min(WorldTileReference.GridSize - 1, grid.x + 1); x++)
                for (int z = Math.Max(0, grid.y - 1); z <= Math.Min(WorldTileReference.GridSize - 1, grid.y + 1); z++)
                    if (stream.Includes(x, z) && WorldTileReference.Published(x, z))
                    {
                        var cell = WorldTileReference.At(x, z);
                        if (stream.Tutorial) TutorialScenery.FitBounds(cell);
                        candidates.Add(cell);
                    }
                center = grid;
                map = mapNumber;
                initialized = true;
            }
            else if (!rebuild && position.x == anchor.x && position.z == anchor.z && radius == Radius) return;

            anchor = position;
            Select(candidates, position, radius);
        }

        internal void Select(IReadOnlyList<WorldTileReference> nearby, Vector3 position, float radius = WorldStreamer.LoadDistance)
        {
            Radius = radius;
            Required.Clear();
            for (int i = 0; i < nearby.Count; i++)
            {
                var tile = nearby[i];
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
            // Only drop optional prefetch cells, never suppress a core coverage failure.
            while (Required.Count > WorldStreamer.MaximumRoots &&
                Required[^1].Distance >= WorldStreamer.LoadDistance * WorldStreamer.LoadDistance)
                Required.RemoveAt(Required.Count - 1);
        }
    }
}
