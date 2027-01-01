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
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class FrontendController
    {
        internal GameplayUiSession LiveState => gameplayState;
        internal GameplayUiController LiveUi => gameplayUi;
        internal VisualElement LiveRevivePrompt => revivePrompt?.View;
        internal int? LiveReviveCountdown => revivePrompt?.SecondsRemaining;
        internal bool LiveFrontendReady => frontendInitialized;
        internal async Task LiveMoveTo(int x, int y, int z)
        {
            ApplyServerRelocation(networkWorld?.MapNumber ?? 0, x, y, z);
            await Session.SendMovementAsync(x, y, z, 0, 0, 0, 0, 0, 0, true);
        }
        internal async Task LiveLogin(int port)
        {
            await Session.LoginAsync("127.0.0.1", port, "unityalice", "test-only-password", lifetime.Token);
            await EnterLiveFixtureWorld();
        }

        // The hidden standalone has no swapchain presentation. Drive the actual preview and world
        // cameras while the normal roster/world entry awaits their first rendered frames.
        internal async Task EnterLiveFixtureWorld()
        {
            async Task Enter()
            {
                await ShowSelectionAsync(); SelectRosterSlot(1); await EnterSelectedWorldAsync();
            }
            var destination = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32);
            destination.Create();
            try
            {
                var entry = Enter();
                while (!entry.IsCompleted)
                {
                    await Task.Yield();
                    if (networkWorld && networkWorld.View && !networkWorld.View.targetTexture) networkWorld.View.targetTexture = destination;
                    foreach (var camera in FindObjectsByType<Camera>(FindObjectsInactive.Exclude))
                    {
                        if (!camera.enabled || !camera.targetTexture) continue;
                        var draw = new UniversalRenderPipeline.SingleCameraRequest { destination = camera.targetTexture };
                        if (RenderPipeline.SupportsRenderRequest(camera, draw)) RenderPipeline.SubmitRenderRequest(camera, draw);
                    }
                }
                await entry;
            }
            finally
            {
                if (networkWorld && networkWorld.View && networkWorld.View.targetTexture == destination) networkWorld.View.targetTexture = null;
                destination.Release(); Destroy(destination);
            }
        }
        internal async Task LiveExit()
        {
            // Match the normal exit sequence so a focused player cannot keep
            // sending movement while the shard is saving the final position.
            worldTransition = true;
            await movementTask;
            await Session.LeaveWorldAsync();
            DisposeWorldFlow();
            SetWorldPresentation(false);
        }
    }

    /// <summary>Explicit local-only acceptance of the real frontend/world/UI path against an isolated server.</summary>
    [DefaultExecutionOrder(1000)]
    public sealed partial class LiveGameplayPlayerSmoke : MonoBehaviour
    {
        FrontendController frontend;
        FusionClient peer;
        RenderTexture worldTexture, uiTexture;
        PanelSettings panel;
        bool finished;
        string directory;
        readonly List<string> checks = new(), contentErrors = new();
        readonly HashSet<uint> received = new();
        readonly List<ProtocolFrame> peerFrames = new();
        readonly SocialSession peerSocial = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Run()
        {
            var args = Environment.GetCommandLineArgs();
            if (DevelopmentConnection.Enabled && (args.Contains("--live-gameplay-smoke") || args.Contains("--live-barber") ||
                args.Contains("--live-mentor-smoke") || args.Contains("--live-actor-animation-smoke") ||
                args.Contains("--live-zipline-smoke") || args.Contains("--live-platforming-smoke")))
                new GameObject("Live RustyFusion player acceptance").AddComponent<LiveGameplayPlayerSmoke>();
        }
        async void Start()
        {
            directory = Environment.GetEnvironmentVariable(DevelopmentConnection.ProfilesVariable);
            try
            {
                Directory.CreateDirectory(directory);
                var endpoint = LoginServer.Parse(Environment.GetEnvironmentVariable(DevelopmentConnection.ServerVariable)).Endpoint;
                if (!endpoint.IsLoopback) throw new InvalidOperationException("Live acceptance requires loopback.");
                await Wait(() => (frontend = FindAnyObjectByType<FrontendController>()) && frontend.LiveFrontendReady, "frontend ready");
                bool barberFaces = Environment.GetCommandLineArgs().Contains("--live-barber-faces");
                if (barberFaces) await CreateFaceRoster(endpoint.Port);
                await frontend.LiveLogin(endpoint.Port);
                frontend.NetworkEventReceived += Observe;
                Check(frontend.Session.IsWorldLoaded && frontend.LiveState.Snapshot.IsActive, "real login and world load drive the gameplay HUD");
                if (Environment.GetCommandLineArgs().Contains("--live-barber"))
                {
                    PrepareGameplayCapture();
                    await Barber(barberFaces);
                    contentErrors.AddRange(frontend.LiveWorld.Replicas.ContentFailures);
                    await frontend.LiveExit();
                    Write(true, null); Debug.Log("LIVE BARBER PASSED"); finished = true; Application.Quit(0);
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--live-escort"))
                {
                    PrepareGameplayCapture();
                    await EscortDelivery();
                    contentErrors.AddRange(frontend.LiveWorld.Replicas.ContentFailures);
                    await frontend.LiveExit();
                    Write(true, null); Debug.Log("LIVE ESCORT PASSED"); finished = true; Application.Quit(0);
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--live-holosuit"))
                {
                    PrepareGameplayCapture();
                    await HolosuitVendor();
                    contentErrors.AddRange(frontend.LiveWorld.Replicas.ContentFailures);
                    await frontend.LiveExit();
                    Write(true, null); Debug.Log("LIVE HOLOSUIT VENDOR PASSED"); finished = true; Application.Quit(0);
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--live-radar"))
                {
                    PrepareGameplayCapture();
                    await RadarHunt();
                    contentErrors.AddRange(frontend.LiveWorld.Replicas.ContentFailures);
                    await frontend.LiveExit();
                    Write(true, null);
                    finished = true;
                    Application.Quit(0);
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--live-mission-markers"))
                {
                    PrepareGameplayCapture();
                    await MissionMarkers();
                    contentErrors.AddRange(frontend.LiveWorld.Replicas.ContentFailures);
                    await frontend.LiveExit();
                    Write(true, null); Debug.Log("LIVE MISSION MARKERS PASSED"); finished = true; Application.Quit(0);
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--live-corruption"))
                {
                    PrepareGameplayCapture();
                    await CorruptionCombat();
                    contentErrors.AddRange(frontend.LiveWorld.Replicas.ContentFailures);
                    await frontend.LiveExit();
                    Write(true, null); Debug.Log("LIVE CORRUPTION PASSED"); finished = true; Application.Quit(0);
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--live-nano-reward"))
                {
                    PrepareGameplayCapture();
                    await NanoReward(1);
                    contentErrors.AddRange(frontend.LiveWorld.Replicas.ContentFailures);
                    await frontend.LiveExit();
                    await frontend.LiveLogin(endpoint.Port);
                    await Frames(8);
                    var restored = frontend.LiveState.Snapshot;
                    Check(restored.Nanos.Any(n => n.Id == 2 && n.SkillId == 4) &&
                        restored.NanoSlots.SequenceEqual(new[] { 1, 2, 0 }) && !frontend.LiveWorld.RewardSubject,
                        "rejoining restores the selected power and slot without another ceremony");
                    await frontend.LiveExit();
                    Write(true, null); Debug.Log("LIVE NANO REWARD PASSED"); finished = true; Application.Quit(0);
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--live-platforming-smoke"))
                {
                    await Platforming();
                    await frontend.LiveExit();
                    Write(true, null); Debug.Log("LIVE PLATFORMING SMOKE PASSED"); finished = true; Application.Quit(0);
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--live-zipline-smoke"))
                {
                    await Zipline(endpoint.Port);
                    await frontend.LiveExit();
                    Write(true, null); Debug.Log("LIVE ZIPLINE SMOKE PASSED"); finished = true; Application.Quit(0);
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--live-actor-animation-smoke"))
                {
                    await ActorAnimationCombat();
                    contentErrors.AddRange(frontend.LiveWorld.Replicas.ContentFailures);
                    await frontend.LiveExit();
                    Write(true, null); Debug.Log("LIVE ACTOR ANIMATION SMOKE PASSED"); finished = true; Application.Quit(0);
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--live-mentor-smoke"))
                {
                    await MentorChange(endpoint.Port);
                    Write(true, null); Debug.Log("LIVE MENTOR SMOKE PASSED"); finished = true; Application.Quit(0);
                    return;
                }
                frontend.LiveWorld.Replicas.ContentError += contentErrors.Add;
                peer = new FusionClient(); var roster = await peer.LoginAsync("127.0.0.1", endpoint.Port, "unitybobby", "test-only-password");
                var entry = await peer.EnterWorldAsync(roster.Single().Uid); await peer.CompleteLoadingAsync();
                NetworkEntityView remote = null;
                await Wait(() => (remote = frontend.LiveWorld.Replicas.GetComponentsInChildren<NetworkEntityView>().FirstOrDefault(v => v.Entity.Kind == WorldEntityKind.Player && v.Entity.Id == entry.PlayerId)) && remote.Avatar && remote.Avatar.IsReady,
                    "remote player is built from the server appearance");
                await Wait(() => frontend.LiveWorld.Replicas.GetComponentsInChildren<NetworkEntityView>().Count(v => v.Entity.Kind == WorldEntityKind.Npc && v.GetComponentsInChildren<Renderer>().Any()) >= 5,
                    "streamed NPC models have real renderers");
                await Wait(() => frontend.LiveWorld.Replicas.GetComponentsInChildren<NetworkEntityView>().Any(v => v.Definition?.HnpcAppearance >= 0 && v.Avatar && v.Avatar.IsReady),
                    "server HNPC appearance is assembled on the shared player rig");
                int x = entry.X + 100;
                await peer.SendMovementAsync(x, entry.Y, entry.Z, 90, 1, 0, 0, 100, 3, false);
                await Wait(() => remote && remote.Entity.X == x && Vector3.Distance(remote.transform.position, WorldCoordinates.FromServer(x, entry.Y, entry.Z)) < .2f,
                    "remote movement reaches its rendered transform");
                Check(remote.Entity.Character.DisplayName == "Bobby Unity", "remote social name uses the aligned 0104 UTF-16 appearance fields");
                await peer.SendMovementAsync(x, entry.Y, entry.Z, 90, 0, 0, 0, 0, 0, true);
                PrepareGameplayCapture();
                bool vehicles = Environment.GetCommandLineArgs().Contains("--live-personal-vehicles");
                if (vehicles || Environment.GetCommandLineArgs().Contains("--live-services-smoke"))
                {
                    if (vehicles) await PersonalVehicles(extended: true);
                    else await Services();
                    contentErrors.AddRange(frontend.LiveWorld.Replicas.ContentFailures);
                    await peer.LeaveWorldAsync();
                    await frontend.LiveExit();
                    Write(true, null); Debug.Log(vehicles ? "LIVE PERSONAL VEHICLES PASSED" : "LIVE SERVICES SMOKE PASSED"); finished = true; Application.Quit(0);
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--live-player-interaction-input"))
                {
                    await PlayerInteractionInput(entry, remote);
                    contentErrors.AddRange(frontend.LiveWorld.Replicas.ContentFailures);
                    await peer.LeaveWorldAsync();
                    await frontend.LiveExit();
                    Write(true, null); Debug.Log("LIVE PLAYER INTERACTION INPUT PASSED"); finished = true; Application.Quit(0);
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--automatic-revival"))
                {
                    await Combat();
                    await peer.LeaveWorldAsync();
                    await frontend.LiveExit();
                    Write(true, null); Debug.Log("LIVE AUTOMATIC REVIVAL PASSED"); finished = true; Application.Quit(0);
                    return;
                }
                await NanoReward(2);
                await Frames(8); Capture(worldTexture, "world"); Capture(uiTexture, "hud");
                frontend.LiveUi.Windows.Open(GameplayWindow.Inventory); await Frames(8); Capture(uiTexture, "inventory");
                frontend.LiveUi.Windows.Open(GameplayWindow.Journal); await Frames(8); Capture(uiTexture, "journal");
                frontend.LiveUi.Windows.Open(GameplayWindow.Map);
                await Wait(() => frontend.LiveUi.Windows.View?.Q("map-markers")?.Children()
                    .Any(m => m.resolvedStyle.display == DisplayStyle.Flex && m is Image image && image.image) == true, "standalone world map projects authoritative RustyFusion NPCs");
                // The markers can bind synchronously, before the new panel has painted.
                await Frames(8);
                Check(frontend.Root.Q(className: "ff-world-welcome")?.resolvedStyle.display != DisplayStyle.Flex,
                    "the welcome leaves the world map controls accessible");
                Capture(uiTexture, "world-map");
                Check(frontend.LiveState.Snapshot.Taros == 1010, "HUD reads the persisted trade and mail balance from the real world entry");
                Check(frontend.LiveState.Snapshot.RunningQuests.Any(q => q.TaskId == 5214), "journal reads the persisted running mission");
                frontend.LiveUi.Windows.Close();
                await Services();
                await SocialAndMail(entry);
                await RedeemCode();
                await Barber();
                await Travel();
                await Sliders();
                await PersonalVehicles();
                await Combat();
                contentErrors.AddRange(frontend.LiveWorld.Replicas.ContentFailures);
                await peer.LeaveWorldAsync();
                await Wait(() => !remote || !remote.gameObject.activeInHierarchy, "remote actor is removed on peer exit");
                await frontend.LiveExit();
                Check(frontend.LiveWorld == null && !frontend.Session.IsInWorld, "world teardown follows acknowledged server save");
                Write(true, null); Debug.Log("LIVE GAMEPLAY PLAYER SMOKE PASSED"); finished = true; Application.Quit(0);
            }
            catch (Exception error)
            { Write(false, error.ToString()); Debug.LogError("LIVE GAMEPLAY PLAYER SMOKE FAILED: " + error); finished = true; Application.Quit(1); }
            finally { peer?.Dispose(); }
        }
        void PrepareGameplayCapture()
        {
            int width = UiSmokeLaunch.Dimension("-screen-width", 1280);
            int height = UiSmokeLaunch.Dimension("-screen-height", 720);
            uiTexture = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32); uiTexture.Create();
            UiSmokeLaunch.VerifyLocale(frontend, uiTexture);
            panel = frontend.CreateCapturePanel(uiTexture);
            worldTexture = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32); worldTexture.Create();
            frontend.LiveWorld.View.targetTexture = worldTexture;
        }
        void Observe(NetworkEvent value)
        { if (value.IsShard && value.Kind == NetworkEventKind.Packet) received.Add(value.Frame.PacketType); }
        void Submit(Button button)
        {
            if (button == null || !button.enabledInHierarchy) throw new InvalidOperationException("Acceptance button is missing or disabled.");
            using (var e = NavigationSubmitEvent.GetPooled()) { e.target = button; button.SendEvent(e); }
        }

        async Task PlayerInteractionInput(WorldEntry remoteEntry, NetworkEntityView remote)
        {
            Check(Protocol0104.Read16(frontend.Session.World.RawLoadData, 0) == 99, "player interaction uses a normal account");
            var world = frontend.LiveWorld;
            var state = frontend.LiveState;
            var ui = frontend.LiveUi;
            var mouse = InputSystem.AddDevice<Mouse>();
            bool movement = world.MovementEnabled;
            world.MovementEnabled = false; // Hold the authored world and the staged camera steady while exercising Fire1.
            try
            {
                Debug.Log($"PLAYER INTERACTION PRECHECK: focus={Application.isFocused}, batch={Application.isBatchMode}, " +
                    $"window={ui.Windows.Current}, uiBlocked={ui.InputBlocked}, ready={world.IsReady}, worldError={world.LastError}");
                await Wait(() => world.IsReady, "player interaction world colliders are admitted");
                await Wait(() => !ui.InputBlocked, "no gameplay window blocks player interaction");
                await StagePlayerInteractionAim(world, remote);
                await InspectRemoteMotion(remote);

                // Existing profiles may still request names for all nearby players.
                var nameOptions = (Newtonsoft.Json.Linq.JObject)world.Preferences.DeepClone();
                nameOptions["display"]["other_name"] = true;
                nameOptions["display"]["group_name"] = true;
                ui.ApplyWorldDisplayPreferences(nameOptions);
                foreach (var fixture in new[] { (Slot: 38, Id: 706, Projectile: false, Name: "ordinary"), (Slot: 39, Id: 781, Projectile: true, Name: "launcher") })
                {
                    Check(state.Snapshot.Inventory[fixture.Slot].ItemId == fixture.Id &&
                        WorldWeaponCatalog.Load().Find(fixture.Id)?.Projectile == fixture.Projectile,
                        "fixture contains " + fixture.Name + " weapon");
                    await ui.RequestItemMove(ItemContainer.Inventory, fixture.Slot, ItemContainer.Equipment, 0);
                    await Wait(() => state.Snapshot.Equipment[0].ItemId == fixture.Id &&
                        !ui.WeaponChangePending, fixture.Name + " weapon equips through the server");
                    Check(!ui.InputBlocked && world.IsReady, fixture.Name + " equipped with gameplay input unobstructed");
                    Check(world.Target() == remote,
                        fixture.Name + " crosshair resolves the expected player: " + PlayerInteractionRay(world));
                    Check(Vector3.Distance(world.Player.position, remote.transform.position) <= 8,
                        fixture.Name + " target is within interaction range");
                    await Wait(() => Application.isFocused, fixture.Name + " player window is in the foreground");
                    await Frames(4);
                    var targetHud = FFView.RequireClass<VisualElement>(ui.Hud.View, "ff-target-info");
                    var targetHp = FFView.RequireClass<VisualElement>(targetHud, "ff-target-hp");
                    var targetLevel = FFView.RequireClass<Label>(targetHud, "ff-target-level");
                    var hp = state.PlayerHealthFraction(remote.Entity.Character.Level, remote.Entity.Hp);
                    Check(hp > 0 && targetHud.resolvedStyle.display == DisplayStyle.Flex &&
                        FFView.RequireClass<Label>(targetHud, "ff-target-name").text == remote.Entity.Character.DisplayName &&
                        targetLevel.resolvedStyle.display == DisplayStyle.Flex &&
                        targetLevel.text == remote.Entity.Character.Level.ToString("00") &&
                        targetHp.resolvedStyle.display == DisplayStyle.Flex &&
                        Mathf.Abs(targetHp.resolvedStyle.width - 186 * hp.Value) <= 1,
                        fixture.Name + " target panel shows player HP from the replicated level");
                    var marker = FFView.RequireClass<Image>(ui.Hud.View, "ff-target-reticle");
                    Check(marker.resolvedStyle.display == DisplayStyle.Flex &&
                        marker.image == FFWidgets.Texture(GameplayTargetHud.Art + "target_icon2") && marker.image &&
                        !frontend.Root.Query<Label>(className: "world-nameplate-copy").ToList()
                            .Any(label => label.text == remote.Entity.Character.DisplayName) &&
                        frontend.Root.Q(className: "world-nameplate-vitals") == null,
                        fixture.Name + " player target has only the interaction icon overhead with name settings enabled");
                    Capture(worldTexture, "player-target-" + fixture.Name);
                    Capture(uiTexture, "player-target-hud-" + fixture.Name);
                    Capture(uiTexture, "player-target-composite-" + fixture.Name, worldTexture);
                    var keyboard = InputSystem.AddDevice<Keyboard>();
                    try
                    {
                        InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.F1));
                        await Frames(2);
                        InputSystem.QueueStateEvent(keyboard, new KeyboardState());
                        await Frames(2);
                        Check(world.Target() == remote, fixture.Name + " F1 preserves peer targeting");
                    }
                    finally { InputSystem.RemoveDevice(keyboard); }
                    peerFrames.Clear();
                    received.Clear();
                    InputSystem.QueueStateEvent(mouse, new MouseState().WithButton(UnityEngine.InputSystem.LowLevel.MouseButton.Left));
                    await Frames(2);
                    InputSystem.QueueStateEvent(mouse, new MouseState());
                    await Wait(() => ui.Windows.Current == GameplayWindow.Contacts &&
                        ui.Windows.View?.ClassListContains("player-interaction") == true,
                        fixture.Name + " Fire1 opens the player interaction menu");
                    float until = Time.realtimeSinceStartup + .5f;
                    while (Time.realtimeSinceStartup < until) await Task.Yield();
                    Check(!peerFrames.Any(packet => packet.PacketType is ProtocolTrade.Offer or ProtocolProjectiles.RocketPeer) &&
                        !received.Contains(ProtocolProjectiles.RocketSuccess),
                        fixture.Name + " Fire1 sends no trade offer or rocket");
                    Check(FFView.RequireClass<Label>(ui.Windows.View, "player-name").text == FFStyle.Caption(remote.Entity.Character.DisplayName),
                        fixture.Name + " menu names the targeted player");
                    foreach (var role in new[] { "trade", "group", "buddy", "ignore", "close" })
                    {
                        var action = FFView.RequireClass<Button>(ui.Windows.View, "player-" + role);
                        Check(!string.IsNullOrWhiteSpace(action.text) && ui.Windows.View.worldBound.Contains(action.worldBound.center),
                            fixture.Name + " menu shows the " + role + " action inside the viewport");
                    }
                    Capture(uiTexture, "player-menu-" + fixture.Name);
                    Capture(uiTexture, "player-menu-composite-" + fixture.Name, worldTexture);

                    if (!fixture.Projectile)
                    {
                        Submit(FFView.RequireClass<Button>(ui.Windows.View, "player-close"));
                        Check(!ui.Windows.IsOpen, "close returns from the player menu");
                        continue;
                    }
                    Submit(FFView.RequireClass<Button>(ui.Windows.View, "player-trade"));
                    int localId = state.Snapshot.PlayerId;
                    await Wait(() => peerFrames.Any(packet => packet.PacketType == ProtocolTrade.Offer &&
                        ProtocolTrade.TryDecode(packet, out var offer) && offer.FromId == localId && offer.ToId == remoteEntry.PlayerId),
                        "explicit Trade action sends one offer to the selected player");
                    Check(peerFrames.Count(packet => packet.PacketType == ProtocolTrade.Offer) == 1,
                        "selected player receives exactly one trade offer");
                    await Frames(4);
                    Check(frontend.Root.Q(className: "gameplay-prompt--waiting") != null &&
                        FFView.RequireClass<Button>(frontend.Root, "gameplay-prompt-confirm").resolvedStyle.display == DisplayStyle.None,
                        "outgoing offer waits without presenting an accept action");
                    Capture(uiTexture, "player-menu-explicit-trade");
                    await peer.SendTradeRefuseAsync(localId, remoteEntry.PlayerId);
                    await Wait(() => received.Contains(ProtocolTrade.Refused) && !ui.InputBlocked,
                        "selected player can decline the offer and return control");
                    peerFrames.Clear();
                    InputSystem.QueueStateEvent(mouse, new MouseState().WithButton(UnityEngine.InputSystem.LowLevel.MouseButton.Left));
                    await Frames(2);
                    InputSystem.QueueStateEvent(mouse, new MouseState());
                    await Wait(() => ui.Windows.View?.ClassListContains("player-interaction") == true,
                        "reopening the menu after refusal sends no offer");
                    await Frames(4);
                    Check(!peerFrames.Any(packet => packet.PacketType == ProtocolTrade.Offer), "trade remains an explicit action on reopen");
                    Submit(FFView.RequireClass<Button>(ui.Windows.View, "player-trade"));
                    await Wait(() => peerFrames.Any(packet => packet.PacketType == ProtocolTrade.Offer),
                        "a second explicit trade request reaches the selected player");
                    await Frames(4);
                    Submit(FFView.RequireClass<Button>(frontend.Root, "gameplay-prompt-cancel"));
                    await Wait(() => peerFrames.Any(packet => packet.PacketType == ProtocolTrade.OfferCancelled) && !ui.InputBlocked,
                        "sender can cancel the second offer");
                    await Frames(4);
                    Capture(uiTexture, "player-trade-cancelled");
                }
                var audio = frontend.GetComponent<RetrobutionAudioController>();
                var cues = new List<string>();
                audio.UiCuePlayed += cues.Add;
                try
                {
                    await InspectIncomingTrade(remote.Entity.Id, cues);
                    await InspectGroup(remote, cues);
                }
                finally { audio.UiCuePlayed -= cues.Add; }
            }
            finally
            {
                ui.ApplyWorldDisplayPreferences(world.Preferences);
                InputSystem.RemoveDevice(mouse);
                world.MovementEnabled = movement;
            }
        }

        async Task InspectRemoteMotion(NetworkEntityView remote)
        {
            var start = remote.Entity;
            var origin = WorldCoordinates.FromServer(start.X, start.Y, start.Z);
            var animation = remote.Avatar.PlayerAnimation.Animator;
            bool Pose(int layer, string suffix)
            {
                var name = WorldWeaponCatalog.AnimationPrefix(WorldWeaponCatalog.AnimationEquipType(start.Character)) + suffix;
                return animation.GetCurrentAnimatorStateInfo(layer).IsName(name) ||
                    animation.IsInTransition(layer) && animation.GetNextAnimatorStateInfo(layer).IsName(name);
            }
            await peer.SendMovementAsync(start.X + 12, start.Y, start.Z, 90, 1, 0, 0, 100, 5, false);
            await Wait(() => remote.Entity.X == start.X + 12 && Pose(0, "runback"), "remote short step selects the backward gait");
            await peer.SendJumpAsync(start.X, start.Y, start.Z + 65, 90, 0, 0, 350, 568, 0, 5.68f, 1234);
            await Wait(() => remote.Entity.Jumping && Pose(0, "jumpstart") && remote.transform.position.y > origin.y + .5f,
                "remote jump starts at the reported altitude");
            await Frames(2);
            Capture(uiTexture, "peer-jump", worldTexture);
            await peer.SendJumpAsync(start.X, start.Y, start.Z + 24, 90, 0, 0, -350, 568, 0, 5.68f, 1234);
            await Wait(() => remote.Entity.Z == start.Z + 24, "descending jump sample keeps the remote player airborne");
            await peer.SendMovementAsync(start.X, start.Y, start.Z, 90, 0, 0, 0, 0, 0, true);
            await Wait(() => !remote.Entity.Jumping && (remote.transform.position - origin).sqrMagnitude < .0004f &&
                Pose(0, "stand1"), "remote landing returns to the same floor and idle pose");
            peerFrames.Clear();
            await peer.SendItemMoveAsync(ItemContainer.Inventory, 47, ItemContainer.Equipment, 8);
            await Wait(() => peerFrames.Any(p => p.PacketType == ProtocolInventory.MoveSuccess), "peer equips a hoverboard");
            await peer.SetVehicleAsync(true);
            await Wait(() => remote.Avatar.PersonalVehicleId == 1, "peer mounts the board");
            await peer.SendMovementAsync(start.X + 12, start.Y, start.Z, 90, 1, 0, 0, 100, 1, false);
            await Wait(() => remote.Entity.Speed == 100 && remote.Entity.MoveDirection == 1, "board is moving before dismount");
            await peer.SetVehicleAsync(false);
            await Wait(() => remote.Avatar.PersonalVehicleId == 0 && remote.Entity.Speed == 0 &&
                remote.Entity.MoveDirection == 0 && Pose(0, "stand1"), "dismount without a STOP returns the peer to idle");
            await Frames(8);
            Capture(uiTexture, "peer-dismount", worldTexture);
            await peer.SendMovementAsync(start.X, start.Y, start.Z, 90, 0, 0, 0, 0, 0, true);
            await peer.SendItemMoveAsync(ItemContainer.Equipment, 8, ItemContainer.Inventory, 47);
            await peer.ActivateNanoAsync(0);
            await Wait(() => remote.Nano.Model && remote.Nano.Model.GetComponentInChildren<Animation>().IsPlaying("call"),
                "remote summon runs the live Nano call clip");
            await Frames(2);
            Capture(uiTexture, "peer-summon", worldTexture);
            await peer.AttackNpcsAsync(Array.Empty<int>());
            await Wait(() => Pose(1, "attack1upper") && animation.GetLayerWeight(1) > .5f, "a miss plays the remote weapon animation");
            await Frames(3);
            Capture(uiTexture, "peer-shot", worldTexture);
        }

        async Task InspectIncomingTrade(int other, List<string> cues)
        {
            var ui = frontend.LiveUi;
            int local = frontend.Session.World.PlayerId;
            int taros = frontend.LiveState.Snapshot.Taros;
            received.Clear();
            await peer.SendTradeOfferAsync(local);
            await Wait(() => frontend.Root.Q<Button>(className: "gameplay-prompt-confirm") != null,
                "incoming player offer displays a confirmation");
            await Frames(5);
            Check(cues.Contains("audio/sfx/ui/affirmation_screen_popup"), "the received offer plays its popup sound");
            Capture(uiTexture, "peer-offer", worldTexture);
            Submit(FFView.RequireClass<Button>(frontend.Root, "gameplay-prompt-confirm"));
            await Wait(() => ui.Windows.Current == GameplayWindow.Trade, "accept opens the exchange");
            await peer.SendTradeRegisterCashAsync(other, local, 1);
            await Wait(() => received.Contains(ProtocolTrade.CashRegistered), "peer adds one taro to the trade");
            await Frames(6);
            Check(cues.Contains("audio/sfx/ui/action_sucess") && cues.Contains("audio/sfx/ui/yes_button"),
                "trade acceptance and cash registration play their UI sounds");
            Capture(uiTexture, "peer-trade", worldTexture);
            var view = ui.Windows.View;
            var frame = FFView.RequireClass<VisualElement>(view, "ff-trade-frame").worldBound;
            var chat = FFView.Require<VisualElement>(view, "trade-chat").worldBound;
            Check(view.worldBound.Contains(frame.min) && view.worldBound.Contains(frame.max) &&
                view.worldBound.Contains(chat.min) && view.worldBound.Contains(chat.max),
                "trade offers and chat fit inside the viewport");
            foreach (var offer in view.Query<VisualElement>(className: "ff-trade-offer").ToList())
            {
                var name = FFView.RequireClass<VisualElement>(offer, "ff-trade-name").worldBound;
                var slots = FFView.RequireClass<VisualElement>(offer, "ff-trade-slots").worldBound;
                var money = FFView.RequireClass<VisualElement>(offer, "ff-trade-money-box").worldBound;
                Check(Mathf.Abs(name.xMin - slots.xMin) < 1f && name.yMax < slots.yMin && slots.yMax < money.yMin,
                    offer.name + " keeps the name and taros clear of the item row");
            }
            cues.Clear();
            Submit(FFView.Require<Button>(ui.Windows.View, "trade-submit"));
            await Wait(() => received.Contains(ProtocolTrade.Confirmed), "local participant signs the trade");
            await peer.SendTradeConfirmAsync(other, local);
            await Wait(() => received.Contains(ProtocolTrade.Completed) && frontend.LiveState.Snapshot.Taros == taros + 1 &&
                frontend.Root.Q(className: "gameplay-prompt") != null, "exchange settles once and shows the receipt");
            await Frames(4);
            Check(!string.IsNullOrWhiteSpace(FFView.RequireClass<Label>(frontend.Root, "gameplay-prompt-body").text) &&
                FFView.RequireClass<Button>(frontend.Root, "gameplay-prompt-cancel").resolvedStyle.display == DisplayStyle.None,
                "the receipt shows a message with a single acknowledgement");
            Check(cues.Contains("audio/sfx/ui/action_sucess") && cues.Contains("audio/sfx/ui/yes_button") &&
                cues.Contains("audio/sfx/ui/affirmation_screen_popup"), "trade confirmation, settlement and receipt play their UI sounds");
            Capture(uiTexture, "peer-trade-success", worldTexture);
            Submit(FFView.RequireClass<Button>(frontend.Root, "gameplay-prompt-confirm"));
            await Wait(() => !ui.InputBlocked, "acknowledging the receipt returns to gameplay");
        }

        async Task InspectGroup(NetworkEntityView remote, List<string> cues)
        {
            var ui = frontend.LiveUi;
            int local = frontend.Session.World.PlayerId;
            peerFrames.Clear();
            Check(ui.OpenPlayer(remote.Entity), "player menu reopens after trade");
            await Frames(4);
            Submit(FFView.RequireClass<Button>(ui.Windows.View, "player-group"));
            await Wait(() => peerFrames.Any(p => p.PacketType == ProtocolSocial.Invite), "nearby peer receives the group invitation");
            await peer.AnswerGroupAsync(local, true);
            await Wait(() => ui.Social.Members.Count == 2 && peerSocial.Members.Count == 2, "leader and invited player share a group");
            var chat = FFView.RequireClass<VisualElement>(frontend.Root, "ff-chat-root");
            bool HealthVisible() => frontend.Root.Query(className: "party-member-health").ToList()
                .Any(bar => bar.resolvedStyle.width > 0 && bar.worldBound.height > 0);
            await Wait(HealthVisible, "group leader sees the other health bar");
            await Frames(5);
            var hint = frontend.Root.Q(className: "ff-world-welcome");
            if (hint != null && hint.resolvedStyle.display == DisplayStyle.Flex)
                Check(hint.worldBound.yMin >= FFView.RequireClass<VisualElement>(frontend.Root, "party-member-row").worldBound.yMax,
                    "the welcome message clears the entire party row");
            bool Marker(VisualElement parent) => parent.Query<Image>().ToList().Any(icon => icon.image &&
                icon.tooltip == remote.Entity.Character.DisplayName && icon.resolvedStyle.display == DisplayStyle.Flex && icon.worldBound.width > 0);
            Check(Marker(ui.Hud.View), "the minimap shows the nearby group member");
            Capture(uiTexture, "group-leader", worldTexture);
            Check(ui.Windows.Open(GameplayWindow.Map), "the leader can open the map");
            await Wait(() => Marker(ui.Windows.View), "the world map shows the nearby group member");
            await Frames(6);
            Capture(uiTexture, "group-map", worldTexture);
            ui.Windows.Close();
            await Frames(4);
            Submit(FFView.RequireClass<Button>(chat, "ff-chat-group"));
            await Wait(() => ui.Windows.Current == GameplayWindow.NanoCom && chat.ClassListContains("ff-chat-channel-group"),
                "the group tab opens directly from the HUD");
            const string line = "Group check";
            FFView.RequireClass<TextField>(chat, "ff-chat-input").value = line;
            Submit(FFView.RequireClass<Button>(chat, "ff-chat-send"));
            await Wait(() => peerFrames.Any(p => p.PacketType == ProtocolSocial.GroupChatOk &&
                ProtocolSocial.TryDecode(p, out var message) && message.Text == line), "group message reaches the other member");
            await peer.SendGroupChatAsync("Ready to go");
            await Wait(() => chat.Query<Label>(className: "ff-chat-message").ToList().Any(label =>
                label.text.EndsWith("Ready to go", StringComparison.Ordinal)), "the group tab shows the reply");
            await Frames(5);
            Capture(uiTexture, "group-reply", worldTexture);
            if (ui.Windows.IsOpen) ui.Windows.Close();
            await InspectGroupReward(cues);
            await peer.LeaveGroupAsync();
            await Wait(() => ui.Social.Members.Count == 0 && !Marker(ui.Hud.View), "leaving removes the party and minimap marker");
            await peer.InviteGroupAsync(local);
            Button Invitation() => frontend.Root.Q("nanocom-invitation")?.Q<Button>(className: "nanocom-message-open");
            await Wait(() => Invitation()?.resolvedStyle.display == DisplayStyle.Flex, "the former leader receives a new invitation");
            Submit(Invitation());
            await Wait(() => frontend.Root.Q<Button>(className: "nanocom-invitation-accept") != null, "group confirmation appears");
            Submit(FFView.RequireClass<Button>(frontend.Root, "nanocom-invitation-accept"));
            await Wait(() => ui.Social.Members.Count == 2 && HealthVisible() && Marker(ui.Hud.View),
                "invited player sees the leader health and marker");
            await Frames(4);
            Capture(uiTexture, "group-invited", worldTexture);
            await frontend.Session.LeaveGroupAsync();
            await Wait(() => ui.Social.Members.Count == 0, "invited player can leave");
        }

        async Task InspectGroupReward(List<string> cues)
        {
            var mob = frontend.LiveWorld.Replicas.Session.Entities.First(e => e.Kind == WorldEntityKind.Npc &&
                e.NpcType == 249 && e.X == 630532 && e.Y == 187177);
            var state = frontend.LiveState;
            await peer.SendMovementAsync(mob.X + 100, mob.Y, mob.Z, 90, 0, 0, 0, 0, 0, true);
            var before = state.Snapshot;
            received.Clear();
            cues.Clear();
            await peer.AttackNpcsAsync(new[] { mob.Id });
            await Wait(() => received.Contains(ProtocolGameplay.Reward), "only the teammate fires and the local player receives a reward");
            var after = state.Snapshot;
            Check(after.Taros > before.Taros && after.FusionMatter > before.FusionMatter &&
                after.NanoBattery > before.NanoBattery && after.WeaponBattery > before.WeaponBattery,
                "teammate kill grants currency, potions and boosts");
            await Frames(5);
            Check(cues.Contains("audio/sfx/environment/taros") && cues.Contains("audio/sfx/world_events/fusionmatter"),
                "the local client plays both reward sounds after a teammate kill");
            foreach (var role in new[] { "taros", "fusion", "crate", "potion", "boost" })
            {
                var prefix = role is "taros" or "fusion" ? "reward-counter--" : "reward-drop--";
                var lane = FFView.RequireClass<VisualElement>(frontend.Root, prefix + role);
                Check(lane.ClassListContains(prefix + "visible") && lane.worldBound.width > 0, "group reward HUD shows " + role);
            }
            Capture(uiTexture, "group-reward", worldTexture);
        }

        async Task StagePlayerInteractionAim(NetworkWorldController world, NetworkEntityView remote)
        {
            Physics.SyncTransforms();
            var feet = remote.transform.position;
            // The headless peer has no motor. Place it on the scene's floor
            // instead of treating the database spawn height as a landing surface.
            var support = Physics.RaycastAll(feet + Vector3.up * 2, Vector3.down, 5, ~(1 << 31), QueryTriggerInteraction.Ignore)
                .Where(hit => hit.normal.y >= .6f && !hit.collider.transform.IsChildOf(world.Player))
                .OrderBy(hit => hit.distance).FirstOrDefault();
            Check(support.collider, "the scene has a walkable surface below the peer");
            var landing = WorldCoordinates.ToServer(support.point + Vector3.up * .05f);
            await peer.SendMovementAsync(landing.x, landing.y, landing.z, 90, 0, 0, 0, 0, 0, true);
            feet = WorldCoordinates.FromServer(landing.x, landing.y, landing.z);
            await Wait(() => remote.Entity.Z == landing.z && (remote.transform.position - feet).sqrMagnitude < .0004f,
                "peer stands on the scene floor before jumping");
            Physics.SyncTransforms();
            Vector3 aim = remote.GetComponent<Collider>().bounds.center;
            for (int step = 0; step < 8; step++)
            {
                var side = Quaternion.Euler(0, step * 45, 0) * Vector3.forward;
                var candidate = feet + side * 2.5f;
                var floor = Physics.RaycastAll(candidate + Vector3.up * 2, Vector3.down, 4, ~(1 << 31), QueryTriggerInteraction.Ignore)
                    .Where(hit => hit.normal.y >= .6f && !hit.collider.transform.IsChildOf(world.Player))
                    .OrderBy(hit => hit.distance).FirstOrDefault();
                if (!floor.collider) continue;
                var stance = floor.point + Vector3.up * .05f;
                var cameraPosition = stance + Vector3.up * 2.15f + side * 2.6f + Vector3.Cross(side, Vector3.up) * 1.6f;
                world.View.transform.position = cameraPosition;
                world.View.transform.LookAt(aim);
                if (world.Target() != remote)
                {
                    Debug.Log($"PLAYER INTERACTION RAY: candidate {step}, stance={stance}, {PlayerInteractionRay(world)}");
                    continue;
                }
                var coordinate = WorldCoordinates.ToServer(stance);
                await frontend.LiveMoveTo(coordinate.x, coordinate.y, coordinate.z);
                world.View.transform.position = cameraPosition;
                world.View.transform.LookAt(remote.GetComponent<Collider>().bounds.center);
                Physics.SyncTransforms();
                Check(world.Target() == remote, "authored floor and camera provide a clear player interaction ray");
                return;
            }
            throw new InvalidOperationException("No nearby clear authored floor and camera ray for player interaction. " + PlayerInteractionRay(world));
        }

        static string PlayerInteractionRay(NetworkWorldController world)
        {
            var ray = world.View.ViewportPointToRay(new Vector3(.5f, .5f));
            var colliders = Physics.RaycastAll(ray, 10, ~(1 << 31), QueryTriggerInteraction.Collide)
                .OrderBy(hit => hit.distance).Take(6).Select(hit => $"{hit.collider.name} at {hit.distance:F2}");
            var target = world.Target();
            return $"camera={world.View.transform.position}, player={world.Player.position}, target={target?.name ?? "none"}, hits={string.Join(", ", colliders)}";
        }

        void ConfirmQuantity()
        {
            var value = frontend.Root.Q<TextField>("prompt-value"); if (value != null) value.value = "1";
            Submit(frontend.Root.Q<Button>("prompt-confirm"));
        }
        async Task RedeemCode()
        {
            int before = frontend.LiveState.Snapshot.Inventory.Count(item => item.ItemType == 7 && item.ItemId == 119);
            frontend.LiveUi.Windows.Open(GameplayWindow.Inventory);
            await Frames(3);
            var button = FFView.RequireClass<Button>(frontend.LiveUi.Windows.View, "inventory-redeem");
            Check(button.enabledInHierarchy && button.panel.Pick(button.worldBound.center) == button,
                "redeem button receives pointer hits in the cabinet");
            Submit(button);
            await Frames(3);
            var field = frontend.Root.Q<TextField>("prompt-value");
            var confirm = frontend.Root.Q<Button>("prompt-confirm");
            var body = FFView.RequireClass<Label>(frontend.Root, "gameplay-prompt-body");
            string hint = body.text;
            Check(field.maxLength == 32 && field.worldBound.width >= body.worldBound.width - 1 &&
                confirm.MeasureTextSize(confirm.text, 0, VisualElement.MeasureMode.Undefined,
                    0, VisualElement.MeasureMode.Undefined).x <= confirm.contentRect.width + 1,
                "redeem field spans the hint and the confirm caption fits");
            Capture(uiTexture, "redeem-code");
            field.value = "x";
            Submit(confirm);
            await Frames(3);
            Check(body.text != hint && body.ClassListContains("gameplay-prompt-body--error") &&
                frontend.Root.Q<Label>(className: "frontend-status").resolvedStyle.display == DisplayStyle.None,
                "an invalid code is explained inside the prompt without displaying connection status");
            Capture(uiTexture, "redeem-invalid");
            field.value = "StudioUiSmoke";
            Check(body.text == hint, "editing a rejected code restores the hint");
            Submit(confirm);
            await Wait(() => frontend.Root.Q("gameplay-prompt") == null &&
                frontend.LiveState.Snapshot.Inventory.Count(item => item.ItemType == 7 && item.ItemId == 119) == before + 1,
                "redeem dialog closes on server response and inventory receives the award");
            frontend.LiveUi.Windows.Close();
        }
        async Task OpenService(int type)
        {
            var npc = frontend.LiveWorld.Replicas.Session.Entities.First(e => e.Kind == WorldEntityKind.Npc && e.NpcType == type);
            await frontend.LiveMoveTo(npc.X, npc.Y, npc.Z);
            frontend.LiveUi.OpenNpcService(npc, WorldNpcCatalog.Load().Find(type));
        }
        void RightClickInventory(Button slot, bool releaseOutside = false)
        {
            var position = slot.worldBound.center;
            var target = slot.panel.Pick(position);
            Check(slot.enabledInHierarchy && (target == slot || target != null && slot.Contains(target)),
                slot.name + " receives the right click");
            using (var down = PointerDownEvent.GetPooled(new Event { type = EventType.MouseDown, button = 1, mousePosition = position }))
            {
                down.target = target;
                target.SendEvent(down);
            }
            if (releaseOutside) position.x = slot.worldBound.xMax + 5;
            using (var up = PointerUpEvent.GetPooled(new Event { type = EventType.MouseUp, button = 1, mousePosition = position }))
            {
                up.target = target;
                target.SendEvent(up);
            }
        }
        async Task EscortDelivery()
        {
            bool Quest(int task) => frontend.LiveState.Snapshot.RunningQuests.Any(q => q.TaskId == task);
            NetworkEntityView Actor(int type) => frontend.LiveWorld.Replicas.Actors.FirstOrDefault(a =>
                a && a.Entity.Kind == WorldEntityKind.Npc && a.Entity.NpcType == type && a.Entity.Hp > 0);
            async Task CloseHints()
            {
                for (int i = 0; i < 12; i++)
                {
                    var dismiss = frontend.Root.Q<Button>(className: "ff-world-welcome-dismiss");
                    if (dismiss == null || dismiss.worldBound.width <= 0) break;
                    Submit(dismiss);
                    await Frames(3);
                }
            }
            async Task Photograph(string phase, Transform subject, Transform other)
            {
                var camera = frontend.LiveWorld.View;
                var focus = (subject.position + other.position) * .5f + Vector3.up * 1.65f;
                var side = Vector3.Cross(Vector3.up, subject.position - other.position).normalized;
                var offset = side * Mathf.Max(5, Vector3.Distance(subject.position, other.position) * 1.25f);
                var high = focus + Vector3.up;
                if (Physics.Linecast(focus, high + offset, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    offset = -offset;
                camera.transform.position = high + offset;
                camera.transform.LookAt(focus);
                await Frames(6);
                RenderPipeline.SubmitRenderRequest(camera, new UniversalRenderPipeline.SingleCameraRequest { destination = worldTexture });
                Capture(uiTexture, "escort-" + phase, worldTexture);
            }
            async Task Enter(int npcType, int warp, int map, int x, int y, int z)
            {
                frontend.LiveWorld.MovementEnabled = false;
                await frontend.LiveMoveTo(x, y, z);
                await Wait(() => frontend.LiveWorld.IsReady && Actor(npcType), $"portal {npcType} enters interest");
                var portal = Actor(npcType);
                Check(frontend.LiveUi.OpenNpcTravel(portal.Entity, portal.Definition), $"portal {npcType} opens");
                await Frames(3);
                Submit(frontend.LiveUi.Windows.View.Q<Button>("npc-warp-" + warp));
                await Wait(() => frontend.LiveWorld && frontend.LiveWorld.MapNumber == map && frontend.LiveWorld.IsReady &&
                    frontend.LiveWorld.MovementEnabled && !frontend.LiveUi.Windows.IsOpen && !frontend.LiveUi.TravelBusy,
                    $"portal {warp} admits the mission character to map {map}");
            }

            await Enter(1052, 38, 19, 745366, 127456, -5158);
            await Enter(1067, 22, 11, 738279, 135215, -4808);
            frontend.LiveWorld.MovementEnabled = false;
            await frontend.LiveMoveTo(760232, 758646, -7644);
            await Wait(() => Quest(572), "arrival starts the Sewer Creeper objective");
            await frontend.LiveMoveTo(759515, 752949, -7647);
            await Wait(() => Actor(1182), "Sewer Creeper enters interest");
            int enemy = frontend.LiveWorld.Replicas.Actors.Where(a => a && a.Entity.NpcType == 1182 && a.Entity.Hp > 0)
                .OrderBy(a => (a.transform.position - frontend.LiveWorld.Player.position).sqrMagnitude).First().Entity.Id;
            for (int attempt = 0; attempt < 30 && Quest(572); attempt++)
            {
                if (!frontend.LiveWorld.Replicas.Session.TryGet(WorldEntityKind.Npc, enemy, out var current) || current.Hp <= 0) break;
                await frontend.LiveMoveTo(current.X - 100, current.Y, current.Z);
                frontend.LiveWorld.PlayAttack();
                await frontend.Session.AttackNpcsAsync(new[] { enemy });
                float next = Time.realtimeSinceStartup + 1;
                while (Time.realtimeSinceStartup < next) await Task.Yield();
            }
            await Wait(() => Quest(575), "kill credit starts the search for Eduardo");
            await frontend.LiveMoveTo(759907, 749071, -7654);
            await Wait(() => Quest(576) && frontend.LiveUi.Social.Npcs.Any(n => n.Type == 1007) &&
                Actor(1007) && !Actor(1007).Entity.Interactable, "Eduardo joins immediately without a manual invitation");
            var escort = Actor(1007);
            Check(!frontend.TryTalkToNpc(escort) && !frontend.LiveUi.OpenNpcTravel(escort.Entity, escort.Definition), "no conversation during escort");
            await frontend.LiveMoveTo(759907, 749271, -7654);
            await Frames(10);
            await CloseHints();
            var label = frontend.Root.Q<Label>(className: "party-npc-name");
            Check(label != null && label.worldBound.width > 0 && label.text == GameplayWorldAnnotations.NpcName(
                1007, frontend.Language, escort.Definition), "the party HUD shows the localized companion");
            await Photograph("group", escort.transform, frontend.LiveWorld.Player);

            // Exercise a corner with ordinary movement packets, keeping the follower within sight.
            foreach (var point in new[] {
                new Vector3Int(759907, 751571, -7654), new Vector3Int(757407, 751571, -7600),
                new Vector3Int(754907, 751571, -7600), new Vector3Int(752407, 751571, -7600),
                new Vector3Int(750000, 753750, -7750), new Vector3Int(748909, 755163, -7836) })
            {
                await frontend.LiveMoveTo(point.x, point.y, point.z);
                await Wait(() => Quest(579) || (Actor(1007) && Mathf.Abs(Actor(1007).Entity.X - point.x) < 400 &&
                    Mathf.Abs(Actor(1007).Entity.Y - point.y) < 400), $"Eduardo follows to {point}");
            }
            await Wait(() => Quest(579) && frontend.LiveUi.Social.Npcs.All(n => n.Type != 1007) &&
                Actor(1007) && Actor(1007).Entity.Interactable, "delivery restores interaction and releases the group slot");
            var catalog = GameplayUiCatalog.Load();
            string jackLine = catalog.MissionLine(3065, frontend.Language);
            string reply = catalog.MissionLine(3066, frontend.Language);
            VisualElement Speech(string line) => frontend.Root.Query<Label>(className: "world-speech-copy").ToList().FirstOrDefault(l =>
                l.text.EndsWith(line, StringComparison.Ordinal) && l.worldBound.width > 0 &&
                l.parent.ClassListContains("world-annotation--visible"))?.parent;
            bool ClearOfTracker(string line) => Speech(line) is { } speech &&
                !speech.worldBound.Overlaps(frontend.Root.Q(className: "ff-current-objective").worldBound);
            await Wait(() => Actor(1185) && Speech(jackLine) != null, "Jack speaks the hand-off line");
            await Photograph("arrived", Actor(1185).transform, escort.transform);
            Check(ClearOfTracker(jackLine) && Speech(reply) == null, "Jack's line is clear of the tracker before the reply");
            await Wait(() => Speech(reply) != null && Speech(jackLine) == null, "Eduardo replies after Jack");
            await Photograph("reply", Actor(1185).transform, escort.transform);
            Check(ClearOfTracker(reply), "Eduardo's reply is clear of the tracker");
        }

        async Task HolosuitVendor()
        {
            await Wait(() => frontend.LiveWorld.Replicas.Session.Entities.Any(e =>
                e.Kind == WorldEntityKind.Npc && e.NpcType == 3277), "Holosuit Hannah is present at her authored position");
            await OpenService(3277);
            await Wait(() => received.Contains(ProtocolServices.Listed) || received.Contains(ProtocolServices.Listed + 1),
                "Hannah answers the catalog request");
            Check(received.Contains(ProtocolServices.Listed) && !received.Contains(ProtocolServices.Listed + 1),
                "Hannah returns a valid vendor page");
            var window = frontend.LiveUi.Windows.View;
            var restore = window.Q<Button>("service-tab-restore");
            await Wait(() => restore.enabledInHierarchy, "Hannah's store is ready for transactions");
            var status = FFView.RequireClass<Label>(window, "vendor-status");
            string empty = frontend.Language == "ru" ? "У продавца нет товаров." : "The vendor has no items for sale.";
            Check(status.text == empty && window.Q<ScrollView>("service-list").contentContainer.childCount == 0,
                "Hannah shows the empty catalog message and no unlisted merchandise");
            await Frames(6); Capture(uiTexture, "vendor-hannah-empty");

            int balance = frontend.LiveState.Snapshot.Taros;
            var bag = frontend.LiveState.Snapshot.Inventory.ToArray();
            Check(bag[0].ItemType == 0 && bag[0].ItemId == 366, "sale fixture starts with the expected weapon");
            var weapon = window.Q<Button>("inventory-slot-0");
            Submit(weapon);
            await Frames(4);
            var confirm = frontend.Root.Q<Button>("prompt-confirm");
            var cancel = frontend.Root.Q<Button>("prompt-cancel");
            Check(confirm != null && cancel != null && confirm.focusController.focusedElement is not Button,
                "opening a sale dialog does not highlight either action");
            bool Fits(Button button) => button.resolvedStyle.paddingLeft >= 6 && button.resolvedStyle.paddingRight >= 6 &&
                button.MeasureTextSize(button.text, 0, VisualElement.MeasureMode.Undefined,
                    0, VisualElement.MeasureMode.Undefined).x <= button.contentRect.width + 1;
            Check(Fits(confirm) && Fits(cancel) && Mathf.Abs(confirm.resolvedStyle.fontSize - cancel.resolvedStyle.fontSize) < .1f,
                "sale and cancel captions fit inside their end caps at the same font size");
            Capture(uiTexture, "vendor-hannah-confirm");
            Submit(cancel);
            await Frames(3);
            RightClickInventory(weapon, releaseOutside: true);
            await Frames(5);
            Check(!received.Contains(ProtocolServices.Sold) && bag.SequenceEqual(frontend.LiveState.Snapshot.Inventory) &&
                frontend.LiveState.Snapshot.Taros == balance && frontend.Root.Q("gameplay-prompt") == null,
                "canceling inspection or releasing the right button outside the slot leaves the item untouched");
            RightClickInventory(weapon);
            await Wait(() => frontend.LiveState.Snapshot.Inventory[0].IsEmpty &&
                frontend.LiveState.Snapshot.Taros > balance && frontend.Root.Q("gameplay-prompt") == null,
                "Hannah credits a right-click sale without a confirmation dialog");
            await Frames(4); Capture(uiTexture, "vendor-hannah-quick-sale");
            Submit(restore);
            await Frames(6); Capture(uiTexture, "vendor-hannah-buyback");
            Submit(window.Q<Button>("buyback-row-0"));
            await Frames(4); ConfirmQuantity();
            await Wait(() => frontend.LiveState.Snapshot.Taros == balance && bag.SequenceEqual(frontend.LiveState.Snapshot.Inventory) &&
                frontend.Root.Q("gameplay-prompt") == null, "buyback restores the original inventory and wallet");
            Check(window.Q<Button>("buyback-row-0") == null, "the restored item leaves the buyback list");
            Submit(window.Q<Button>("service-tab-buy"));
            await Frames(6); Capture(uiTexture, "vendor-hannah-restored");
            Check(status.text == empty, "the catalog is still empty after buyback");
            var stack = bag.First(item => item.ItemType == 7 && item.ItemId == 162 && item.Quantity > 1);
            var stackSlot = window.Q<Button>("inventory-slot-" + stack.Slot);
            window.Q<ScrollView>("inventory-grid").ScrollTo(stackSlot);
            await Frames(5);
            RightClickInventory(stackSlot);
            await Wait(() => frontend.LiveState.Snapshot.Inventory[stack.Slot].Quantity == stack.Quantity - 1 &&
                frontend.Root.Q("gameplay-prompt") == null, "right-clicking a stack sells precisely one unit");
            Submit(restore);
            await Frames(5);
            Check(window.Q<Button>("buyback-row-0")?.Q<Label>(className: "vendor-count")?.text == "1",
                "buyback contains the one sold unit");
            Capture(uiTexture, "vendor-hannah-stack");
            Submit(window.Q<Button>("close"));
            await Wait(() => !frontend.LiveUi.Windows.IsOpen, "Hannah's shop closes normally");
        }

        async Task<int> Vendor()
        {
            // A local server can acknowledge a transaction before the send continuation closes its dialog.
            bool DialogClosed() => frontend.Root.Q("gameplay-prompt") == null;
            await OpenService(651);
            await Wait(() => frontend.LiveUi.Windows.View?.Q<Button>("vendor-row-0")?.enabledInHierarchy == true,
                "native vendor window waits for the real server catalog");
            await Frames(8); Capture(uiTexture, "vendor");
            var list = frontend.LiveUi.Windows.View.Q<ScrollView>("service-list");
            var first = list.Q<Button>("vendor-row-0");
            Check(first.panel.Pick(first.worldBound.center) == first && list.contentContainer.childCount > 5,
                "first listing receives pointer hits through the scroll shadow");
            list.scrollOffset = new Vector2(0, list.verticalScroller.highValue);
            await Frames(5);
            Check(list.scrollOffset.y > 0, "vendor scrolls beyond five visible listings");
            Capture(uiTexture, "vendor-scroll");
            string emptyBuyback = frontend.Language == "ru" ? "РќРµС‚ РїСЂРµРґРјРµС‚РѕРІ РґР»СЏ РІС‹РєСѓРїР°." : "No items available for buyback.";
            Submit(frontend.LiveUi.Windows.View.Q<Button>("service-tab-restore"));
            Check(frontend.LiveUi.Windows.View.Q<Label>("service-status").text == emptyBuyback,
                "empty buyback explains why no rows are shown");
            await Frames(2); Capture(uiTexture, "vendor-buyback-empty");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("service-tab-buy"));
            await Frames(3);
            Check(list.scrollOffset.y == 0, "changing tabs resets the vendor scroll position");
            int money = frontend.LiveState.Snapshot.Taros;
            Submit(frontend.LiveUi.Windows.View.Q<Button>("vendor-row-0"));
            await Frames(5); Capture(uiTexture, "vendor-inspect");
            var details = frontend.Root.Q("gameplay-prompt");
            var avatar = details.Q<Image>(className: "vendor-avatar");
            var equipped = frontend.SelectedCharacter.Equipment.ToArray();
            Submit(details.Q<Button>(className: "vendor-try"));
            await Wait(() => avatar.image != null && avatar.resolvedStyle.opacity > .9f,
                "try-on renders the catalog item even above the player's level");
            await Frames(4); Capture(uiTexture, "vendor-try");
            var turn = details.Q<Button>(className: "vendor-turn-right");
            for (int step = 0; step < 5; step++) Submit(turn);
            await Frames(4); Capture(uiTexture, "vendor-turned");
            Submit(details.Q<Button>(className: "vendor-preview-close"));
            await Frames(3);
            Check(avatar.image == null && frontend.SelectedCharacter.Equipment.SequenceEqual(equipped) &&
                frontend.LiveState.Snapshot.Taros == money, "closing try-on keeps accepted equipment and currency unchanged");
            Submit(details.Q<Button>(className: "vendor-try"));
            Submit(frontend.Root.Q<Button>("prompt-cancel"));
            await Frames(3);
            Check(frontend.Root.Q("gameplay-prompt") == null && frontend.LiveState.Snapshot.Taros == money,
                "canceling item inspection leaves the wallet unchanged");
            Capture(uiTexture, "vendor-cancel");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("vendor-row-0")); ConfirmQuantity();
            await Wait(() => frontend.LiveState.Snapshot.Taros < money && frontend.LiveState.Snapshot.Inventory.Any(i => i.ItemType == 0 && i.ItemId == 366) && DialogClosed(),
                "native purchase confirmation applies the server item and currency");
            int slot = frontend.LiveState.Snapshot.Inventory.First(i => i.ItemType == 0 && i.ItemId == 366).Slot;
            int afterBuy = frontend.LiveState.Snapshot.Taros;
            await Frames(4); Capture(uiTexture, "vendor-bought");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("inventory-slot-" + slot));
            await Frames(4); Capture(uiTexture, "vendor-sale"); ConfirmQuantity();
            await Wait(() => frontend.LiveState.Snapshot.Inventory[slot].IsEmpty && frontend.LiveState.Snapshot.Taros > afterBuy && DialogClosed(),
                "native sale confirmation applies ItemStay and server currency");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("service-tab-restore"));
            Check(list.Q<Button>("buyback-row-0")?.enabledInHierarchy == true, "sold item appears on the buyback tab");
            await Frames(4); Capture(uiTexture, "vendor-buyback");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("buyback-row-0"));
            await Frames(4); Capture(uiTexture, "vendor-restore"); ConfirmQuantity();
            await Wait(() => frontend.LiveState.Snapshot.Taros == afterBuy && frontend.LiveState.Snapshot.Inventory[slot].ItemId == 366 && DialogClosed(),
                "native buyback restores the accepted item and original sale cost");
            int battery = frontend.LiveState.Snapshot.WeaponBattery;
            await Frames(4); Capture(uiTexture, "vendor-restored");
            var vendor = frontend.LiveUi.Windows.View;
            Check(vendor.Query<Button>(className: "vendor-button").ToList().Single().ClassListContains("vendor-stuff"),
                "the vendor footer contains only the My Stuff button");
            Submit(vendor.Q<Button>("close"));
            await OpenService(655);
            await Wait(() => frontend.LiveUi.Windows.View?.Q<Button>("vendor-row-1")?.enabledInHierarchy == true,
                "general store lists weapon boosts and Nano potions");
            var bag = frontend.LiveState.Snapshot.Inventory.ToArray();
            int potions = frontend.LiveState.Snapshot.NanoBattery;
            Submit(frontend.LiveUi.Windows.View.Q<Button>("vendor-row-0"));
            await Frames(3); Capture(uiTexture, "vendor-battery"); ConfirmQuantity();
            await Wait(() => frontend.LiveState.Snapshot.Taros == afterBuy - 100 && frontend.LiveState.Snapshot.WeaponBattery == battery + 100 && DialogClosed(),
                "native battery purchase applies both authoritative counters");
            await Frames(4); Capture(uiTexture, "vendor-battery-bought");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("vendor-row-1"));
            await Frames(3); Capture(uiTexture, "vendor-nano-battery");
            Submit(frontend.Root.Q<Button>("prompt-cancel"));
            await Frames(3);
            Check(DialogClosed() && frontend.LiveState.Snapshot.NanoBattery == potions, "cancel leaves Nano battery unchanged");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("vendor-row-1"));
            ConfirmQuantity();
            await Wait(() => frontend.LiveState.Snapshot.Taros == afterBuy - 200 && frontend.LiveState.Snapshot.NanoBattery == potions + 100 && DialogClosed(),
                "Nano potions apply to the Nano counter");
            Check(frontend.LiveState.Snapshot.WeaponBattery == battery + 100 && bag.SequenceEqual(frontend.LiveState.Snapshot.Inventory),
                "both store purchases leave the entire bag untouched");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("service-inventory"));
            await Frames(6);
            Check(frontend.LiveUi.Windows.Current == GameplayWindow.Inventory, "vendor opens My Stuff");
            Capture(uiTexture, "vendor-inventory");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("close"));
            await OpenService(651);
            await Wait(() => frontend.LiveUi.Windows.View?.Q<Button>("vendor-row-0")?.enabledInHierarchy == true,
                "vendor reopens on the buy tab");
            await Frames(4); Capture(uiTexture, "vendor-reopened");
            if (Environment.GetCommandLineArgs().Contains("--live-services-smoke"))
            {
                var stack = frontend.LiveState.Snapshot.Inventory.First(i => i.ItemType == 7 && i.ItemId == 162 && i.Quantity >= 3);
                var button = frontend.LiveUi.Windows.View.Q<Button>("inventory-slot-" + stack.Slot);
                frontend.LiveUi.Windows.View.Q<ScrollView>("inventory-grid").ScrollTo(button);
                await Frames(4); Capture(uiTexture, "vendor-stack");
                Submit(button);
                await Frames(4);
                var modal = frontend.Root.Q("gameplay-prompt");
                var accept = modal.Q<Button>("prompt-confirm");
                Submit(modal.Q<Button>(className: "vendor-clear"));
                Check(!accept.enabledInHierarchy, "empty quantity cannot be sent");
                await Frames(4); Capture(uiTexture, "vendor-quantity-empty");
                Submit(modal.Query<Button>(className: "vendor-digit").ToList().First(b => b.text == "2"));
                Check(accept.enabledInHierarchy && modal.Q<TextField>("prompt-value").value == "2",
                    "vendor keypad updates the requested stack size");
                await Frames(4); Capture(uiTexture, "vendor-quantity");
                Submit(accept);
                await Wait(() => frontend.LiveState.Snapshot.Inventory[stack.Slot].Quantity == stack.Quantity - 2 && DialogClosed(),
                    "partial sale removes only the confirmed amount");
                Submit(frontend.LiveUi.Windows.View.Q<Button>("service-tab-restore"));
                await Frames(5); Capture(uiTexture, "vendor-stack-buyback");
                Submit(frontend.LiveUi.Windows.View.Q<Button>("buyback-row-0"));
                await Frames(4);
                Check(frontend.LiveUi.CloseWindow() && frontend.LiveUi.Windows.Current == GameplayWindow.Service &&
                    frontend.Root.Q("gameplay-prompt") == null, "back cancels the topmost dialog, keeping the shop open");
            }
            Submit(frontend.LiveUi.Windows.View.Q<Button>("close"));
            await Wait(() => !frontend.LiveUi.Windows.IsOpen, "native vendor close restores world input");
            await Frames(4); Capture(uiTexture, "vendor-closed");
            return slot;
        }
        async Task Services()
        {
            int slot = await Vendor();
            await OpenService(686);
            await Wait(() => frontend.LiveState.Snapshot.BankNumber == 0 && frontend.LiveUi.Windows.View?.Q<Button>("bank-slot-199")?.enabledInHierarchy == true,
                "native main bank renders all two hundred accepted slots");
            await Frames(3);
            Check(frontend.Root.Q(className: "ff-world-welcome")?.resolvedStyle.display != DisplayStyle.Flex,
                "the welcome leaves the bank slots accessible");
            Capture(uiTexture, "bank-before-deposit");
            RightClickInventory(frontend.LiveUi.Windows.View.Q<Button>("inventory-slot-" + slot));
            await Wait(() => frontend.LiveState.Snapshot.Bank[0].ItemId == 366 && frontend.LiveState.Snapshot.Inventory[slot].IsEmpty,
                "native bank deposit commits both server post-states");
            await Frames(8); Capture(uiTexture, "bank");
            var bankSearch = frontend.LiveUi.Windows.View.Q<TextField>(className: "ff-bank-query");
            Check(bankSearch != null, "bank exposes its search field");
            bankSearch.value = "no-bank-item-5caf0";
            string noMatch = frontend.Language == "ru" ? "Р’ Р±Р°РЅРєРµ РЅРµС‚ РїСЂРµРґРјРµС‚РѕРІ РїРѕ СЌС‚РѕРјСѓ Р·Р°РїСЂРѕСЃСѓ." : "No bank items match your search.";
            Check(frontend.LiveUi.Windows.View.Q<Label>("service-status").text == noMatch,
                "empty bank search explains that no items match");
            await Frames(2); Capture(uiTexture, "bank-search-empty");
            bankSearch.value = "";
            Check(frontend.LiveUi.Windows.View.Q<Button>("bank-slot-0") != null,
                "clearing bank search shows the deposited item again");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("bank-slot-0"));
            await Wait(() => frontend.LiveState.Snapshot.Bank[0].IsEmpty && frontend.LiveState.Snapshot.Inventory[slot].ItemId == 366,
                "native bank withdrawal commits both server post-states");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("close"));
            await Wait(() => frontend.LiveState.Snapshot.BankNumber == -1 && !frontend.LiveUi.Windows.IsOpen,
                "native bank close waits for the server acknowledgment");
            await OpenService(2586);
            string accessMessage = frontend.Language == "ru" ? "РєР°СЂС‚Р° РґРѕСЃС‚СѓРїР°" : "membership card";
            await Wait(() => frontend.LiveUi.Windows.View?.Q<Label>("service-status")?.text.Contains(accessMessage) == true,
                "native membership bank explains the server access-required rejection");
            Check(frontend.LiveState.Snapshot.BankNumber == -1, "rejected membership bank never exposes a stale bank snapshot");
            await Frames(8); Capture(uiTexture, "bank-locked");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("close"));
        }
        async Task SocialAndMail(WorldEntry peerEntry)
        {
            await OpenContactsFromChat();
            await Wait(() => frontend.LiveUi.Social.Friends.Any(f => f?.Uid == peerEntry.CharacterUid), "native contacts list loads the persisted real friendship");
            await Frames(4);
            Capture(uiTexture, "contacts-from-chat");
            await frontend.LiveMoveTo(peerEntry.X, peerEntry.Y, peerEntry.Z);
            Submit(frontend.LiveUi.Windows.View.Q<Button>("social-refresh"));
            await Wait(() => frontend.LiveUi.Windows.View.Q<Button>("group-invite-" + peerEntry.PlayerId)?.enabledInHierarchy == true, "native social controls wait for the pending refresh write");
            frontend.LiveUi.Windows.Close();
            var selected=frontend.LiveWorld.Replicas.Actors.First(a=>a.Entity.Kind==WorldEntityKind.Player && a.Entity.Id==peerEntry.PlayerId);
            frontend.LiveUi.OpenPlayer(selected.Entity);
            await Frames(4);Capture(uiTexture,"player-menu");
            peerFrames.Clear(); Submit(frontend.LiveUi.Windows.View.Q<Button>("player-group"));
            await Wait(() => peerFrames.Any(f => f.PacketType == ProtocolSocial.Invite), "native group invite button reaches the real peer");
            await peer.AnswerGroupAsync(frontend.LiveState.Snapshot.PlayerId, true);
            await OpenContactsFromChat();
            await Wait(() => frontend.LiveUi.Social.Members.Count == 2 && frontend.LiveUi.Windows.View.Q<Label>("group-member-" + peerEntry.PlayerId) != null &&
                frontend.LiveUi.Windows.View.Q<Button>("social-group-channel").enabledInHierarchy,
                "native group panel renders the authoritative roster");
            await Frames(8); Capture(uiTexture, "group");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("social-group-channel"));
            var chat = FFView.RequireClass<VisualElement>(frontend.Root, "ff-chat-root");
            await Wait(() => frontend.LiveUi.Windows.Current == GameplayWindow.NanoCom &&
                chat.ClassListContains("ff-chat-channel-group"), "Contacts opens the Group tab");
            peerFrames.Clear();
            FFView.RequireClass<TextField>(chat, "ff-chat-input").value = "Unity native group message";
            Submit(FFView.RequireClass<Button>(chat, "ff-chat-send"));
            await Wait(() => peerFrames.Any(f => f.PacketType == ProtocolSocial.GroupChatOk) && !frontend.LiveUi.Windows.IsOpen,
                "native group chat button delivers to the peer");

            frontend.LiveUi.Windows.Open(GameplayWindow.NanoCom);
            Submit(FFView.RequireClass<Button>(chat, "ff-chat-group"));
            await Frames(8); Capture(uiTexture, "group-chat-tab");
            const string tabMessage = "Unity main Group tab message";
            peerFrames.Clear();
            FFView.RequireClass<TextField>(chat, "ff-chat-input").value = tabMessage;
            Submit(FFView.RequireClass<Button>(chat, "ff-chat-send"));
            await Wait(() => peerFrames.Any(f => f.PacketType == ProtocolSocial.GroupChatOk &&
                    ProtocolSocial.TryDecode(f, out var message) && message.Text == tabMessage) &&
                chat.Query<Label>(className: "ff-chat-message").ToList().Any(label => label.text.EndsWith(tabMessage, StringComparison.Ordinal)),
                "main Group tab sends to the peer and displays authoritative echo");
            await Frames(8); Capture(uiTexture, "group-chat-tab-sent");
            await OpenContactsFromChat();
            var buddy = frontend.LiveUi.Social.Friends.First(f => f?.Uid == peerEntry.CharacterUid);
            await Wait(() => frontend.LiveUi.Windows.View?.Q<Button>("friend-chat-" + buddy.Slot)?.enabledInHierarchy == true,
                "native friend chat action is ready after reopening Contacts");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("friend-chat-" + buddy.Slot)); peerFrames.Clear();
            await Wait(() => frontend.LiveUi.Windows.Current == GameplayWindow.NanoCom &&
                chat.ClassListContains("ff-chat-channel-friend") &&
                chat.Q<Button>("buddy-" + buddy.Slot)?.ClassListContains("social-buddy-row--selected") == true,
                "Contacts opens the Buddy tab with the requested recipient");
            FFView.RequireClass<TextField>(chat, "ff-chat-input").value = "Unity native private message";
            Submit(FFView.RequireClass<Button>(chat, "ff-chat-send"));
            await Wait(() => peerFrames.Any(f => f.PacketType == ProtocolSocial.WhisperOk) && !frontend.LiveUi.Windows.IsOpen,
                "native friend chat button delivers a private message");
            await OpenContactsFromChat();
            await Wait(() => frontend.LiveUi.Windows.View.Q<Button>("group-leave")?.enabledInHierarchy == true,
                "native leave-group action is ready after the whisper");
            await Frames(8); Capture(uiTexture, "friends");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("group-leave"));
            await Wait(() => frontend.LiveUi.Social.Members.Count == 0 && peerSocial.Members.Count == 0, "native leave-group button clears both rosters");
            frontend.LiveUi.Windows.Close();
            frontend.LiveUi.QueueGuideMessage(4, false);
            var guideMessage = frontend.Root.Q<NanoComMessageCard>("mission-nanocom-message");
            await Wait(() => guideMessage?.resolvedStyle.display == DisplayStyle.Flex,
                "the guide message is visible before a real group invitation");
            await peer.InviteGroupAsync(frontend.LiveState.Snapshot.PlayerId);
            Button InvitationButton() => frontend.Root.Q("nanocom-invitation")?.Q<Button>(className: "nanocom-message-open");
            await Wait(() => InvitationButton()?.resolvedStyle.display == DisplayStyle.Flex && guideMessage.resolvedStyle.display == DisplayStyle.None,
                "the real group invitation takes priority over the guide message");
            await Frames(6); Capture(uiTexture,"group-invitation");
            Submit(InvitationButton());
            await Wait(() => frontend.Root.Q<Button>("prompt-confirm") != null, "native incoming group request opens a confirmation");
            await Frames(4); Capture(uiTexture,"group-invitation-open");
            Submit(frontend.Root.Q<Button>("prompt-confirm"));
            await Wait(() => frontend.LiveUi.Social.Members.Count == 2, "native group confirmation joins the peer group");
            await Wait(() => guideMessage.panel != null && guideMessage.resolvedStyle.display == DisplayStyle.Flex,
                "the original guide message resumes after the invitation closes");
            await OpenContactsFromChat();
            await Wait(() => frontend.LiveUi.Windows.View.Q<Button>("group-leave")?.enabledInHierarchy == true,
                "the group controls are ready after reopening Contacts");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("group-leave"));
            await Wait(() => frontend.LiveUi.Social.Members.Count == 0 && peerSocial.Members.Count == 0, "native incoming group can be left through the same UI");
            await Wait(() => frontend.LiveUi.Windows.View.Q<Button>("friend-block-" + buddy.Slot)?.enabledInHierarchy == true, "native friend actions are ready after group exit");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("friend-block-" + buddy.Slot));
            await Wait(() => frontend.LiveUi.Social.Friends.Any(f => f?.Uid == peerEntry.CharacterUid && f.Blocked), "native block button applies the server blocked entry");
            frontend.OpenSettings();
            Submit(frontend.Root.Q<Button>(className: "tab-social"));
            await Wait(() => frontend.Root.Q<Button>(className: "option-blocked-player")?.resolvedStyle.display == DisplayStyle.Flex,
                "Settings social tab presents the acknowledged block");
            var ignored = frontend.Root.Q<Button>(className: "option-blocked-player");
            Submit(ignored);
            Submit(frontend.Root.Q<Button>("unignore"));
            await Wait(() => !frontend.LiveUi.Social.Friends.Any(f => f?.Uid == peerEntry.CharacterUid), "Settings unignore applies the acknowledged removal");
            Submit(frontend.Root.Q<Button>("settings-close"));
            frontend.LiveUi.Windows.Close();
            await peer.RequestFriendByNameAsync("Alice", "Unity");
            await Wait(() => InvitationButton()?.resolvedStyle.display == DisplayStyle.Flex,
                "named buddy request appears on NanoCom");
            Submit(InvitationButton());
            await Wait(() => frontend.Root.Q<Button>("prompt-confirm") != null, "native named friend request opens its confirmation");
            Submit(frontend.Root.Q<Button>("prompt-confirm"));
            await Wait(() => frontend.LiveUi.Social.Friends.Any(f => f?.Uid == peerEntry.CharacterUid && !f.Blocked), "native friend confirmation restores the real friendship");
            frontend.LiveUi.Windows.Close(); frontend.LiveUi.Windows.Open(GameplayWindow.NanoCom);
            var mail = GameplayNanoComView.Action(frontend.LiveUi.Windows.View, "mail");
            await Wait(() => mail.enabledInHierarchy, "NanoCom finishes opening before mail is selected");
            Submit(mail);
            Submit(frontend.LiveUi.Windows.View.Q<Button>("mail-player-tab"));
            await Wait(() => !frontend.LiveUi.MailBusy, "native inbox waits for its real page");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("mail-compose"));
            var view = frontend.LiveUi.Windows.View;
            view.Q<TextField>("mail-subject").value = "Unity native mail";
            view.Q<TextField>("mail-body").value = "РџСЂРѕРІРµСЂРєР° РєРЅРѕРїРѕРє Unity Рё РІР»РѕР¶РµРЅРёР№.";
            view.Q<TextField>("mail-taros").value = "10";
            Submit(view.Q<Button>("mail-inventory-1")); ConfirmQuantity();
            await Frames(8); Capture(uiTexture, "mail-compose");
            int money = frontend.LiveState.Snapshot.Taros; peerFrames.Clear();
            Submit(frontend.LiveUi.Windows.View.Q<Button>("mail-send")); Submit(frontend.Root.Q<Button>("prompt-confirm"));
            await Wait(() => !frontend.LiveUi.MailBusy && frontend.LiveState.Snapshot.Taros == money - 80 && frontend.LiveState.Snapshot.Inventory[1].IsEmpty,
                "native send button commits postage, attached Taros and the sender slot");
            await peer.ListMailAsync(1);
            await Wait(() => peerFrames.Any(f => f.PacketType == ProtocolMail.ListOk), "native outgoing mail is visible in the peer inbox");
            ProtocolMail.TryDecode(peerFrames.Last(f => f.PacketType == ProtocolMail.ListOk), out var page);
            long index = page.Summaries.Single().Index; peerFrames.Clear(); await peer.TakeAllMailItemsAsync(index);
            await Wait(() => peerFrames.Any(f => f.PacketType == 0x31000061), "peer receives the native-composed item through give-item acknowledgment");
            var given = peerFrames.Last(f => f.PacketType == 0x31000061); int slot = Protocol0104.Read32(given.Payload, 4); var item = ProtocolServices.Item(given.Payload, 8);
            Check(item.ItemId == 67, "native-composed attachment keeps its accepted item identity");
            peerFrames.Clear(); await peer.SendMailAsync(frontend.LiveState.Snapshot.CharacterUid, "РћС‚РІРµС‚ RustyFusion", "РџСЂРµРґРјРµС‚ РІРѕР·РІСЂР°С‰С‘РЅ.", 5, new[] { new MailAttachment(slot, item) });
            await Wait(() => peerFrames.Any(f => f.PacketType == ProtocolMail.SendOk), "peer sends an item and Taros back to the native client");
            await Wait(() => frontend.LiveUi.UnreadMail > 0, "native mailbox receives the new-mail notification");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("mail-refresh"));
            await Wait(() => !frontend.LiveUi.MailBusy && frontend.LiveUi.Windows.View.Query<Button>().ToList().Any(b => b.name.StartsWith("mail-row-")), "native inbox renders the incoming email row");
            Submit(frontend.LiveUi.Windows.View.Query<Button>().ToList().First(b => b.name.StartsWith("mail-row-")));
            await Wait(() => !frontend.LiveUi.MailBusy && frontend.LiveUi.Windows.View.Q<Button>("mail-attachment-1").enabledInHierarchy, "native read action exposes the returned item and UTF-16 body");
            await Frames(8); Capture(uiTexture, "mail-read");
            int free = frontend.LiveState.Snapshot.Inventory.First(i => i.IsEmpty).Slot;
            Submit(frontend.LiveUi.Windows.View.Q<Button>("mail-take-all"));
            await Wait(() => !frontend.LiveUi.MailBusy && frontend.LiveState.Snapshot.Inventory[free].ItemId == 67, "native take-all button commits the server-selected inventory destination");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("mail-take-taros"));
            await Wait(() => !frontend.LiveUi.MailBusy && frontend.LiveState.Snapshot.Taros == money - 75, "native Taros claim updates the actual HUD wallet");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("mail-delete")); Submit(frontend.Root.Q<Button>("prompt-confirm"));
            await Wait(() => !frontend.LiveUi.MailBusy && !frontend.LiveUi.Windows.View.Query<Button>().ToList().Any(b => b.name.StartsWith("mail-row-")), "native delete confirmation removes the acknowledged email from the inbox");
            frontend.LiveUi.Windows.Close();
        }

        async Task OpenContactsFromChat()
        {
            Check(frontend.LiveUi.Windows.Open(GameplayWindow.NanoCom), "the player can open NanoCom");
            var chat = FFView.RequireClass<VisualElement>(frontend.Root, "ff-chat-root");
            await Frames(2);
            Submit(FFView.RequireClass<Button>(chat, "ff-chat-friend"));
            var contacts = FFView.RequireClass<Button>(chat, "ff-chat-social");
            var list = FFView.RequireClass<VisualElement>(chat, "buddy-list-window");
            await Wait(() => contacts.enabledInHierarchy && list.resolvedStyle.display == DisplayStyle.Flex &&
                contacts.resolvedStyle.display == DisplayStyle.Flex, "the Buddy list offers Friends and Group management");
            Submit(contacts);
            await Wait(() => frontend.LiveUi.Windows.Current == GameplayWindow.Contacts,
                "Friends and Group management opens from NanoCom");
        }

        async Task CreateFaceRoster(int port)
        {
            var catalog = new FFOne.Creation.CreationCatalog();
            using var client = new FusionClient();
            await client.LoginAsync("127.0.0.1", port, "unityfaces", "test-only-password");
            string[] names = { "Bruno", "Clara", "David", "Emily" };
            for (int id = 11; id <= 14; id++)
            {
                int gender = id % 2 == 1 ? 1 : 2;
                int eye = id < 13 ? 1 : 10;
                var face = catalog.Choices("face", gender).Single(row => (int)row["value"] == id);
                var hair = catalog.Choices("hair", gender).First();
                var shirt = catalog.Choices("shirt", gender).First();
                var pants = catalog.Choices("pants", gender).First();
                var shoes = catalog.Choices("shoes", gender).First();
                Check((int)face["creationIndex"] == (id < 13 ? 7 : 8), "the creator offers the original row for face " + id);
                var character = await client.CreateCharacterAsync(new CharacterCreation
                {
                    Slot = id - 10, FirstName = names[id - 11], LastName = "Facecheck",
                    Style = new CharacterStyle { Gender = gender, FaceStyle = id, EyeColor = eye, HairStyle = (int)hair["value"] },
                    FaceStyleIndex = (int)face["creationIndex"], HairStyleIndex = (int)hair["creationIndex"],
                    UpperBodyId = (int)shirt["value"], UpperBodyIndex = (int)shirt["creationIndex"],
                    LowerBodyId = (int)pants["value"], LowerBodyIndex = (int)pants["creationIndex"],
                    FootId = (int)shoes["value"], FootIndex = (int)shoes["creationIndex"]
                });
                Check(character.Style.AppearanceComplete && character.Style.Gender == gender &&
                    character.Style.FaceStyle == id && character.Style.EyeColor == eye,
                    "the login server accepts and returns face " + id);
            }
        }

        async Task Barber(bool checkFaces = false)
        {
            NetworkEntityView npc = null;
            await Wait(() => frontend.LiveWorld.IsReady && (npc = frontend.LiveWorld.Replicas.Actors.FirstOrDefault(actor =>
                actor && actor.Entity.Kind == WorldEntityKind.Npc && actor.Entity.NpcType == 3470 && actor.CanInteract)),
                "the barber fixture is in the client's interest set");
            await frontend.LiveMoveTo(npc.Entity.X - 200, npc.Entity.Y, npc.Entity.Z);
            await Frames(4);
            var preview = frontend.GetComponent<PreviewStage>();
            int wallet = frontend.LiveState.Snapshot.Taros;
            VisualElement View() => frontend.LiveUi.Windows.View;
            VisualElement Field(string field) => View().Q(className: "barber-" + field);
            Button Control(string role) => View().Q<Button>(className: "barber-" + role);
            Button Next(string field) => Field(field)?.Q<Button>(className: "barber-next");
            Button Previous(string field) => Field(field)?.Q<Button>(className: "barber-prev");
            string Value(string field) => Field(field).Q<Label>(className: "barber-value").text;
            int Total() => int.Parse(View().Q<Label>(className: "barber-total").text);

            void Press(Button button)
            {
                if (button == null || button.panel.Pick(button.worldBound.center) != button)
                    throw new InvalidOperationException("Unreachable barber control: " + button);
                Submit(button);
            }

            async Task ShowDraft(string phase)
            {
                await Wait(() => preview.DraftReady && View().Q<Image>(className: "barber-avatar").image,
                    "the barber presents the current draft: " + phase);
                await Frames(4);
                Check(Control("continue").enabledInHierarchy == (Total() > 0 && Total() <= wallet),
                    "the barber enables payment only for an affordable, nonzero total: " + phase);
                Capture(uiTexture, "barber-" + phase);
            }

            async Task Open(string phase)
            {
                Check(frontend.TryTalkToNpc(npc) && frontend.LiveUi.Windows.Current == GameplayWindow.NpcServices,
                    "the barber service menu opens at interaction range");
                await Frames(4);
                Submit(View().Q<Button>("npc-barber"));
                await Wait(() => frontend.LiveUi.Windows.Current == GameplayWindow.Barber &&
                    received.Contains(ProtocolBarber.Quote) && Next("hair")?.enabledInHierarchy == true,
                    "the barber opens and enables editing after a real quote");
                await ShowDraft(phase);
                Check(Total() == 0 && !Control("reset").enabledInHierarchy && !string.IsNullOrWhiteSpace(Value("hair")),
                    "the barber opens with a named hairstyle, an empty quote and reset disabled");
            }

            async Task TapCamera(string role)
            {
                var button = Control(role);
                Check(button.panel.Pick(button.worldBound.center) == button, "the barber camera control is reachable: " + role);
                Submit(button);
                // Hold controls cap movement per frame, even when the previous capture was slow.
                float elapsed = 0;
                while (elapsed < .2f)
                {
                    await Task.Yield();
                    elapsed += Mathf.Min(Time.unscaledDeltaTime, 1f / 30);
                }
                Capture(uiTexture, "barber-" + role);
            }

            await Open("initial");
            if (checkFaces)
            {
                string Localized(string key)
                {
                    string text = FFOne.Content.LocalizationCatalog.Lookup(key, frontend.Language);
                    if (text == key) throw new InvalidOperationException("Missing translation: " + key);
                    return FFStyle.Caption(text);
                }

                async Task Face(Button change, int id)
                {
                    Press(change);
                    await ShowDraft("face-" + id);
                    bool male = id % 2 == 1;
                    bool numbered = id >= 13;
                    string gender = male ? "male" : "female";
                    string expectedName = Localized($"content.appearance.{gender}.face.{(numbered ? 8 : 7)}.name");
                    Check(preview.DraftGender == (male ? 1 : 2) && Value("face") == expectedName,
                        "the barber displays the localized face name: " + id);
                    string heading = Localized(numbered ? "ui.character_create.eye_variant" : "ui.barber.eye");
                    Check(Field("eye-heading") is Label caption && caption.text == heading,
                        "the eye choice has the correct heading: " + id);
                    Check(Field("cost-eye").Q<Label>(className: "barber-item").text == heading,
                        "the receipt uses the same eye description as the selector: " + id);

                    // Each face ends on eye 10, so return to the first page before checking the next face.
                    if (id != 13) Press(Previous("eye"));
                    for (int page = 0; page < 2; page++)
                    {
                        if (page == 1) Press(Next("eye"));
                        await Frames(3);
                        var swatches = Field("eye").Query<Button>(className: "barber-swatch").ToList();
                        Check(swatches.Count == 5 && swatches.Select((button, i) =>
                            button.text == (numbered ? (page * 5 + i + 1).ToString() : "")).All(matches => matches),
                            $"face {id} displays the correct eye swatches on page {page + 1}");
                        for (int i = 0; i < swatches.Count; i++)
                        {
                            int eye = page * 5 + i + 1;
                            Press(swatches[i]);
                            await ShowDraft($"face-{id}-eye-{eye}");
                            string texture = $"{(male ? "m" : "f")}_face_{(numbered ? "008" : "007")}_{(char)('a' + eye - 1)}";
                            var model = preview.DraftCamera.transform.parent.GetComponentInChildren<FFOne.Content.NativeAvatarPreview>();
                            Check(model.GetComponentsInChildren<SkinnedMeshRenderer>().Where(r => r.enabled)
                                .SelectMany(r => r.sharedMaterials).Any(mat => mat && mat.HasProperty("_MainTex") &&
                                    mat.GetTexture("_MainTex")?.name == texture),
                                "the mirror uses the selected eye texture: " + texture);
                            Check(Total() == (male ? 100 : 700) + (eye == 1 ? 0 : 50),
                                $"face {id} eye {eye} has the correct price");
                        }
                    }
                }

                await Face(Previous("face"), 13);
                await Face(Previous("face"), 11);
                await Face(Control("girl"), 12);
                await Face(Next("face"), 14);
                Press(Control("continue"));
                await Wait(() => !frontend.LiveUi.Windows.IsOpen && received.Contains(ProtocolBarber.Result) &&
                    frontend.LiveState.Snapshot.Taros == wallet - 750, "the barber confirms face 14 and eye 10 for 750 Taros");
                await Frames(8);
                Capture(uiTexture, "barber-face-committed");
                return;
            }
            string originalHair = Value("hair");
            var camera = preview.DraftCamera.transform;
            var avatar = camera.parent.GetComponentInChildren<FFOne.Content.NativeAvatarPreview>().transform;
            float yaw = avatar.localEulerAngles.y;
            var position = camera.position;
            await TapCamera("rotate-left");
            Check(Mathf.Abs(Mathf.DeltaAngle(yaw, avatar.localEulerAngles.y)) > .1f, "the barber rotates the avatar");
            await TapCamera("rotate-right");
            Check(Mathf.Abs(Mathf.DeltaAngle(yaw, avatar.localEulerAngles.y)) < .1f, "the opposite arrow restores the avatar rotation");
            await TapCamera("zoom-in");
            Check(Vector3.Distance(position, camera.position) > .0001f, "the barber zooms in");
            await TapCamera("zoom-out");
            Check(Vector3.Distance(position, camera.position) < .0001f, "zoom out restores the barber camera");

            Press(Next("hair"));
            await ShowDraft("draft");
            Check(Value("hair") != originalHair && Total() > 0, "the barber next action changes the draft hair style and price");
            string face = Value("face");
            Press(Next("face"));
            await ShowDraft("face");
            Check(Value("face") != face, "the barber changes the face on the same screen");
            bool bodyAvailable = Control("girl")?.worldBound.width > 0 && Control("girl").enabledInHierarchy;
            foreach (string field in bodyAvailable ? new[] { "hair_color", "eye", "skin" } : new[] { "hair_color", "eye" })
            {
                int previous = Total();
                Press(Previous(field));
                await Frames(3);
                Check(Field(field).Q(className: "creation-swatch-active") == null && Total() == previous,
                    "the previous palette page keeps the chosen color and price: " + field);
                Capture(uiTexture, "barber-previous-" + field);
                Press(Next(field));
                await Frames(3);
                Check(Field(field).Q(className: "creation-swatch-active") != null && Total() == previous,
                    "returning to the original page restores the selection marker: " + field);
                Press(Next(field));
                await Frames(3);
                Check(Field(field).Q(className: "creation-swatch-active") == null && Total() == previous,
                    "turning a palette page does not change the draft: " + field);
                Capture(uiTexture, "barber-page-" + field);
                Press(Field(field).Q<Button>(className: "barber-swatch"));
                await ShowDraft(field);
                Check(Field(field).Q(className: "creation-swatch-active") != null && Total() > previous,
                    "the new swatch is marked and priced: " + field);
            }
            if (bodyAvailable)
            {
                int withHeight = 0;
                foreach (string field in new[] { "height", "body" })
                {
                    string before = Value(field);
                    Press(Next(field));
                    await ShowDraft(field);
                    Check(Value(field) != before, "the barber updates the named body choice: " + field);
                    if (field == "height") withHeight = Total();
                    else Check(Total() == withHeight, "height and build share a single body charge");
                }
                int gender = preview.DraftGender;
                Press(Control(gender == 1 ? "girl" : "boy"));
                await ShowDraft("gender");
                Check(preview.DraftGender != gender, "the barber presents the other gender in the mirror");
                Press(Control(gender == 1 ? "boy" : "girl"));
                await ShowDraft("gender-back");
                Check(preview.DraftGender == gender && Total() == withHeight,
                    "switching gender back removes the gender charge");
            }

            Press(Control("reset"));
            await ShowDraft("reset");
            Check(Value("hair") == originalHair && Total() == 0 && !Control("reset").enabledInHierarchy,
                "reset restores the original appearance and clears every charge");
            foreach (string field in bodyAvailable ? new[] { "hair", "face", "height", "body" } : new[] { "hair", "face" })
            {
                string original = Value(field);
                Press(Previous(field));
                await ShowDraft("previous-" + field);
                Check(Value(field) != original && Total() > 0, "previous selects a different option: " + field);
                Press(Next(field));
                await ShowDraft("restore-" + field);
                Check(Value(field) == original && Total() == 0, "next restores the original option and price: " + field);
            }
            Press(Next("hair"));
            await ShowDraft("before-close");
            Press(Control("close"));
            Check(!frontend.LiveUi.Windows.IsOpen && frontend.LiveState.Snapshot.Taros == wallet,
                "leaving the barber without confirming preserves Taros");
            await Frames(4); Capture(uiTexture, "barber-cancelled");
            await Open("reopened");
            Check(Value("hair") == originalHair, "reopening the barber discards the cancelled hairstyle");
            Press(Next("hair"));
            await ShowDraft("review");
            string quote = Field("cost-hair").Q<Label>(className: "barber-price").text;
            Check(int.TryParse(quote, out int cost) && cost > 0 && cost <= wallet && cost == Total(),
                "the hairstyle review shows an affordable, nonzero server quote matching the total");
            Press(Control("continue"));
            await Wait(() => !frontend.LiveUi.Windows.IsOpen && received.Contains(ProtocolBarber.Result) &&
                frontend.LiveState.Snapshot.Taros == wallet - cost, "the barber receipt confirms the change and deducts its quoted price");
            await Frames(8); Capture(uiTexture, "barber-committed");
        }

        async Task Combat()
        {
            var mob = frontend.LiveWorld.Replicas.Session.Entities.First(e => e.Kind == WorldEntityKind.Npc && e.NpcType == 1 && e.Hp > 0);
            int nanoId = frontend.LiveState.Snapshot.NanoSlots[0];
            int stamina = frontend.LiveState.Snapshot.Nanos.Single(n => n.Id == nanoId).Stamina;
            await frontend.Session.ActivateNanoAsync(0);
            await Wait(() => frontend.LiveState.Snapshot.ActiveNanoSlot == 0, "native HUD applies the server Nano activation");
            await frontend.Session.UseNanoSkillAsync(new[] { mob.Id }, mob.Id);
            await Wait(() => received.Contains(ProtocolNanoSkill.Success) && frontend.LiveState.Snapshot.Nanos.Single(n => n.Id == nanoId).Stamina < stamina,
                "native HUD applies the real Nano skill stamina result");
            await frontend.LiveMoveTo(mob.X - 100, mob.Y, mob.Z);
            int hp = mob.Hp;
            await frontend.Session.AttackNpcsAsync(new[] { mob.Id });
            await Wait(() => received.Contains(ProtocolGameplay.AttackSuccess) && frontend.LiveWorld.Replicas.Session.TryGet(WorldEntityKind.Npc, mob.Id, out var changed) && changed.Hp < hp,
                "native world applies the authoritative basic attack target HP");
            await ObserveMobAttack(mob.Id);
            await Wait(() => frontend.LiveState.Snapshot.Hp == 0 && frontend.LiveRevivePrompt != null,
                "native NPC combat reaches zero HP and opens the real revival dialog");
            await Frames(8); Capture(uiTexture, "death");
            bool automatic = Environment.GetCommandLineArgs().Contains("--automatic-revival");
            if (automatic)
            {
                await Wait(() => frontend.LiveReviveCountdown == 1,
                    "automatic revival keeps the countdown visible near its end");
                Capture(uiTexture, "revival-countdown");
            }
            else
            {
                var confirm = frontend.LiveRevivePrompt.Q<Button>("prompt-confirm");
                Check(confirm != null && confirm.enabledInHierarchy, "revival dialog exposes its enabled confirmation");
                using var submit = NavigationSubmitEvent.GetPooled();
                submit.target = confirm; confirm.SendEvent(submit);
            }
            await Wait(() => received.Contains(ProtocolGameplay.RegenSuccess) && frontend.LiveState.Snapshot.Hp > 0 && frontend.LiveRevivePrompt == null,
                automatic ? "automatic revival reaches the living server post-state without submitting a button"
                    : "revival dialog sends the request and native HUD applies the living server post-state");
            Check(Vector3.Distance(frontend.LiveWorld.Player.position, frontend.LiveState.Snapshot.WorldPosition) < .2f,
                "revived world position agrees with the HUD after authoritative relocation");
            await Frames(8); Capture(uiTexture, "revived");
        }

        async Task CorruptionCombat()
        {
            var world = frontend.LiveWorld;
            var state = frontend.LiveState;
            NetworkEntityView mob = null;
            await Wait(() => world.IsReady && (mob = world.Replicas.Actors.FirstOrDefault(a => a.Hostile &&
                a.Entity.NpcType == 249 && a.Entity.X == 627302 && a.Entity.Y == 134333)) && mob.NpcAnimator &&
                mob.GetComponentInChildren<Renderer>(), "level 2 Fusion Spawn loaded outside aggro range");
            await frontend.Session.ActivateNanoAsync(0);
            await Wait(() => state.Snapshot.ActiveNanoSlot == 0 && state.Snapshot.NanoSlots[0] == 1 && world.LocalNano.Model,
                "Blastons Nano 1 is active and visible");

            int Stamina() => state.Snapshot.Nanos.Single(n => n.Id == 1).Stamina;
            int before = 0;
            float readyAt = 0;
            ProtocolFrame ready = null, hit = null;
            void OnAttack(NetworkEvent e)
            {
                if (!e.IsShard || e.Kind != NetworkEventKind.Packet || hit != null) return;
                // Gameplay applies each frame first. Track normal wear up to the last tick before HIT.
                if (e.Frame.PacketType is ProtocolGameplay.Tick or ProtocolGameplay.NanoActiveSuccess) before = Stamina();
                if (e.Frame.PacketType is not (0x31000023 or ProtocolNpcSkill.Corruption) ||
                    Protocol0104.Read32(e.Frame.Payload, 0) != mob.Entity.Id) return;
                if (e.Frame.PacketType == 0x31000023 && ready == null)
                {
                    ready = e.Frame;
                    readyAt = Time.realtimeSinceStartup;
                    before = Stamina();
                }
                else if (e.Frame.PacketType == ProtocolNpcSkill.Corruption) hit = e.Frame;
            }
            frontend.NetworkEventReceived += OnAttack;
            try
            {
                var view = world.View.transform;
                var position = WorldCoordinates.FromServer(mob.Entity.X, mob.Entity.Y, mob.Entity.Z);
                var approach = WorldCoordinates.ToServer(position - view.right * 1.3f -
                    Vector3.ProjectOnPlane(view.forward, Vector3.up).normalized * .9f);
                await frontend.LiveMoveTo(approach.x, approach.y, mob.Entity.Z);
                await Wait(() => ready != null, "the nearby Fusion Spawn starts Corruption");
                Check(Protocol0104.Read16(ready.Payload, 4) == 118 && Protocol0104.Read16(ready.Payload, 6) == 0,
                    "skill 118 announces Adaptium against Blastons");
                while (Time.realtimeSinceStartup - readyAt < .6f) await Task.Yield();
                var warning = mob.GetComponentsInChildren<NativeCombatEffect>().FirstOrDefault(f => f.name == "Native combat ES530");
                Check(warning && hit == null, $"ES530 is attached to the caster at +{Time.realtimeSinceStartup - readyAt:F2}s");
                Capture(worldTexture, "corruption-ready");
                Capture(uiTexture, "corruption-ready-hud");
                await Wait(() => hit != null, "the announced attack resolves");
                Check(ProtocolNpcSkill.TryDecode(hit, out var effects) && effects.Count == 1,
                    "the Corruption hit carries one result");
                var result = effects[0];
                Check(result.Id == state.Snapshot.PlayerId && result.Kind == WorldEntityKind.Player &&
                    result.Corruption == CorruptionOutcome.Lose && result.NanoId == 1 &&
                    result.NanoStamina == before - 90 && !result.NanoDeactivated,
                    $"Corruption drains 90 stamina from Nano 1 ({before} to {result.NanoStamina})");
                await Frames(3);
                Check(!warning && state.Snapshot.ActiveNanoSlot == 0 && Stamina() <= result.NanoStamina &&
                    Stamina() > 0, $"warning cleared and active Nano 1 shows {Stamina()} stamina");
                Capture(worldTexture, "corruption-hit");
                Capture(uiTexture, "corruption-hit-hud");

                async Task CheckResponse(int firstSlot, int style, int responseSlot, string capture)
                {
                    ready = hit = null;
                    await frontend.Session.ActivateNanoAsync(firstSlot);
                    await Wait(() => state.Snapshot.ActiveNanoSlot == firstSlot, $"summoned Nano in slot {firstSlot}");
                    await Wait(() => ready != null, "next Corruption warning");
                    Check(Protocol0104.Read16(ready.Payload, 6) == style, $"counter style {style} selected for slot {firstSlot}");
                    while (Time.realtimeSinceStartup - readyAt < .6f) await Task.Yield();
                    Check(mob.GetComponentsInChildren<NativeCombatEffect>().Any(f => f.name == "Native combat ES" + (530 + style)),
                        $"ES{530 + style} warning on the same caster");
                    Capture(worldTexture, capture);
                    int hp = state.Snapshot.Hp;
                    int power = state.Snapshot.Nanos.Single(n => n.Id == 9).Stamina;
                    await frontend.Session.ActivateNanoAsync(responseSlot);
                    await Wait(() => state.Snapshot.ActiveNanoSlot == responseSlot, "changed Nano during windup");
                    Check(hit == null, "response arrived before impact");
                    await Wait(() => hit != null, "attack resolved after the change");
                    Check(ProtocolNpcSkill.TryDecode(hit, out var reply) && reply.Count == 1, "one Corruption response");
                    var outcome = reply[0];
                    int damage = Protocol0104.Read32(hit.Payload, 24 + 12);
                    if (responseSlot < 0)
                        Check(outcome.NanoId == 0 && outcome.Hp < hp && damage > 0 && state.Snapshot.Nanos.Single(n => n.Id == 9).Stamina >= power - 2,
                            "recalling the Nano avoids the drain but the player still takes damage");
                    else
                        Check(outcome.Corruption == CorruptionOutcome.Win && outcome.NanoId == 1 &&
                            outcome.NanoStamina == Math.Min(before + 45, 150) && damage == 0,
                            $"Blastons counters Cosmix ({outcome.Corruption}, Nano {outcome.NanoId}, {before} to {outcome.NanoStamina}, damage {damage})");
                }
                await CheckResponse(1, 1, -1, "corruption-recall");
                await CheckResponse(2, 2, 0, "corruption-counter");
            }
            finally { frontend.NetworkEventReceived -= OnAttack; }
        }

        async Task ActorAnimationCombat()
        {
            var world = frontend.LiveWorld;
            WorldEntity mob = null;
            await Wait(() => (mob = world.Replicas.Session.Entities.FirstOrDefault(entity =>
                entity.Kind == WorldEntityKind.Npc && entity.NpcType == 1 && entity.Hp > 0)) != null,
                "the fixture mob enters real server interest");
            await frontend.LiveMoveTo(mob.X - 100, mob.Y, mob.Z);
            await frontend.Session.AttackNpcsAsync(new[] { mob.Id });
            await Wait(() => received.Contains(ProtocolGameplay.AttackSuccess) &&
                world.Replicas.Session.TryGet(WorldEntityKind.Npc, mob.Id, out var postState) && postState.Hp < mob.Hp,
                "a real player attack updates the live mob's health");
            await ObserveMobAttack(mob.Id);
        }

        async Task ObserveMobAttack(int id)
        {
            NetworkEntityView replica = null;
            await Wait(() => (replica = frontend.LiveWorld.Replicas.Actors.FirstOrDefault(actor =>
                actor.Entity.Kind == WorldEntityKind.Npc && actor.Entity.Id == id)) && replica.NpcAnimator &&
                replica.NpcAnimator.Animator.runtimeAnimatorController, "the live mob loaded its authored Animator Controller");
            await Wait(() => replica && (replica.NpcAnimator.CurrentClip is "melee1" or "melee2" or "attack1") &&
                replica.NpcAnimator.MotionTime > .02f, "a real server attack starts and advances the native mob attack clip");
        }

        void Update()
        {
            if (peer == null) return;
            while (peer.TryDequeueEvent(out var e))
            {
                if (e.Kind == NetworkEventKind.Disconnected && !finished) Debug.LogWarning("Acceptance peer: " + e.Message);
                if (e.IsShard && e.Kind == NetworkEventKind.Packet)
                { peerFrames.Add(e.Frame); if (ProtocolSocial.TryDecode(e.Frame, out var u)) peerSocial.Apply(u); }
            }
        }
        void LateUpdate()
        {
            if (finished || !worldTexture) return;
            foreach (var camera in FindObjectsByType<Camera>(FindObjectsInactive.Exclude))
            {
                if (!camera.enabled || !camera.targetTexture) continue;
                var request = new UniversalRenderPipeline.SingleCameraRequest { destination = camera.targetTexture };
                if (RenderPipeline.SupportsRenderRequest(camera, request)) RenderPipeline.SubmitRenderRequest(camera, request);
            }
        }
        async Task Wait(Func<bool> condition, string description)
        {
            float until = Time.realtimeSinceStartup + 120;
            while (!condition()) { if (Time.realtimeSinceStartup > until) throw new TimeoutException(description); await Task.Yield(); }
            Check(true, description);
        }
        static async Task Frames(int count) { for (int i = 0; i < count; i++) await Task.Yield(); }
        void Check(bool valid, string description)
        { if (!valid) throw new InvalidOperationException(description); checks.Add(description); Debug.Log("LIVE CHECK: " + description); }
        void Capture(RenderTexture texture, string name, RenderTexture background = null)
        {
            var image = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false); var previous = RenderTexture.active;
            try
            {
                RenderTexture.active = texture; image.ReadPixels(new Rect(0, 0, texture.width, texture.height), 0, 0); image.Apply();
                if (background)
                {
                    var ui = image.GetPixels();
                    RenderTexture.active = background;
                    image.ReadPixels(new Rect(0, 0, texture.width, texture.height), 0, 0); image.Apply();
                    var scene = image.GetPixels();
                    // UI Toolkit writes premultiplied color into the panel texture.
                    for (int i = 0; i < scene.Length; i++)
                    {
                        scene[i] = ui[i] + scene[i] * (1 - ui[i].a);
                        scene[i].a = 1;
                    }
                    image.SetPixels(scene); image.Apply();
                }
                int colors = image.GetPixels32().Where((_, i) => i % 32 == 0).Select(c => (c.r, c.g, c.b)).Distinct().Count();
                Check(colors > 20, name + " has rendered pixels (" + colors + " colors)");
                File.WriteAllBytes(Path.Combine(directory, name + ".png"), image.EncodeToPNG());
            }
            finally { RenderTexture.active = previous; Destroy(image); }
        }
        void Write(bool passed, string error)
        {
            if (directory == null) return;
            File.WriteAllText(Path.Combine(directory, "result.json"), JsonConvert.SerializeObject(new { passed, checks,
                contentComplete = contentErrors.Count == 0, contentErrors = contentErrors.Distinct().ToArray(), error }, Formatting.Indented));
        }
        void OnDestroy()
        {
            if (frontend) frontend.NetworkEventReceived -= Observe;
            peer?.Dispose();
            if (worldTexture) { worldTexture.Release(); Destroy(worldTexture); }
            if (uiTexture) { uiTexture.Release(); Destroy(uiTexture); }
            if (panel) Destroy(panel);
        }
    }
}
#endif
