#if UNITY_EDITOR || DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Integration;
using FFOne.Network;
using FFOne.World;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class FrontendController
    {
        internal async Task LiveLoginInstance(int port, string account)
        {
            await Session.LoginAsync("127.0.0.1", port, account, "test-only-password", lifetime.Token);
            await EnterLiveFixtureWorld();
        }
        internal WorldStreamer LiveSceneStream => worldStreamer;
        internal void LiveResetInstance()
        {
            DisposeWorldFlow(); Session.Dispose(); Session = new FusionClient(); SetWorldPresentation(false); ShowLogin();
        }
    }

    /// <summary>Independent map-by-map matrix. Missing authored portal routes remain explicitly scene-only.</summary>
    [DefaultExecutionOrder(1000)]
    public sealed partial class LiveGameplayInstanceSmoke : MonoBehaviour
    {
        sealed class Point { public int x, y, z; }

        sealed class Edge
        {
            [JsonProperty("fromMap")] public int FromMap { get; private set; }
            [JsonProperty("map")] public int Map { get; private set; }
            [JsonProperty("warp")] public int WarpId { get; private set; }
            [JsonProperty("npcType")] public int NpcType { get; private set; }
            [JsonProperty("npcX")] public int NpcX { get; private set; }
            [JsonProperty("npcY")] public int NpcY { get; private set; }
            [JsonProperty("npcZ")] public int NpcZ { get; private set; }
            [JsonProperty("x")] public int X { get; private set; }
            [JsonProperty("y")] public int Y { get; private set; }
            [JsonProperty("z")] public int Z { get; private set; }
            [JsonProperty("beforeMission")] public MissionAction[] BeforeMission { get; private set; }
            [JsonProperty("afterMission")] public MissionAction[] AfterMission { get; private set; }
        }

        sealed class Case
        {
            [JsonProperty("map")] public int Map { get; private set; }
            [JsonProperty("cell")] public string Cell { get; private set; }
            [JsonProperty("account")] public string Account { get; private set; }
            [JsonProperty("disposition")] public string Disposition { get; private set; }
            [JsonProperty("reason")] public string Reason { get; private set; }
            [JsonProperty("exitMode")] public string ExitMode { get; private set; }
            [JsonProperty("entry")] public Edge[] Entry { get; private set; }
            [JsonProperty("exit")] public Edge[] Exit { get; private set; }
            [JsonProperty("reconnectPosition")] public Point ReconnectPosition { get; private set; }
            [JsonProperty("scenePoint")] public Point ScenePoint { get; private set; }
            [JsonProperty("invalidDestinationWarps")] public object[] InvalidDestinationWarps { get; private set; }
        }

        sealed class Plan
        {
            [JsonProperty("source")] public string Source { get; private set; }
            [JsonProperty("cases")] public Case[] Cases { get; private set; }
        }

        readonly List<object> results = new();
        readonly List<string> checks = new();
        readonly HashSet<int> capturedWarps = new();
        FrontendController frontend;
        readonly UiSmokeCapture.CameraTarget worldTarget = new();
        RenderTexture image;
        string directory;
        int port;
        bool passed = true;
        Plan plan;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Run()
        {
            if (DevelopmentConnection.Enabled && Environment.GetCommandLineArgs().Contains("--live-instance-smoke"))
                new GameObject("Independent instance acceptance").AddComponent<LiveGameplayInstanceSmoke>();
        }
        async void Start()
        {
            try
            {
                directory = Environment.GetEnvironmentVariable(DevelopmentConnection.ProfilesVariable);
                Directory.CreateDirectory(directory);
                plan = JsonConvert.DeserializeObject<Plan>(File.ReadAllText(Environment.GetEnvironmentVariable("FFONE_INSTANCE_PLAN")));
                var endpoint = LoginServer.Parse(Environment.GetEnvironmentVariable(DevelopmentConnection.ServerVariable)).Endpoint;
                if (!endpoint.IsLoopback) throw new InvalidOperationException("Instance acceptance requires the isolated loopback server.");
                port = endpoint.Port;
                await Wait(() => (frontend = FindAnyObjectByType<FrontendController>()) && frontend.LiveFrontendReady, "frontend ready");
                if (!this || !isActiveAndEnabled) return;
                image = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32); image.Create();
                foreach (var item in plan.Cases.Where(c => c.Disposition == "eligible"))
                {
                    int firstCheck = checks.Count;
                    try
                    {
                        await Login(item);
                        var preWarp = await Route(item, item.Entry);
                        var evidence = SceneEvidence(frontend.LiveWorld.Stream, item);
                        await Capture("instance-" + item.Map);
                        var contentErrors = frontend.LiveWorld.Replicas.ContentFailures.ToArray();
                        Check(contentErrors.Length == 0, $"map {item.Map}: admitted NPC content has no model or animation failures");
                        var point = preWarp ?? item.ReconnectPosition;
                        if (item.Exit.Length > 0)
                        {
                            await Route(item, item.Exit);
                            // The production motor may settle onto the floor after
                            // the exact authored warp position was acknowledged.
                            // Save a final real stop, then compare that saved pose.
                            frontend.LiveWorld.MovementEnabled = false;
                            var stop = WorldCoordinates.ToServer(frontend.LiveWorld.Player.position);
                            point = new Point { x = stop.x, y = stop.y, z = stop.z };
                            await frontend.LiveMoveTo(point.x, point.y, point.z);
                        }
                        await frontend.LiveExit(); await WaitForSceneTeardown(item);
                        await Login(item);
                        var entry = frontend.Session.World;
                        Check(entry.MapNumber == 0 && entry.X == point.x && entry.Y == point.y && entry.Z == point.z,
                            $"map {item.Map}: saved reconnect restores the exact authoritative overworld return position");
                        await Route(item, item.Entry);
                        var freshLoad = SceneEvidence(frontend.LiveWorld.Stream, item);
                        await frontend.LiveExit(); await WaitForSceneTeardown(item);
                        results.Add(new { map = item.Map, cell = item.Cell, status = "passed", acceptance = "native-portals-loading-scene-colliders-exit-reconnect",
                            exitMode = item.ExitMode, evidence, freshLoad, contentErrors, checks = checks.Skip(firstCheck).ToArray() });
                    }
                    catch (Exception error)
                    {
                        passed = false;
                        results.Add(new { map = item.Map, cell = item.Cell, status = "failed", acceptance = "native-portal-route", error = error.ToString(), checks = checks.Skip(firstCheck).ToArray() });
                        frontend.LiveResetInstance(); await Frames(4);
                        Debug.LogError($"INSTANCE ACCEPTANCE {item.Map}: {error}");
                    }
                    Write();
                }
                // The server does not persist map IDs. A missing source portal cannot
                // honestly be tested by inventing a saved instance login. Exercise the
                // original map-to-cell route twice and label its narrower evidence.
                foreach (var item in plan.Cases.Where(c => c.Disposition != "eligible"))
                {
                    int firstCheck = checks.Count;
                    try
                    {
                        var first = await LoadSceneOnly(item, false);
                        var second = await LoadSceneOnly(item, true);
                        results.Add(new { map = item.Map, cell = item.Cell, status = "passed", acceptance = "scene-load-colliders-unload-fresh-reload",
                            portalRoute = "unverified", reason = item.Reason, invalidDestinationWarps = item.InvalidDestinationWarps, first, second, checks = checks.Skip(firstCheck).ToArray() });
                    }
                    catch (Exception error)
                    {
                        passed = false;
                        results.Add(new { map = item.Map, cell = item.Cell, status = "failed", acceptance = "scene-only", reason = item.Reason,
                            error = error.ToString(), checks = checks.Skip(firstCheck).ToArray() });
                    }
                    Write();
                }
                Write(); Debug.Log("INSTANCE MATRIX " + (passed ? "PASSED" : "FAILED")); Application.Quit(passed ? 0 : 1);
            }
            catch (Exception error)
            {
                passed = false; results.Add(new { status = "runner-failed", error = error.ToString() });
                Write(); Debug.LogError(error); Application.Quit(1);
            }
        }
        async Task Login(Case item)
        {
            await frontend.LiveLoginInstance(port, item.Account);
            await Wait(() => frontend.LiveWorld && frontend.LiveWorld.IsReady && frontend.LiveWorld.MovementEnabled,
                $"map {item.Map}: normal account login finishes scene and loading handshake");
            if (!this || !isActiveAndEnabled) throw new OperationCanceledException();
            worldTarget.Bind(frontend.LiveWorld.View, image);
        }
        async Task<Point> Route(Case item, IEnumerable<Edge> route)
        {
            Point overworldPortal = null;
            foreach (var edge in route)
            {
                Check(frontend.LiveWorld.MapNumber == edge.FromMap, $"map {item.Map}: native warp {edge.WarpId} starts on authored source map {edge.FromMap}");
                await BeforeMissionWarp(item, edge);
                frontend.LiveWorld.MovementEnabled = false;
                bool capturePortal = item.Map == 12 && capturedWarps.Add(edge.WarpId);
                var approach = new Vector3Int(edge.NpcX, edge.NpcY, edge.NpcZ);
                if (capturePortal)
                {
                    // Stand beside the portal, not inside its mesh. Leave lateral space
                    // even when a wall forces the departure camera to turn 90 degrees.
                    var heading = Quaternion.Euler(0, frontend.LiveWorld.Heading, 0);
                    approach -= WorldCoordinates.ToServer(heading * new Vector3(1.65f, 0, 1.25f));
                }
                await frontend.LiveMoveTo(approach.x, approach.y, approach.z);
                await Wait(() => frontend.LiveWorld.IsReady, $"map {item.Map}: source portal scenery finishes admission");
                NetworkEntityView npc = null;
                await Wait(() => (npc = frontend.LiveWorld.Replicas.Actors.FirstOrDefault(a => a.Entity.Kind == WorldEntityKind.Npc &&
                    a.Entity.NpcType == edge.NpcType && a.Entity.X == edge.NpcX && a.Entity.Y == edge.NpcY && a.Entity.Z == edge.NpcZ)),
                    $"map {item.Map}: original NPC {edge.NpcType} enters native interest");
                Check(frontend.LiveUi.OpenNpcTravel(npc.Entity, npc.Definition), $"map {item.Map}: native portal window opens");
                // The KND route covers both sides of the outer door and the lair itself.
                if (capturePortal) await CapturePortalConversation(edge, npc);
                await Frames(2);
                var sourceActors = capturePortal ? frontend.LiveWorld.Replicas.Actors.ToArray() : null;
                Submit(frontend.LiveUi.Windows.View.Q<Button>("npc-warp-" + edge.WarpId));
                if (edge.FromMap == 0)
                {
                    var position = WorldCoordinates.ToServer(frontend.LiveWorld.Player.position);
                    overworldPortal = new Point { x = position.x, y = position.y, z = position.z };
                }
                var warp = WorldTravelCatalog.Load().Warps.Single(w => w.Id == edge.WarpId);
                var confirm = frontend.Root.Q<Button>("prompt-confirm");
                if (warp.Cost > 0 || warp.ConsumedItem > 0) Submit(confirm);
                else Check(confirm == null, $"map {item.Map}: solo warp {edge.WarpId} needs no second click");
                if (capturePortal) await CapturePortalDeparture(edge, npc);
                await Wait(() => frontend.LiveWorld && frontend.LiveWorld.MapNumber == edge.Map && frontend.LiveWorld.IsReady &&
                    frontend.LiveWorld.MovementEnabled && !frontend.LiveUi.Windows.IsOpen && !frontend.LiveUi.TravelBusy,
                    $"map {item.Map}: native warp {edge.WarpId} completes authoritative map {edge.Map}, scene and movement readiness",
                    () => { var world = frontend ? frontend.LiveWorld : null; return world ? world.LastError : null; });
                if (capturePortal)
                    Check(sourceActors.All(actor => !actor || !actor.gameObject.activeInHierarchy) &&
                        frontend.LiveWorld.Replicas.Actors.All(actor => frontend.LiveWorld.Replicas.Session.TryGet(
                            actor.Entity.Kind, actor.Entity.Id, out _)), $"warp {edge.WarpId}: no source actors in the destination");
                var entry = frontend.Session.World;
                Check(entry.X == edge.X && entry.Y == edge.Y && entry.Z == edge.Z,
                    $"map {item.Map}: server preserves exact authored warp {edge.WarpId} destination");
                await AfterMissionWarp(item, edge);
            }
            return overworldPortal;
        }

        async Task CapturePortalConversation(Edge edge, NetworkEntityView npc)
        {
            var world = frontend.LiveWorld;
            // LiveMoveTo freezes the camera loop. Resume it and wait for the menu to finish opening.
            world.MovementEnabled = true;
            await Wait(() => float.IsFinite(world.ConversationHeadTop) &&
                frontend.Root.Q(className: "npc-conversation-entering") == null,
                $"warp {edge.WarpId}: portal menu appeared");
            var body = world.Player.GetComponentsInChildren<SkinnedMeshRenderer>().Where(r => r.enabled).ToArray();
            Check(world.ConversationNpcId == npc.Entity.Id && float.IsFinite(world.ConversationHeadTop) &&
                body.Length > 0 && body.All(r => r.forceRenderingOff),
                $"warp {edge.WarpId}: the original NPC close-up actually hid the player");
            await Capture($"warp-{edge.WarpId}-npc");
        }

        async Task CapturePortalDeparture(Edge edge, NetworkEntityView npc)
        {
            var world = frontend.LiveWorld;
            await Wait(() => frontend.Root.Q(className: "world-warp-bars") != null ||
                frontend.LoadingPhase != FrontendLoadingPhase.Hidden || !frontend.LiveUi.TravelBusy,
                $"warp {edge.WarpId}: the server answered the portal request");
            float start = Time.realtimeSinceStartup;
            foreach (float time in new[] { .12f, .55f })
            {
                do { await Task.Yield(); } while (Time.realtimeSinceStartup - start < time);
                var player = world.Player;
                var center = world.View.WorldToViewportPoint(player.position + Vector3.up);
                Check(npc && npc.gameObject.activeInHierarchy && world.Replicas.FindNpc(npc.Entity.Id) == npc &&
                    !world.Replicas.Session.TryGet(WorldEntityKind.Npc, npc.Entity.Id, out _) &&
                    npc.GetComponentsInChildren<Renderer>().Any(r => r is SkinnedMeshRenderer or MeshRenderer &&
                        r.enabled && !r.forceRenderingOff), $"warp {edge.WarpId}: portal remains rendered after NPC_EXIT");
                var portal = world.View.WorldToViewportPoint(npc.transform.position + Vector3.up);
                Check(portal.z > 0 && portal.x > .04f && portal.x < .96f && portal.y > .1f && portal.y < .9f &&
                    Mathf.Abs(portal.x - center.x) > .07f, $"warp {edge.WarpId}: portal and player are visible side by side");
                Check(world.MapNumber == edge.FromMap && !world.MovementEnabled &&
                    frontend.LoadingPhase == FrontendLoadingPhase.Hidden && !world.ConversationNpcId.HasValue &&
                    center.z > 0 && center.x > .2f && center.x < .8f && center.y > .1f && center.y < .9f &&
                    player.GetComponentsInChildren<SkinnedMeshRenderer>().Any(r => r.enabled && !r.forceRenderingOff),
                    $"warp {edge.WarpId}: player visible on the source map before loading");
                Check(player.GetComponentsInChildren<ParticleSystemRenderer>().Any(r => r.enabled && !r.forceRenderingOff &&
                    r.sharedMaterial && r.sharedMaterial.renderQueue == (int)RenderQueue.Overlay &&
                    r.GetComponent<ParticleSystem>().particleCount > 0), $"warp {edge.WarpId}: departure flash is emitting");
                await Capture($"warp-{edge.WarpId}-flash-{Mathf.RoundToInt(time * 1000)}", 0);
            }
        }

        object SceneEvidence(WorldStreamer stream, Case item)
        {
            Check(stream.MapNumber == item.Map && stream.LoadedSceneTileIds.SequenceEqual(new[] { item.Cell }),
                $"map {item.Map}: its own map identity resolves exactly the published scene {item.Cell}");
            Check(stream.PendingTiles == 0 && stream.ResidentTiles == 1 && stream.ColliderCount > 0 && stream.VisualCount > 0,
                $"map {item.Map}: preceding cells retire and authored visuals and colliders finish admission");
            stream.PresentedScenes.Single().RequireTerrain(out var ground);
            Check(stream.Owns(ground), $"map {item.Map}: the loaded scene owns its terrain collider");
            return new { stream.MapNumber, scenes = stream.LoadedSceneTileIds, stream.ColliderCount, stream.VisualCount,
                stream.ResidentTiles, stream.PendingTiles, stream.LastError };
        }
        async Task<object> LoadSceneOnly(Case item, bool reload)
        {
            var owner = new GameObject("Scene-only acceptance map " + item.Map);
            var cameraOwner = new GameObject("Instance evidence camera", typeof(Camera)); cameraOwner.transform.SetParent(owner.transform);
            var camera = cameraOwner.GetComponent<Camera>(); camera.targetTexture = image; camera.fieldOfView = 45; camera.farClipPlane = 340;
            var position = WorldCoordinates.FromServer(item.ScenePoint.x, item.ScenePoint.y, item.ScenePoint.z);
            camera.transform.position = position + new Vector3(0, 4, -10); camera.transform.LookAt(position + Vector3.up);
            var stream = frontend.LiveSceneStream;
            try
            {
                stream.View = camera;
                stream.MapNumber = item.Map;
                stream.Anchor = position;
                stream.Tutorial = false;
                cameraOwner.AddComponent<WorldCameraProjection>().Configure(stream, false);
                stream.gameObject.SetActive(true);
                await Wait(() => stream.IsReady, $"map {item.Map}: isolated authored scene {(reload ? "fresh reload" : "load")} finishes", () => stream.LastError);
                var evidence = SceneEvidence(stream, item);
                if (!reload) await Capture("instance-" + item.Map + "-scene-only");
                return evidence;
            }
            finally
            {
                if (camera) camera.targetTexture = null;
                if (stream && stream.View == camera)
                {
                    stream.gameObject.SetActive(false);
                    stream.View = null;
                }
                Destroy(owner);
                await WaitForSceneTeardown(item);
            }
        }
        Task WaitForSceneTeardown(Case item) => Wait(() => !WorldDistrictSmoke.LoadedCells().Any(),
            $"map {item.Map}: all preceding Addressable cell scenes unload before a fresh world is admitted");
        async Task Wait(Func<bool> condition, string description, Func<string> error = null)
        {
            float deadline = Time.realtimeSinceStartup + 120;
            while (!condition())
            {
                var issue = error?.Invoke() ?? (frontend && frontend.LiveWorld ? frontend.LiveWorld.LastError : null);
                if (!string.IsNullOrEmpty(issue)) throw new InvalidOperationException(description + ": " + issue);
                if (Time.realtimeSinceStartup >= deadline) throw new TimeoutException(description);
                await Task.Yield();
            }
            Check(true, description);
        }
        static async Task Frames(int frames) { while (frames-- > 0) await Task.Yield(); }
        void Check(bool value, string description)
        { if (!value) throw new InvalidOperationException(description); checks.Add(description); Debug.Log("INSTANCE CHECK: " + description); }
        static void Submit(Button button)
        {
            if (button == null || !button.enabledInHierarchy) throw new InvalidOperationException("Original portal action is absent or correctly blocked by prerequisites.");
            using var submit = NavigationSubmitEvent.GetPooled(); submit.target = button; button.SendEvent(submit);
        }
        async Task Capture(string name, int settleFrames = 4)
        {
            await Frames(settleFrames);
            var previous = RenderTexture.active;
            var pixels = new Texture2D(image.width, image.height, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = image; pixels.ReadPixels(new Rect(0, 0, image.width, image.height), 0, 0); pixels.Apply();
                Check(pixels.GetPixels32().Where((_, i) => i % 32 == 0).Select(p => (p.r, p.g, p.b)).Distinct().Count() > 20,
                    name + ": actual scene produces nontrivial rendered pixels");
                File.WriteAllBytes(Path.Combine(directory, name + ".png"), pixels.EncodeToPNG());
            }
            finally { RenderTexture.active = previous; Destroy(pixels); }
        }
        void Write()
        {
            if (string.IsNullOrEmpty(directory)) return;
            File.WriteAllText(Path.Combine(directory, "instances-result.json"), JsonConvert.SerializeObject(new {
                passed, maps = plan?.Cases.Length ?? 0, mapsReported = results.Count,
                routeCoverageComplete = passed && results.Count == plan?.Cases.Length && plan.Cases.All(c => c.Disposition == "eligible"),
                source = plan?.Source, results
            }, Formatting.Indented));
        }
        void LateUpdate()
        {
            if (!image) return;
            foreach (var camera in FindObjectsByType<Camera>())
            {
                if (!camera.enabled || !camera.targetTexture) continue;
                var request = new UniversalRenderPipeline.SingleCameraRequest { destination = camera.targetTexture };
                if (RenderPipeline.SupportsRenderRequest(camera, request)) RenderPipeline.SubmitRenderRequest(camera, request);
            }
        }
        void OnDestroy()
        {
            if (frontend && observingMissions) frontend.NetworkEventReceived -= ObserveMission;
            worldTarget.Restore();
            if (image) { image.Release(); Destroy(image); }
        }
    }
}
#endif
