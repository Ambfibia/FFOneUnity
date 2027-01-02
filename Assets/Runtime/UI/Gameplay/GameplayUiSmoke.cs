#if UNITY_EDITOR || DEBUG
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Creation;
using FFOne.Integration;
using FFOne.Gameplay;
using FFOne.Network;
using FFOne.World;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;
using CharacterInfo = FFOne.Network.CharacterInfo;

namespace FFOne.UI
{
    // Measure the geometry attachments before URP resolves them for UI Toolkit.
    internal sealed class PreviewSamplesPass : ScriptableRenderPass
    {
        readonly Dictionary<RenderTexture, (int Color, int Depth)> samples = new();

        internal void Enqueue(ScriptableRenderContext context, Camera camera)
        {
            if (camera.cameraType == CameraType.Preview && camera.targetTexture &&
                camera.TryGetComponent<UniversalAdditionalCameraData>(out var data))
                data.scriptableRenderer.EnqueuePass(this);
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var resources = frame.Get<UniversalResourceData>();
            var target = frame.Get<UniversalCameraData>().camera.targetTexture;
            samples[target] = (graph.GetRenderTargetInfo(resources.activeColorTexture).msaaSamples,
                graph.GetRenderTargetInfo(resources.activeDepthTexture).msaaSamples);
        }

        internal (int Color, int Depth) Read(RenderTexture target) =>
            samples.TryGetValue(target, out var value) ? value : default;
    }

    /// <summary>Opt-in shipped-player acceptance using explicit local protocol fixtures, without login or sockets.</summary>
    [DefaultExecutionOrder(1000)]
    public sealed class GameplayUiSmoke : MonoBehaviour
    {
        FrontendController frontend;
        RetrobutionAudioController audioController;
        PreviewStage preview;
        VisualElement root, container;
        GameplayUiController ui;
        GameplayUiSession session;
        GameplayTradeSession trade;
        RenderTexture target;
        PanelSettings panel;
        bool finished;
        float deadline;
        int chatSends, itemSends, acceptSends, confirmSends, tradeChatSends;
        string sentChat, sentTradeChat;
        readonly PreviewSamplesPass previewSamples = new();
        readonly WaitForSeconds nanoAnimationDelay = new(.45f);
        readonly WaitForSeconds drawerOpeningDelay = new(.1f);
        readonly WaitForSeconds drawerSettleDelay = new(.5f);
        readonly WaitForSeconds nanoComOpenDelay = new(.55f);
        readonly WaitForSeconds dungeonMenuDelay = new(.6f);
        readonly WaitForSeconds drawerClosingStep = new(.3f);
        readonly WaitForSecondsRealtime realtimeWait = new(0);

        // Exercise yields these waits sequentially. A realtime wait tracks its own deadline.
        WaitForSecondsRealtime WaitRealtime(float seconds)
        {
            realtimeWait.waitTime = seconds;
            return realtimeWait;
        }

        void OnEnable() => RenderPipelineManager.beginCameraRendering += previewSamples.Enqueue;
        void OnDisable() => RenderPipelineManager.beginCameraRendering -= previewSamples.Enqueue;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Run()
        {
            if (!Debug.isDebugBuild) return;
            if (Environment.GetCommandLineArgs().Contains("--gameplay-ui-smoke"))
                new GameObject("Gameplay UI player validation").AddComponent<GameplayUiSmoke>();
        }

        IEnumerator Start()
        {
            deadline = Time.realtimeSinceStartup + 120;
            // Drive the iterator explicitly: Unity otherwise logs a coroutine exception
            // without returning a failing process exit code to build validation.
            var exercise = Exercise();
            while (!finished)
            {
                object next;
                try
                {
                    if (!exercise.MoveNext()) break;
                    next = exercise.Current;
                }
                catch (Exception error) { Fail(error); yield break; }
                yield return next;
            }
        }

        void Update()
        {
            if (!finished && deadline > 0 && Time.realtimeSinceStartup > deadline)
                Fail(new TimeoutException("Gameplay UI player smoke exceeded 120 seconds."));
        }

        bool renderRequestLogged;
        void LateUpdate()
        {
            if (finished || ui == null) return;
            try
            {
                // A hidden standalone window can suppress automatic camera rendering
                // while UI Toolkit still updates its offscreen panel. Submit the same
                // URP cameras explicitly for this opt-in GPU validation only.
                foreach (var camera in FindObjectsByType<Camera>(FindObjectsInactive.Include))
                {
                    if (!camera.targetTexture) continue;
                    if (!renderRequestLogged)
                    {
                        var asset = GraphicsSettings.currentRenderPipeline;
                        Debug.Log($"GAMEPLAY EXPLICIT CAMERA: name={camera.name}, active={camera.gameObject.activeInHierarchy}, enabled={camera.enabled}, target={camera.targetTexture.name}, pipelineAsset={(asset ? asset.name : null)}, pipeline={RenderPipelineManager.currentPipeline?.GetType().Name}");
                    }
                    if (!camera.enabled || !camera.gameObject.activeInHierarchy) continue;
                    var request = new UniversalRenderPipeline.SingleCameraRequest { destination = camera.targetTexture };
                    Require(RenderPipeline.SupportsRenderRequest(camera, request), "Active pipeline does not support explicit UI preview rendering.");
                    RenderPipeline.SubmitRenderRequest(camera, request);
                }
                renderRequestLogged = true;
            }
            catch (Exception error) { Fail(error); }
        }

        IEnumerator Exercise()
        {
            float readyBy = Time.realtimeSinceStartup + 30;
            while (Time.realtimeSinceStartup < readyBy)
            {
                frontend = FindAnyObjectByType<FrontendController>();
                if (frontend && frontend.Root?.Q<Button>("create-character") != null) break;
                yield return null;
            }
            Require(frontend && frontend.Root != null, "Frontend did not initialize.");
            audioController = frontend.GetComponent<RetrobutionAudioController>();
            Require(audioController && audioController.UiEffects, "Missing UI sound source.");
            target = new RenderTexture(UiSmokeLaunch.Dimension("-screen-width", Screen.width),
                UiSmokeLaunch.Dimension("-screen-height", Screen.height), 24, RenderTextureFormat.ARGB32);
            Require(target.Create(), "Unable to create gameplay validation render target.");
            UiSmokeLaunch.VerifyLocale(frontend, target);
            string locale = UiSmokeLaunch.Locale ?? "en";
            panel = frontend.CreateCapturePanel(target);
            root = frontend.Root;
            foreach (var view in root.Children().ToArray()) view.style.display = DisplayStyle.None;
            container = new VisualElement { name = "gameplay-smoke-container" };
            container.style.position = Position.Absolute;
            container.style.left = container.style.top = container.style.right = container.style.bottom = 0;
            root.Add(container);
            session = GameplayUiValidationData.Session();
            var cues = new System.Collections.Generic.List<string>();
            int fullscreenRequests = 0;
            ui = new GameplayUiController(container, session, locale, () => { }, () => { },
                cue => { cues.Add(cue); frontend.PlayUiSound(cue); }, () => fullscreenRequests++);
            ui.Error += error => Fail(new InvalidOperationException("Gameplay UI action failed: " + error));
            ui.SetChatSender(text => { chatSends++; sentChat = text; ProtocolChat.FreeChatPayload(text); return Task.CompletedTask; });
            session.Inventory.SetItemMover((from, fromSlot, to, toSlot) => { itemSends++; return Task.CompletedTask; });
            int deleted = -1;
            session.Inventory.DeleteItem = id => { deleted = id; return Task.CompletedTask; };
            trade = new GameplayTradeSession(session.Snapshot.PlayerId);
            TradeItem offeredItem = default;
            int offerSends = 0, offerCancels = 0;
            ui.ConfigureTrade(trade, new GameplayTradeActions {
                Offer = peer => { offerSends++; return Task.CompletedTask; },
                Accept = (from, to) => { acceptSends++; ProtocolTrade.Participants(90, from, to); return Task.CompletedTask; },
                Refuse = (from, to) => Task.CompletedTask,
                Cancel = (from, to) => Task.CompletedTask,
                CancelOffer = (from, to) => { offerCancels++; return Task.CompletedTask; },
                Confirm = (from, to) => { confirmSends++; return Task.CompletedTask; },
                Cash = (from, to, amount) => Task.CompletedTask,
                AddItem = (from, to, item) => { offeredItem = item; return Task.CompletedTask; },
                RemoveItem = (from, to, item) => Task.CompletedTask,
                Chat = (from, to, text) => {
                    ProtocolTradeChat.Payload(90, from, to, text);
                    tradeChatSends++; sentTradeChat = text; return Task.CompletedTask;
                }
            });
            preview = frontend.GetComponent<PreviewStage>();
            Require(preview, "Missing native avatar preview owner.");
            ui.InventoryAvatarChanged += preview.SetGameplayAvatar;
            ui.InventoryRotationRequested += preview.Rotate;
            // Use the production gameplay owner with separate portrait/inventory views.
            // Preview uses audited creator equipment; item-icon fixtures also include
            // catalog items whose actor skin remap has not been accepted yet.
            var creation = new CreationCatalog();
            int First(string category) => (int)creation.Choices(category, 1)[0]["value"];
            var avatar = CreationCatalog.Preview(new CharacterCreation {
                Style = new CharacterStyle { Gender = 1, FaceStyle = First("face"), HairStyle = First("hair"),
                    EyeColor = 1, SkinColor = 1, HairColor = 1, Height = 2, Body = 1 },
                UpperBodyId = First("shirt"), LowerBodyId = First("pants"), FootId = First("shoes")
            });
            avatar.Uid = 9001; avatar.Slot = 1;
            preview.RefreshGameplayAppearance(avatar);
            preview.SetGameplayPortrait(ui.Hud.Portrait);
            Debug.Log("GAMEPLAY UI PLAYER SMOKE STARTED (offline fixtures; no login, chat or trade network requests)");
            yield return null; yield return null;
            float avatarBy = Time.realtimeSinceStartup + 20;
            while (Time.realtimeSinceStartup < avatarBy && ui.Hud.Portrait.image == null) yield return null;
            Require(ui.Hud.Portrait.image != null, "HUD avatar preview texture did not bind.");
            for (int frame = 0; frame < 6; frame++) yield return null;
            yield return new WaitForEndOfFrame();
            for (int i = 0; i < 3; i++)
            {
                var nanoPortrait = container.Q<Image>($"nano-{i}-portrait");
                if (nanoPortrait.image is RenderTexture) AvatarPixelEvidence(nanoPortrait, "nano-model-" + i);
            }
            AvatarPixelEvidence(ui.Hud.Portrait, "hud-avatar");
            var withPortrait = ReadPixels(target);
            ui.Hud.Portrait.style.visibility = Visibility.Hidden;
            yield return null; yield return new WaitForEndOfFrame();
            AssertCompositedAvatar(ui.Hud.Portrait, withPortrait, ReadPixels(target), "HUD portrait");
            ui.Hud.Portrait.style.visibility = Visibility.Visible;
            yield return null; yield return new WaitForEndOfFrame();
            Require(container.Q<Label>("hud-name").text == "UI Validation", "HUD name binding differs from fixture.");
            Require(container.Q<Label>("hud-level").text == "01", "HUD level lost original two-digit formatting.");
            float scale = RetrobutionLayout.HudScale(container.resolvedStyle.height);
            Require(Mathf.Abs(container.Q("hud-hp").worldBound.width - 186 * .7f * scale) < 1, "HUD health geometry differs from source fraction.");
            ValidateNanoBelt();
            var nanoFrames = Enumerable.Range(0, 3).Select(i => ReadPixels((RenderTexture)container.Q<Image>($"nano-{i}-portrait").image)).ToArray();
            yield return nanoAnimationDelay; yield return new WaitForEndOfFrame();
            for (int i = 0; i < 3; i++)
            {
                var frame = ReadPixels((RenderTexture)container.Q<Image>($"nano-{i}-portrait").image);
                int changed = frame.Where((pixel, index) => Mathf.Abs(pixel.r - nanoFrames[i][index].r) +
                    Mathf.Abs(pixel.g - nanoFrames[i][index].g) + Mathf.Abs(pixel.b - nanoFrames[i][index].b) +
                    Mathf.Abs(pixel.a - nanoFrames[i][index].a) > 24).Count();
                Require(changed > 8, "Nano model did not animate in its camera target: " + i);
                Debug.Log($"GAMEPLAY NANO ANIMATION {i}: changed pixels={changed}");
            }
            Require(container.Q("hud-exp-frame").resolvedStyle.display == DisplayStyle.None,
                "The ordinary HUD unexpectedly shows the optional EXP strip.");
            var chat = FFView.RequireClass<VisualElement>(container, "ff-chat-window");
            Require(Mathf.Abs(chat.worldBound.width - 440 * scale) < 1 &&
                Mathf.Abs(chat.worldBound.height - 150 * scale) < 1 &&
                Mathf.Abs(chat.worldBound.yMax - container.worldBound.yMax) < 1,
                "Chat was not scaled and bottom-aligned on the first HUD layout.");
            Capture("hud");
            var friendly = new GameplayTargetHud(container, "fixture");
            friendly.Bind(new object(), GameplayWorldAnnotations.NpcName(769, locale), null, false,
                null, -1, null, FFWidgets.Texture(GameplayUiCatalog.Load().NpcPortrait(769)), locale);
            yield return null; yield return new WaitForEndOfFrame();
            var disc = container.Q("fixture-target-friendly-disk");
            Require(disc.worldBound.yMax <= disc.parent.worldBound.yMax, "Friendly target disc clipped by its frame.");
            Capture("hud-friendly-target");
            friendly.Hide();
            var nanoOptions = SettingsPreferences.Defaults();
            nanoOptions["display"]["animated_nanos"] = false;
            ui.ApplyDisplayPreferences(nanoOptions);
            yield return null; yield return new WaitForEndOfFrame();
            for (int i = 0; i < 3; i++)
            {
                var icon = container.Q<Image>($"nano-{i}-portrait");
                Require(icon.image is Texture2D && Mathf.Abs(icon.worldBound.height - 72 * scale) < .8f,
                    "Static Nano icon missing or stretched: " + i);
            }
            Capture("nano-static");
            nanoOptions["display"]["animated_nanos"] = true;
            ui.ApplyDisplayPreferences(nanoOptions);
            float portraitDeadline = Time.realtimeSinceStartup + 8;
            while (Enumerable.Range(0, 3).Any(i => container.Q<Image>($"nano-{i}-portrait").image is not RenderTexture))
            {
                Require(Time.realtimeSinceStartup < portraitDeadline, "Animated Nano portraits did not resume.");
                yield return null;
            }
            yield return new WaitForEndOfFrame();
            Capture("nano-animated");
            var clock = FFView.RequireClass<Label>(container, "ff-clock-time");
            var keys = InputSystem.AddDevice<Keyboard>();
            try
            {
                InputSystem.QueueStateEvent(keys, new KeyboardState(Key.F1));
                yield return null;
                ui.Tick(0, null, false);
                Require(container.Q(className: "hud-combat-toggle") == null && !ui.Windows.IsOpen,
                    "F1 must not open the retired combat mode.");
                InputSystem.QueueStateEvent(keys, new KeyboardState());
                yield return null;
                for (int press = 0; press < 2; press++)
                {
                    InputSystem.QueueStateEvent(keys, new KeyboardState(Key.Period));
                    yield return null;
                    ui.Tick(0, null, false);
                    ui.Tick(0, null, false);
                    Require(cues.Count == press + 1 && cues.Last() == "tab_click01",
                        "Each period key press should play exactly one clock sound.");
                    Require(press == 0 ? clock.text == "-- ms" : clock.text.Contains(":"),
                        "Period did not alternate the offline latency and the local time.");
                    InputSystem.QueueStateEvent(keys, new KeyboardState());
                    yield return null; yield return new WaitForEndOfFrame();
                    if (press == 0) Capture("hud-ping");
                }
            }
            finally { InputSystem.RemoveDevice(keys); }
            cues.Clear();
            var hints = ExerciseFirstUse(locale);
            while (hints.MoveNext()) yield return hints.Current;
            ui.Hud.ShowConditions(GameplayHudController.Infection);
            yield return null; yield return new WaitForEndOfFrame();
            var infection = FFView.RequireClass<VisualElement>(container, "gameplay-buff-cell");
            var symbol = FFView.RequireClass<Image>(infection, "gameplay-buff-icon");
            Require(symbol.image && Mathf.Abs(symbol.resolvedStyle.width - 20) < 1 &&
                Mathf.Abs(symbol.resolvedStyle.height - 20) < 1, "The infection icon lost its compact size.");
            Capture("hud-infection");
            ui.Hud.ShowConditions(0);
            var attackResult = new ProtocolFrame(ProtocolGameplay.AttackSuccess, ProtocolTravel.Words(session.Snapshot.WeaponBattery, 0));
            session.ApplyFrame(attackResult);
            ui.ReceiveCombat(attackResult);
            ui.UpdateTarget(null, null, null, false);
            yield return null; yield return new WaitForEndOfFrame();
            var dangerImage = FFView.RequireClass<Image>(container, "ff-combat-danger");
            var frameOverlay = FFView.RequireClass<Image>(container, "ff-combat-frame");
            Require(session.Combat.Active && dangerImage.resolvedStyle.display == DisplayStyle.None &&
                frameOverlay.resolvedStyle.display == DisplayStyle.None, "Firing a weapon displayed an incoming damage warning.");
            Capture("combat-own-shot");
            session.ApplyFrame(new ProtocolFrame(ProtocolGameplay.NpcAttack,
                ProtocolTravel.Words(7, 1, 1, session.Snapshot.PlayerId, 0, 1, session.Snapshot.Hp - 1, 0)));
            ui.UpdateTarget(null, null, null, false);
            yield return null; yield return new WaitForEndOfFrame();
            Require(dangerImage.resolvedStyle.display == DisplayStyle.Flex &&
                dangerImage.image && dangerImage.image == FFWidgets.Texture("ui/" + locale + "/gameplay/shared/danger"),
                "Combat danger must display the artwork for the active language.");
            Capture("combat-danger");
            var layers = UiLayers.For(container);
            Require(frameOverlay.parent == layers.Host(UiLayer.CombatFrame) &&
                container.IndexOf(frameOverlay.parent) > container.IndexOf(layers.Host(UiLayer.Notification)) &&
                container.IndexOf(frameOverlay.parent) < container.IndexOf(layers.Host(UiLayer.Cinematic)) &&
                frameOverlay.pickingMode == PickingMode.Ignore && frameOverlay.resolvedStyle.display == DisplayStyle.Flex,
                "The combat frame must cover the HUD without intercepting input or covering cinematics.");
            var targetPanel = FFView.RequireClass<VisualElement>(ui.Hud.View, "ff-target-info");
            var aimCamera = new GameObject("HUD aim camera").AddComponent<Camera>();
            aimCamera.enabled = false;
            var npcs = WorldNpcCatalog.Load();
            foreach (var definition in new[] { npcs.Definitions.First(n => n.Hostile && n.Name == "Shocktangler"), npcs.Find(769) })
            {
                var actor = new GameObject(definition.Name).AddComponent<NetworkEntityView>();
                actor.transform.position = Vector3.forward * 6;
                actor.Definition = definition;
                actor.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, Id = definition.Type,
                    NpcType = definition.Type, Hp = Mathf.Max(1, definition.MaxHp / 2) };
                ui.UpdateTarget(actor, aimCamera.transform, aimCamera, false);
                yield return null; yield return new WaitForEndOfFrame();
                Require(targetPanel.resolvedStyle.display == DisplayStyle.Flex &&
                    dangerImage.resolvedStyle.display == DisplayStyle.Flex && dangerImage.worldBound.Overlaps(targetPanel.worldBound) &&
                    dangerImage.parent == ui.Hud.View && ui.Hud.View.IndexOf(dangerImage) < ui.Hud.View.IndexOf(targetPanel.parent),
                    "Target information must draw over the live danger warning.");
                Capture(definition.Hostile ? "combat-mob" : "combat-npc");
                Destroy(actor.gameObject);
            }
            Destroy(aimCamera.gameObject);
            ui.UpdateTarget(null, null, null, true);
            ui.Hud.SetExperienceVisible(true);
            yield return null; yield return new WaitForEndOfFrame();
            Require(Mathf.Abs(container.Q("hud-exp-fill").resolvedStyle.width - (container.resolvedStyle.width - 14) * .25f) < 1,
                "HUD optional EXP geometry differs from source fraction.");
            Capture("hud-exp-enabled");
            ui.Hud.SetExperienceVisible(false);

            Require(ui.Windows.Open(GameplayWindow.NanoCom), "NanoCom unavailable.");
            var drawer = FFView.RequireClass<VisualElement>(ui.Windows.View, "nanocom-drawer");
            Require(!drawer.enabledInHierarchy, "Opening NanoCom accepted a premature click.");
            yield return drawerOpeningDelay; yield return new WaitForEndOfFrame();
            Capture("nanocom-opening");
            yield return drawerSettleDelay;
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(drawer.enabledInHierarchy, "NanoCom controls stayed locked after sliding in.");
            Capture("nanocom");
            SubmitHit(GameplayNanoComView.Action(ui.Windows.View, "fullscreen"));
            Require(fullscreenRequests == 1, "NanoCom did not request a display mode change.");
            var tile = FFView.Require<Image>(container, "hud-minimap-tile-0");
            Require(tile.image != null && tile.uv.width > 0, "NanoCom map did not bind its atlas.");
            var previousUv = tile.uv;
            var closer = FFView.RequireClass<Button>(ui.Windows.View, "nanocom-zoom-in");
            var farther = FFView.RequireClass<Button>(ui.Windows.View, "nanocom-zoom-out");
            int zoomRange = (int)(GameplayMinimap.MaxRatio - GameplayMinimap.MinRatio);
            SubmitHit(closer);
            Require(tile.uv != previousUv, "Minimap zoom did not resample the atlas.");
            for (int i = 1; i < GameplayMinimap.DefaultRatio - GameplayMinimap.MinRatio; i++) SubmitHit(closer);
            Require(!closer.enabledInHierarchy && farther.enabledInHierarchy, "Minimap zoom-in stayed active at the limit.");
            SendNavigation(closer);
            for (int i = 0; i < zoomRange; i++) SubmitHit(farther);
            Require(!farther.enabledInHierarchy && closer.enabledInHierarchy, "Minimap zoom-out stayed active at the limit.");
            SendNavigation(farther);
            for (int i = 0; i < GameplayMinimap.MaxRatio - GameplayMinimap.DefaultRatio; i++) SubmitHit(closer);
            Require(tile.uv == previousUv, "Minimap zoom did not return to its initial tile.");
            SubmitHit(FFView.Require<Button>(ui.Windows.View, "guide"));
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            var guide = container.Q("game-guide");
            Require(guide != null && !ui.Windows.View.enabledInHierarchy && guide.Q<Image>("guide-screenshot").image != null, "Game Guide failed to open above NanoCom.");
            string guideFirstHeading = guide.Q<Label>("guide-heading").text;
            Require(!string.IsNullOrWhiteSpace(guideFirstHeading), "Game Guide heading is empty.");
            Capture("game-guide");
            SubmitHit(guide.Q<Button>("guide-next"));
            Require(guide.Q<ScrollView>("guide-content").contentContainer.childCount > 4, "Next section did not change the page.");
            SubmitHit(guide.Q<Button>("guide-topic-7"));
            SubmitHit(guide.Q<Button>("guide-next"));
            SubmitHit(guide.Q<Button>("guide-next"));
            Require(guide.Q<Label>("guide-heading").text == guideFirstHeading, "Guide navigation did not wrap back to the first topic.");
            SubmitHit(guide.Q<Button>("guide-close"));
            Require(ui.Windows.Current == GameplayWindow.NanoCom && ui.Windows.View.enabledInHierarchy, "Closing help lost the underlying NanoCom menu.");
            var menuCues = new[] { "open_screen", "button" }
                .Concat(Enumerable.Repeat("button", 2 * zoomRange))
                .Concat(new[] { "open_screen", "close_screen" });
            Require(cues.SequenceEqual(menuCues), "NanoCom must play one cue per zoom change and none at the limits.");
            SubmitHit(FFView.Require<Button>(ui.Windows.View, "inventory"));
            yield return null; yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(ui.Windows.Current == GameplayWindow.Inventory, "NanoCom inventory action did not navigate.");
            var inventory = ui.Windows.View;
            var slot = FFView.Require<Button>(inventory, "inventory-slot-0");
            Require(slot.Q<Image>("inventory-slot-0-image").image != null, "Inventory catalog icon missing from bundle.");
            Require(FFView.Require<Image>(inventory, "inventory-avatar").image != null, "Inventory avatar callback did not bind preview.");
            float inventoryModelsBy = Time.realtimeSinceStartup + 20;
            while (Time.realtimeSinceStartup < inventoryModelsBy && Enumerable.Range(0, 3).Any(i => !(inventory.Q<Image>("inventory-nano-portrait-" + i).image is RenderTexture))) yield return null;
            for (int frame = 0; frame < 6; frame++) yield return null;
            yield return new WaitForEndOfFrame();
            for (int i = 0; i < 3; i++) AvatarPixelEvidence(inventory.Q<Image>("inventory-nano-portrait-" + i), "inventory-nano-model-" + i);
            var inventoryAvatar = FFView.Require<Image>(inventory, "inventory-avatar");
            Require(inventoryAvatar.image != ui.Hud.Portrait.image, "HUD and inventory must retain independent preview textures.");
            AvatarPixelEvidence(inventoryAvatar, "inventory-avatar");
            AvatarPixelEvidence(ui.Hud.Portrait, "hud-avatar-with-inventory");
            var withAvatars = ReadPixels(target);
            inventoryAvatar.style.visibility = ui.Hud.Portrait.style.visibility = Visibility.Hidden;
            yield return null; yield return new WaitForEndOfFrame();
            var withoutAvatars = ReadPixels(target);
            AssertCompositedAvatar(inventoryAvatar, withAvatars, withoutAvatars, "Inventory avatar");
            AssertCompositedAvatar(ui.Hud.Portrait, withAvatars, withoutAvatars, "HUD portrait with inventory open");
            inventoryAvatar.style.visibility = ui.Hud.Portrait.style.visibility = Visibility.Visible;
            yield return null; yield return new WaitForEndOfFrame();
            RequireSlices(ui.Windows.View.Q(className: "inventory-health-back"), 1, 1, 1, 1);
            RequireSlices(ui.Windows.View.Q(className: "inventory-fusion-back"), 1, 1, 1, 1);
            CheckEquipmentCaptions(inventory);
            Capture("inventory");
            SubmitHit(slot);
            yield return null; yield return new WaitForEndOfFrame();
            var itemDetail = ui.ActiveInventoryDetail;
            Require(itemDetail != null, "Selecting an inventory item did not open its details.");
            var descriptionBox = FFView.RequireClass<ScrollView>(itemDetail, "inventory-detail-description-box");
            var description = FFView.RequireClass<Label>(descriptionBox, "inventory-detail-description");
            string itemCopy = description.text;
            description.text = string.Join("\n", Enumerable.Range(1, 40).Select(line => $"Item description {line}"));
            yield return null; yield return null;
            yield return new WaitForEndOfFrame();
            Capture("inventory-description-long");
            ScrollWheel(descriptionBox.contentViewport, 1);
            yield return WaitRealtime(.3f); yield return new WaitForEndOfFrame();
            float scrolled = descriptionBox.scrollOffset.y;
            Require(scrolled > 0 && scrolled < descriptionBox.contentViewport.layout.height,
                "A wheel step must scroll the item copy without skipping a page.");
            var dragDescription = DragScrollbar(descriptionBox, 16);
            while (dragDescription.MoveNext()) yield return dragDescription.Current;
            Capture("inventory-description-dragged");
            Require(descriptionBox.scrollOffset.y > scrolled, $"The item thumb did not move down from {scrolled} to {descriptionBox.scrollOffset.y}.");
            SubmitHit(FFView.RequireClass<Button>(itemDetail, "inventory-detail-close"));
            yield return null; yield return new WaitForEndOfFrame();
            SubmitHit(slot);
            Require(description.text == itemCopy && Mathf.Approximately(descriptionBox.scrollOffset.y, 0),
                "Reopened item details inherited the last scroll position.");
            yield return null; yield return new WaitForEndOfFrame();
            Capture("inventory-detail-reopened");
            SubmitHit(FFView.RequireClass<Button>(itemDetail, "inventory-detail-close"));
            yield return null; yield return new WaitForEndOfFrame();
            var bagGrid = FFView.RequireClass<ScrollView>(inventory, "inventory-grid");
            bagGrid.scrollOffset = new Vector2(0, bagGrid.verticalScroller.highValue);
            yield return null; yield return new WaitForEndOfFrame();
            Require(bagGrid.contentViewport.worldBound.Contains(FFView.Require<Button>(inventory, "inventory-slot-49").worldBound.center),
                "At the bottom of the inventory the last slot must remain visible.");
            var cabinetTabs = ExerciseInventoryTabs(inventory, bagGrid);
            while (cabinetTabs.MoveNext()) yield return cabinetTabs.Current;
            bagGrid.scrollOffset = Vector2.zero;
            yield return null; yield return null;
            var emptySlot = FFView.Require<Button>(inventory, "inventory-slot-1");
            var dragFeedback = ExerciseInventoryDrag(slot, emptySlot, FFView.Require<Button>(inventory, "equipment-type-1"));
            while (dragFeedback.MoveNext()) yield return dragFeedback.Current;
            var before = session.Snapshot;
            ui.SetInteractionSuspended(true);
            Require(!slot.enabledInHierarchy, "External modal did not disable inventory controls.");
            var blockedMove = ui.RequestItemMove(ItemContainer.Inventory, 0, ItemContainer.Inventory, 1);
            Require(blockedMove.IsCompletedSuccessfully && itemSends == 0, "External modal leaked item move request.");
            ui.SetInteractionSuspended(false);
            var move = ui.RequestItemMove(ItemContainer.Inventory, 0, ItemContainer.Inventory, 1);
            Require(move.IsCompletedSuccessfully && itemSends == 1, "Local item mover was not invoked exactly once.");
            Require(ReferenceEquals(before, session.Snapshot) && session.Snapshot.Inventory[1].IsEmpty, "Item send optimistically mutated inventory.");
            session.ApplyFrame(GameplayUiValidationData.MoveAcknowledgement());
            Require(session.Snapshot.Inventory[0].IsEmpty && session.Snapshot.Inventory[1].ItemId == 1, "Authoritative move reply did not update inventory.");
            Require(!slot.ClassListContains("inventory-item-occupied") && emptySlot.ClassListContains("inventory-item-occupied"),
                "Inventory slot backgrounds did not follow the acknowledged move.");
            yield return null; yield return new WaitForEndOfFrame();
            Capture("inventory-moved");
            ui.ConfirmInventoryDelete(1);
            yield return null; yield return null;
            SubmitHit(container.Q<Button>("prompt-cancel"));
            Require(deleted == -1, "Cancelling trash sent a delete request.");
            ui.ConfirmInventoryDelete(1);
            yield return null; yield return null;
            Require(container.Q<Image>(className: "gameplay-prompt-icon")?.image, "Missing deletion item preview.");
            Capture("inventory-delete");
            SubmitHit(container.Q<Button>("prompt-confirm"));
            Require(deleted == 1 && !session.Snapshot.Inventory[1].IsEmpty, "Inventory delete failed to wait for the server.");
            session.ApplyFrame(new ProtocolFrame(ProtocolInventory.DeleteSuccess, ProtocolInventory.DeletePayload(1)));
            Require(session.Snapshot.Inventory[1].IsEmpty, "Delete acknowledgement failed to clear its slot.");
            panel.scale = 1.5f;
            for (int frame = 0; frame < 8; frame++) yield return null;
            yield return new WaitForEndOfFrame();
            AvatarPixelEvidence(inventoryAvatar, "inventory-avatar-scaled-panel");
            AvatarPixelEvidence(inventory.Q<Image>("inventory-nano-portrait-0"), "inventory-nano-scaled-panel");
            panel.scale = 1;
            for (int frame = 0; frame < 8; frame++) yield return null;
            ui.CloseWindow();

            ui.Windows.Open(GameplayWindow.Nanos);
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            var nanoSlots = FFView.RequireClass<VisualElement>(ui.Windows.View, "nano-inventory-slots");
            var nanoButtons = nanoSlots.Query<Button>(className: "inventory-nano-collection-slot").ToList();
            Require(nanoSlots.childCount == 3 && nanoButtons.Count == GameplayUiCatalog.Load().NanoIds.Count(),
                "The three Nano groups must retain locked catalog entries.");
            Capture("nanos");
            Require(Enumerable.Range(1, 68).All(id => ui.Windows.View.Q("inventory-nano-" + id) != null),
                "Every published Nano identity must be represented in the collection.");
            var nanoGrid = FFView.RequireClass<ScrollView>(ui.Windows.View, "nano-inventory-grid");
            Require(nanoGrid.verticalScroller.highValue > 0, "Nano collection must scroll to reach its last row.");
            nanoGrid.scrollOffset = new Vector2(0, nanoGrid.verticalScroller.highValue);
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(nanoGrid.contentViewport.worldBound.Contains(nanoButtons.Last().worldBound.center),
                "At the bottom of the Nano collection the last row must remain visible.");
            Capture("nanos-extended");
            SubmitHit(FFView.RequireClass<Button>(ui.Windows.View, "inventory-equipment-tab"));
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            var lastBagItem = FFView.Require<Button>(ui.Windows.View, "inventory-slot-49");
            Require(nanoGrid.contentViewport.worldBound.Contains(lastBagItem.worldBound.center),
                "Returning from the longer Nano page did not clamp the scroll position to the bag.");
            SubmitHit(lastBagItem);
            yield return null; yield return new WaitForEndOfFrame();
            Require(ui.ActiveInventoryDetail != null, "Nano Book entry blocked the equipment page's item actions.");
            Capture("nanos-to-equipment-detail");
            SubmitHit(FFView.RequireClass<Button>(ui.ActiveInventoryDetail, "inventory-detail-close"));
            ui.CloseWindow();
            // Accepted task462 supplies an actual type4 Computress email; retain the
            // first running task for the journal checks below. No fabricated sender/body.
            var guideEntry = GameplayUiValidationData.Entry();
            Protocol0104.Write32(guideEntry.RawLoadData, 2032 + 52, 462);
            session.SetWorld(guideEntry);
            int mailOpenedAt = cues.Count;
            ui.Windows.Open(GameplayWindow.Mail);
            Require(cues.Skip(mailOpenedAt).SequenceEqual(new[] { "open_screen" }), "Opening mail must play one window cue.");
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(ui.Windows.View.Q<Image>("mail-sender-portrait").image != null &&
                !string.IsNullOrWhiteSpace(ui.Windows.View.Q<Label>("mail-detail-body").text), "Mission guide mail must resolve its actual NPC portrait and message.");
            Capture("mail-guide");
            var sectorMail = GameplayUiValidationData.Entry();
            session.SetWorld(sectorMail);
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(ui.Windows.View.Q("mail-row--462") == null && ui.Windows.View.Q("mail-row--613") != null &&
                ui.Windows.View.Q<Label>("mail-detail-body").text == GameplayUiCatalog.Load().MissionLine(252, locale),
                "The first Sector V invitation replaces the expired Computress task letter.");
            Capture("mail-guide-sector-v");
            var nanoTwoMail = GameplayUiValidationData.Entry();
            nanoTwoMail.Level = 2;
            Protocol0104.Write32(nanoTwoMail.RawLoadData, 2032, 0);
            Protocol0104.Write32(nanoTwoMail.RawLoadData, 2500, 0);
            nanoTwoMail.RawLoadData[1712 + (504 - 1) / 8] |= (byte)(1 << ((504 - 1) % 8));
            session.SetWorld(nanoTwoMail);
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(ui.Windows.View.Q("mail-row--558") != null && ui.Windows.View.Q("mail-row--657") != null &&
                ui.Windows.View.Q<Label>("mail-detail-body").text == GameplayUiCatalog.Load().MissionLine(14100, locale),
                "Completing Numbuh Two unlocks Start Your Engines at level two alongside Going Places.");
            Capture("mail-guide-numbuh-two");
            SubmitHit(ui.Windows.View.Q<Button>("mail-row--657"));
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(ui.Windows.View.Q<Label>("mail-detail-body").text.Contains("1337"),
                "The transport invitation must point to the giver in Sector V.");
            Capture("mail-going-places");
            sectorMail.RawLoadData[1712 + (522 - 1) / 8] |= (byte)(1 << ((522 - 1) % 8));
            session.SetWorld(sectorMail);
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(ui.Windows.View.Q("mail-message").resolvedStyle.display == DisplayStyle.None,
                "Guide email remained selected after its associated mission was completed.");
            Capture("mail-guide-empty");
            SubmitHit(ui.Windows.View.Q<Button>("mail-player-tab"));
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Capture("mail-empty");
            int beforeMail = cues.Count;
            ui.ReceiveSocial(new ProtocolFrame(ProtocolMail.New, ProtocolTravel.Words(0)));
            ui.ReceiveSocial(new ProtocolFrame(ProtocolMail.New, ProtocolTravel.Words(1)));
            Require(ui.UnreadMail == 1 && cues.Skip(beforeMail).SequenceEqual(new[] { "email_arrived", "email_arrived" }),
                "New mail did not play both source arrival sounds for the positive notice.");
            var inbox = new byte[1024]; inbox[0] = 1;
            Protocol0104.Write64(inbox, 4, 1); Protocol0104.Write64(inbox, 12, 123);
            Protocol0104.WriteUtf16(inbox, 20, 9, "Alice"); Protocol0104.WriteUtf16(inbox, 38, 17, "Unity");
            Protocol0104.WriteUtf16(inbox, 72, 32, "2x4 Technology");
            ui.ReceiveSocial(new ProtocolFrame(ProtocolMail.ListOk, inbox));
            var selectedMail = typeof(GameplayUiController).GetField("mailSelected", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            selectedMail.SetValue(ui, 1L);
            var letter = new byte[1084]; Protocol0104.Write64(letter, 0, 1);
            Protocol0104.WriteUtf16(letter, 8, 512, "After your timejump, parts of Dexter's time machine were damaged. Speak to Numbuh Two on the tree house platform.\n\nOffline visual validation fixture.");
            ui.ReceiveSocial(new ProtocolFrame(ProtocolMail.ReadOk, letter));
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(ui.Windows.View.Q("mail-message").resolvedStyle.display == DisplayStyle.Flex, "Selected mail must reveal its reading panel.");
            Capture("mail-read");
            float shortLetterFont = ui.Windows.View.Q<Label>("mail-detail-body").resolvedStyle.fontSize;
            string longText = string.Join("\n", Enumerable.Range(1, 23).Select(i => "Строка письма " + i));
            Protocol0104.WriteUtf16(letter, 8, 512, longText);
            ui.ReceiveSocial(new ProtocolFrame(ProtocolMail.ReadOk, letter));
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            var letterBody = FFView.Require<ScrollView>(ui.Windows.View, "mail-read-body");
            var letterText = FFView.Require<Label>(ui.Windows.View, "mail-detail-body");
            Require(letterText.text == longText && Mathf.Approximately(shortLetterFont, letterText.resolvedStyle.fontSize)
                && letterBody.verticalScroller.highValue > 0, "Long mail must overflow at the ordinary letter size.");
            Capture("mail-long-top");
            ScrollWheel(letterText, 8);
            yield return WaitRealtime(.25f); yield return new WaitForEndOfFrame();
            Require(letterBody.scrollOffset.y > 0, "Long mail did not scroll under the mouse.");
            Capture("mail-long-scrolled");
            ui.ReceiveSocial(new ProtocolFrame(ProtocolMail.ReadOk, letter));
            Require(letterBody.scrollOffset.y > 0, "Refreshing the same letter lost the reader's place.");
            selectedMail.SetValue(ui, 2L);
            Protocol0104.Write64(letter, 0, 2);
            string nextLetter = "Следующее письмо\n" + longText;
            Protocol0104.WriteUtf16(letter, 8, 512, nextLetter);
            ui.ReceiveSocial(new ProtocolFrame(ProtocolMail.ReadOk, letter));
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(letterText.text == nextLetter && letterBody.verticalScroller.highValue > 0 && Mathf.Approximately(letterBody.scrollOffset.y, 0),
                "Opening another long letter did not return to the start.");
            Capture("mail-next-long-top");
            SubmitHit(ui.Windows.View.Q<Button>("mail-compose"));
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Capture("mail-compose");
            Require(cues.Skip(mailOpenedAt + 1).All(cue => cue != "open_screen" && cue != "close_screen"),
                "Changing mail folders or composing a message replayed a window cue.");
            SubmitHit(ui.Windows.View.Q<Button>("mail-close"));
            Require(ui.Windows.Current != GameplayWindow.Mail && cues.Last() == "close_screen", "Closing mail must play its close cue.");
            yield return null; yield return new WaitForEndOfFrame();
            Capture("mail-closed");

            ui.Windows.Open(GameplayWindow.Journal);
            yield return null; yield return null;
            SubmitHit(FFView.Require<Button>(ui.Windows.View, "select-mission"));
            yield return null; yield return new WaitForEndOfFrame();
            string title = FFView.Require<Label>(ui.Windows.View, "mission-title-label").text;
            Require(!string.IsNullOrWhiteSpace(title) && title != "2248", "Journal lacks real localized mission title.");
            var activeCaption = FFView.RequireClass<Label>(ui.Windows.View, "ff-tab-active-label");
            var completedCaption = FFView.RequireClass<Label>(ui.Windows.View, "ff-tab-completed-label");
            Require(Mathf.Approximately(activeCaption.resolvedStyle.fontSize, completedCaption.resolvedStyle.fontSize),
                "Journal tabs have inconsistent font sizes.");
            Capture("journal");
            var benMission = FFOne.World.WorldMissionCatalog.Load().Tasks.First(r => r.MissionType == 1 && r.RequiredGuide == 4);
            var worldMission = WorldMissionCatalog.Load().Tasks.First(r => r.MissionType == 3 && r.IsFirst && r.EndNpc > 0);
            int requestedMission = 0;
            ui.ConfigureMissions(null, null, null, id => { requestedMission = id; return Task.CompletedTask; });
            var journalEntry = GameplayUiValidationData.Entry();
            Protocol0104.Write32(journalEntry.RawLoadData, 2032, benMission.TaskId);
            Protocol0104.Write32(journalEntry.RawLoadData, 2032 + 52, worldMission.TaskId);
            Protocol0104.Write32(journalEntry.RawLoadData, 2500, benMission.MissionId);
            session.SetWorld(journalEntry); yield return null; yield return null;
            var groups = FFView.RequireClass<VisualElement>(ui.Windows.View, "ff-tutorial-mission-groups");
            Require(groups.Query<Label>(className: "ff-tutorial-mission-category-count").ToList()
                    .Select(count => count.text).SequenceEqual(new[] { "0/1", "1/1", "1/4", "0/12", "0/4", "0/4" }) &&
                groups.Query(className: "ff-journal-empty-slot").ToList().Count == 4,
                "Journal capacity, category order or empty mission places changed.");
            var guideGroup = FFView.RequireClass<VisualElement>(groups, "ff-tutorial-mission-category--guide");
            var worldGroup = FFView.RequireClass<VisualElement>(groups, "ff-tutorial-mission-category--world");
            SubmitHit(FFView.RequireClass<Button>(guideGroup, "ff-select-mission"));
            yield return null; yield return new WaitForEndOfFrame();
            var benBanner = ui.Windows.View.Q<Image>(className: "mission-banner");
            Require(benBanner?.image && benBanner.image == FFWidgets.Texture("ui/en/gameplay/mission/guide-banners/ben"),
                "Ben guide mission did not show the retained banner.");
            var trackedRow = FFView.RequireClass<VisualElement>(ui.Windows.View, "ff-mission-row--current");
            var tag = FFView.RequireClass<VisualElement>(trackedRow, "ff-mission-row-current");
            var border = FFView.RequireClass<VisualElement>(trackedRow, "ff-mission-row-frame");
            Require(tag.worldBound.height > 0 && Mathf.Abs(tag.worldBound.yMax - border.worldBound.yMin) <= 2 * scale + 1,
                "The current mission tab is not aligned with the frame.");
            CheckMissionTracker(trackedRow, false);
            Capture("journal-ben");
            SubmitHit(FFView.RequireClass<Button>(trackedRow, "ff-track-mission"));
            Require(requestedMission == 0, "Clicking the tracked mission must not send a duplicate request.");
            var otherRow = FFView.RequireClass<VisualElement>(worldGroup, "ff-mission-row");
            SubmitHit(FFView.RequireClass<Button>(otherRow, "ff-select-mission"));
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(requestedMission == 0 && trackedRow.ClassListContains("ff-mission-row--current") &&
                otherRow.ClassListContains("ff-mission-row--selected") &&
                trackedRow.Q(className: "ff-mission-row-portrait").resolvedStyle.display == DisplayStyle.None &&
                otherRow.Q(className: "ff-mission-row-pointer").resolvedStyle.display == DisplayStyle.Flex &&
                otherRow.Q(className: "ff-mission-row-portrait").resolvedStyle.display == DisplayStyle.Flex,
                "Reading another mission must move the portrait and pointer without changing the tracker.");
            CheckJournalHeadings(groups);
            CheckMissionTracker(trackedRow, false);
            Capture("journal-browse");
            var primary = FFView.RequireClass<Button>(ui.Windows.View, "mission-primary");
            Require(primary.resolvedStyle.display == DisplayStyle.Flex &&
                !string.IsNullOrWhiteSpace(FFView.RequireClass<Label>(primary, "mission-primary-copy").text),
                "A non-current mission needs a visible Make Primary action.");
            SubmitHit(primary);
            Require(requestedMission == worldMission.MissionId && session.Snapshot.CurrentMissionId == benMission.MissionId,
                "Tracking must request the mission ID and wait for the server.");
            Require(session.ApplyFrame(new ProtocolFrame(0x310000ef, ProtocolTravel.Words(requestedMission))),
                "The tracker fixture did not settle.");
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(worldGroup.Q(className: "ff-mission-row--current") != null &&
                guideGroup.Q(className: "ff-mission-row--current") == null, "Track acknowledgement left the wrong badge enabled.");
            Capture("journal-tracked");
            var journalScroll = CheckJournalScroll(worldMission.MissionId);
            while (journalScroll.MoveNext()) yield return journalScroll.Current;
            ui.ConfigureMissions(null, null, null, null);
            ui.CloseWindow();

            session.SetLocalPosition(new Vector3(4000, 0, 4000));
            int mapHints = 0;
            ui.ConfigureFirstUse(journalEntry, condition =>
            {
                if (condition == 15) mapHints++;
                return Task.CompletedTask;
            });
            ui.Windows.Open(GameplayWindow.Map);
            Require(mapHints == 0, "Opening the world map recorded its own first-use hint.");
            ui.ConfigureFirstUse(journalEntry, null);
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            var map = FFView.Require<Image>(ui.Windows.View, "map-image");
            Require(map.image != null, "Primary world map texture missing from bundle.");
            var myView = FFView.RequireClass<Button>(ui.Windows.View, "ff-world-map-my-view");
            var worldView = FFView.RequireClass<Button>(ui.Windows.View, "ff-world-map-world-view");
            var panRight = FFView.RequireClass<Button>(ui.Windows.View, "ff-world-map-pan-right");
            const string selectedView = "ff-world-map-selected";
            Require(worldView.ClassListContains(selectedView) && !panRight.enabledInHierarchy,
                "The full world atlas must be selected and stationary.");
            var scan = FFView.RequireClass<VisualElement>(ui.Windows.View, "ff-world-map-scan");
            var sweep = FFView.RequireClass<VisualElement>(scan, "ff-world-map-scan-large");
            var fineLine = FFView.RequireClass<VisualElement>(scan, "ff-world-map-scan-small");
            Require(HasArtwork(scan) && HasArtwork(sweep) && HasArtwork(fineLine) &&
                HasArtwork(FFView.RequireClass<VisualElement>(ui.Windows.View, "ff-world-map-backdrop")),
                "Map backdrop or scan artwork missing from bundle.");
            float initialSweep = sweep.worldBound.y;
            ui.ReceiveTravel(new ProtocolFrame(0x31000137, ProtocolTravel.Words(1, 1, 964)));
            ui.ReceiveTravel(new ProtocolFrame(0x3100013b, ProtocolTravel.Words(3, 1, 27, 964, 425000, 277000, 0)));
            yield return WaitRealtime(.12f);
            var filters = ui.Windows.View.Q("map-filters");
            var markers = ui.Windows.View.Q("map-markers");
            Require(filters.childCount == 13 && markers.Children().Any(m => m.ClassListContains("ff-world-map-npc-marker") &&
                m.resolvedStyle.display == DisplayStyle.Flex && m is Image icon && icon.image), "Map did not project the server NPC at Candy Cove.");
            Require(markers.Children().Any(m => m.tooltip == GameplayWorldAnnotations.NpcName(964, locale)),
                "The map NPC name must match the localized world label.");
            int destinationNpc = worldMission.WaypointNpc > 0 ? worldMission.WaypointNpc : worldMission.EndNpc;
            ui.ReceiveTravel(new ProtocolFrame(0x31000137, ProtocolTravel.Words(1, 7, 964, 653, 54, 3100, 976, 641, destinationNpc)));
            ui.ReceiveTravel(new ProtocolFrame(0x3100013b, ProtocolTravel.Words(3, 8,
                27, 964, 425000, 277000, 0, 28, 964, 400100, 400100, 0,
                2592, 653, 334976, 755183, 0, 30, 54, 400150, 400100, 0,
                1822, 3100, 522890, 536200, 0, 2889, 976, 491659, 726290, 0,
                31, 641, 457000, 388000, 0, 32, destinationNpc, 300000, 320000, 0)));
            yield return WaitRealtime(.15f);
            int NpcMarkerCount() => markers.Children().Count(marker => marker.userData is int waypoint && waypoint == -1 &&
                marker.resolvedStyle.display == DisplayStyle.Flex);
            Require(NpcMarkerCount() == 6, "The map must include regular NPCs, operators, mission contacts and Resurrect 'Em, excluding the invalid district and non-radar mob.");
            var goalMarker = markers.Children().OfType<Image>().Single(m => m.userData is int id && id == -2 && m.resolvedStyle.display == DisplayStyle.Flex);
            Require(goalMarker.image == FFWidgets.Texture(GameplayMinimap.Art + "map_icon_02"),
                "A single mission destination must use the unnumbered dot.");
            Require(goalMarker.image && goalMarker.tooltip == GameplayUiCatalog.Load().Mission(worldMission.TaskId, locale).Title &&
                Vector2.Distance(goalMarker.layout.center, RetrobutionMapLayout.Marker(new Vector3(3000, 0, 3200), map.uv, map.layout) + Vector2.one * 8) < 2,
                "The tracked mission must identify its server destination on the world map.");
            Require(Mathf.Abs(initialSweep - sweep.worldBound.y) > 1 && Mathf.Abs(scan.layout.width - map.layout.width) <= 1,
                "The sweep must move over the drawn image without filling the black side bars.");
            Capture("map-server-placements");
            SubmitHit(ui.Windows.View.Q<Button>("show-filters"));
            yield return null; yield return new WaitForEndOfFrame();
            Require(filters.resolvedStyle.display == DisplayStyle.None, "Map filter strip did not collapse.");
            Capture("map-filters-collapsed");
            SubmitHit(ui.Windows.View.Q<Button>("show-filters"));
            yield return null; yield return null;
            for (int i = 0; i < filters.childCount; i++) SubmitHit((Button)filters[i]);
            yield return WaitRealtime(.12f);
            Require(!markers.Children().Any(m => m.resolvedStyle.display == DisplayStyle.Flex), "Disabled filters still displayed an NPC.");
            var lastOutline = FFView.RequireClass<VisualElement>(filters[filters.childCount - 1], "ff-world-map-filter-outline");
            Require(lastOutline.resolvedStyle.borderTopColor.a == 0, "A focused, disabled filter kept its selection outline.");
            for (int i = 0; i < filters.childCount; i++) SubmitHit((Button)filters[i]);
            var viewport = ui.Windows.View.Q("map-viewport");
            void RightClick(Vector2 position)
            {
                var point = viewport.LocalToWorld(position);
                var element = container.panel.Pick(point);
                Require(element == viewport || viewport.Contains(element), "Map waypoint surface obstructed.");
                using var evt = PointerDownEvent.GetPooled(new Event { type = EventType.MouseDown, button = 1, mousePosition = point });
                evt.target = element; element.SendEvent(evt);
            }
            RightClick(new Vector2(525, 298));
            yield return null; yield return null;
            var pin = markers.Children().Single(m => m.userData is int color && color == 0 && m.resolvedStyle.display == DisplayStyle.Flex);
            Require(((Image)pin).image, "Custom waypoint was missing its colored source texture.");
            Texture originalMap = map.image; Rect initialUv = map.uv;
            Capture("map-world");
            Require(lastOutline.resolvedStyle.borderTopColor.a > 0, "The active filter lost its outline.");
            RightClick(pin.layout.center);
            yield return null;
            Require(pin.resolvedStyle.display == DisplayStyle.None, "Right-click on the same marker did not remove the waypoint.");
            var district = new Vector3(4410, 0, 2910);
            var hover = viewport.LocalToWorld(RetrobutionMapLayout.Marker(district, initialUv, map.layout) + Vector2.one * 8);
            Require(container.panel.Pick(hover) == viewport, "Map scan or chrome intercepted the district.");
            void HoverMap(VisualElement target, Vector2 position)
            {
                using var pointerMove = PointerMoveEvent.GetPooled(new Event { type = EventType.MouseMove, mousePosition = position });
                pointerMove.target = target;
                target.SendEvent(pointerMove);
            }
            var tooltip = FFView.RequireClass<VisualElement>(ui.Windows.View, "ff-world-map-tooltip");
            var districtLabel = FFView.RequireClass<Label>(tooltip, "ff-world-map-tooltip-caption");
            var hoverIcon = FFView.RequireClass<Image>(viewport, "ff-world-map-hover-icon");
            var npcMarker = markers.Children().OfType<Image>().First(m => m.resolvedStyle.display == DisplayStyle.Flex);
            HoverMap(npcMarker, npcMarker.worldBound.center);
            yield return null; yield return new WaitForEndOfFrame();
            Require(hoverIcon.resolvedStyle.display == DisplayStyle.Flex && hoverIcon.image == npcMarker.image &&
                hoverIcon.layout.width > npcMarker.layout.width && container.panel.Pick(npcMarker.worldBound.center) == npcMarker &&
                districtLabel.text == npcMarker.tooltip, "The enlarged map icon must leave the underlying NPC selectable.");
            Capture("map-npc-hover");
            HoverMap(viewport, hover);
            yield return null; yield return new WaitForEndOfFrame();
            Require(tooltip.resolvedStyle.display == DisplayStyle.Flex && hoverIcon.resolvedStyle.display == DisplayStyle.None &&
                districtLabel.text == CharacterLocations.District(CharacterLocations.ResolveWorld(district), locale),
                "Hovering an empty part of Candy Cove must name its district.");
            Capture("map-district");
            using (var wheel = WheelEvent.GetPooled(new Event { type = EventType.ScrollWheel, mousePosition = hover, delta = Vector2.down }))
            {
                wheel.target = viewport;
                viewport.SendEvent(wheel);
            }
            yield return WaitRealtime(.45f); yield return new WaitForEndOfFrame();
            Require(tooltip.resolvedStyle.display == DisplayStyle.None && Mathf.Abs(map.uv.width - .5f) < .01f &&
                Vector2.Distance(map.uv.center, new Vector2(district.x, district.z) / 8192) < .005f,
                "Wheel zoom must center on the pointer and clear the previous hover.");
            Capture("map-wheel");
            Require(worldView.ClassListContains(selectedView) && !myView.ClassListContains(selectedView),
                "Intermediate zoom lost the world view selection.");
            ScrollWheel(viewport, 1);
            yield return WaitRealtime(.45f);
            Require(map.image == originalMap && map.uv.width > .99f, "Wheel zoom out must restore the world atlas.");
            SubmitHit(FFView.Require<Button>(ui.Windows.View, "my-view"));
            yield return WaitRealtime(.55f); yield return new WaitForEndOfFrame();
            Require(filters.resolvedStyle.display == DisplayStyle.Flex && NpcMarkerCount() == 1,
                "My View should retain the filters and only draw visible, in-frame NPCs.");
            Capture("map-nearby-only");
            Vector2 dragFrom = viewport.LocalToWorld(new Vector2(640, 300));
            Vector2 dragTo = viewport.LocalToWorld(new Vector2(390, 300));
            using (var down = PointerDownEvent.GetPooled(new Event { type = EventType.MouseDown, button = 0, mousePosition = dragFrom }))
            { down.target = viewport; viewport.SendEvent(down); }
            yield return null;
            using (var drag = PointerMoveEvent.GetPooled(new Event { type = EventType.MouseDrag, button = 0, mousePosition = dragTo, delta = dragTo - dragFrom }))
            { drag.target = viewport; viewport.SendEvent(drag); }
            yield return null;
            using (var up = PointerUpEvent.GetPooled(new Event { type = EventType.MouseUp, button = 0, mousePosition = dragTo }))
            { up.target = viewport; viewport.SendEvent(up); }
            yield return WaitRealtime(.55f); yield return new WaitForEndOfFrame();
            Require(Mathf.Abs(map.uv.center.x * 8192 - 4250) < 2 && NpcMarkerCount() == 2,
                "Left drag must reveal the distant Resurrect 'Em at the exact panned position.");
            Capture("map-drag");
            Require(myView.ClassListContains(selectedView) && myView.enabledInHierarchy,
                "Panning should keep My View selected and allow recentering.");
            ScrollWheel(viewport, 1);
            yield return WaitRealtime(.45f);
            Require(Mathf.Abs(map.uv.width - .25f) < .01f, "The wheel must zoom back out of local view.");
            SubmitHit(FFView.Require<Button>(ui.Windows.View, "world-view"));
            yield return null; yield return null;
            SubmitHit(FFView.Require<Button>(ui.Windows.View, "zoom-in"));
            for (int i = 0; i < 12; i++) yield return null;
            yield return new WaitForEndOfFrame();
            Require(map.image != null && map.image != originalMap && map.uv.width < initialUv.width, "Map zoom did not change source texture and UV camera.");
            Capture("map-zoom");
            Hit(panRight);
            float beforePan = map.uv.center.x;
            var panPoint = panRight.worldBound.center;
            using (var down = PointerDownEvent.GetPooled(new Event { type = EventType.MouseDown, button = 0, mousePosition = panPoint }))
            { down.target = panRight; panRight.SendEvent(down); }
            yield return WaitRealtime(.2f);
            using (var up = PointerUpEvent.GetPooled(new Event { type = EventType.MouseUp, button = 0, mousePosition = panPoint }))
            { up.target = panRight; panRight.SendEvent(up); }
            Require(map.uv.center.x > beforePan, "Holding the right arrow did not pan the map.");
            for (int i = 0; i < 8 && panRight.enabledInHierarchy; i++) SubmitHit(panRight);
            Require(!panRight.enabledInHierarchy && FFView.RequireClass<Button>(ui.Windows.View, "ff-world-map-pan-left").enabledInHierarchy,
                "The map must only allow panning back from the right edge.");
            SubmitHit(FFView.RequireClass<Button>(ui.Windows.View, "ff-world-map-zoom-step-2"));
            SubmitHit(FFView.RequireClass<Button>(ui.Windows.View, "ff-world-map-zoom-in"));
            Require(myView.ClassListContains(selectedView) && !worldView.ClassListContains(selectedView),
                "Zooming to the local scale did not select My View.");
            foreach (var region in new[] { new Vector3(6300, 0, 1700), new Vector3(2100, 0, 6400), new Vector3(700, 0, 700) })
            {
                session.SetLocalPosition(region);
                ui.PresentMap(0);
                yield return null;
                float beforeWheel = map.uv.width;
                int direction = beforeWheel < .15f ? 1 : -1;
                ScrollWheel(viewport, direction);
                yield return WaitRealtime(.4f);
                Require((map.uv.width - beforeWheel) * direction > .04f, "Regional map ignored the mouse wheel at " + region);
            }
            session.SetLocalPosition(new Vector3(4000, 0, 4000));
            ui.PresentMap(0);
            Require(map.image == originalMap && map.uv == initialUv, "Returning to the overworld must reset the previous regional zoom and pan.");
            SubmitHit(FFView.Require<Button>(ui.Windows.View, "my-view"));
            yield return WaitRealtime(.2f);
            Require(map.uv.width < .5f, "My View did not start before reopening the map.");
            ui.CloseWindow();
            Require(ui.Windows.Open(GameplayWindow.Map), "The map did not reopen.");
            yield return null; yield return null;
            Require(FFView.Require<Image>(ui.Windows.View, "map-image").uv == initialUv, "Reopening the map retained a stale camera.");
            ui.CloseWindow();

            ui.Windows.Open(GameplayWindow.NanoCom);
            yield return nanoComOpenDelay;
            RequireSlices(container.Q(className: "nanocom-shortcuts"), 20, 5, 20, 20);
            var input = FFView.Require<TextField>(container, "chat-input");
            var send = FFView.Require<Button>(container, "chat-send");
            var history = FFView.Require<ScrollView>(container, "chat-history");
            SubmitHit(container.Q<Button>("chat-group"));
            input.value = "Do not send to All";
            yield return null; yield return new WaitForEndOfFrame();
            Require(container.Q(className: "ff-chat-root").ClassListContains("ff-chat-channel-group") &&
                container.Q("buddy-list-window").resolvedStyle.display == DisplayStyle.None &&
                container.Q("chat-window").Q(className: "ff-chat-social") == null &&
                container.Q(className: "ff-chat-empty-channel").resolvedStyle.display == DisplayStyle.Flex &&
                container.Q<Label>(className: "ff-chat-empty-text").text == LocalizationCatalog.Lookup("ui.hud.chat.empty.group", locale) &&
                !send.enabledInHierarchy, "The solo Group tab did not keep its own empty state and prevent sending.");
            SendNavigation(send);
            Require(chatSends == 0, "A Group draft was sent to All.");
            input.value = "";
            yield return null; yield return new WaitForEndOfFrame();
            Capture("chat-group-empty");
            SubmitHit(container.Q<Button>("chat-friend"));
            Require(container.Q(className: "ff-chat-root").ClassListContains("ff-chat-channel-empty"), "The empty friends tab did not show its source message.");
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(container.Q("buddy-list-window").resolvedStyle.display == DisplayStyle.Flex && !container.Q<Button>("buddy-warp").enabledSelf,
                "Buddy channel did not expose the native list with its empty-state controls.");
            using (var socialClient = new FusionClient())
            {
                // Exercise the player's entry point without a connection or an outgoing refresh.
                ui.ConfigureSocial(socialClient, new System.Threading.CancellationToken(true), null, null);
                var more = FFView.RequireClass<Button>(container, "ff-chat-social");
                Require(more.text == (locale == "ru" ? "ЕЩЁ" : "MORE"), "Buddy list management did not localize.");
                yield return null; yield return new WaitForEndOfFrame();
                RequireSlices(container.Q(className: "buddy-list-frame"), 10, 6, 30, 40);
                RequireSlices(container.Q(className: "buddy-delete"), 6, 6, 6, 6);
                RequireSlices(container.Q(className: "buddy-warp"), 6, 6, 4, 4);
                RequireSlices(container.Q(className: "buddy-add"), 6, 6, 4, 4);
                Capture("buddy-list");
                SubmitHit(more);
                yield return null; yield return null; yield return new WaitForEndOfFrame();
                Require(ui.Windows.Current == GameplayWindow.Contacts, "Contacts unavailable from the buddy list.");
                string contactsTitle = FFView.RequireClass<Label>(ui.Windows.View, "social-title").text;
                Require(contactsTitle == (locale == "ru" ? "ДРУЗЬЯ И ГРУППА" : "FRIENDS AND GROUP"), "Contacts did not bind the requested language.");
                Require(FFView.RequireClass<Label>(ui.Windows.View, "group-empty").resolvedStyle.display == DisplayStyle.Flex &&
                    FFView.RequireClass<Label>(ui.Windows.View, "friend-empty").resolvedStyle.display == DisplayStyle.Flex &&
                    !FFView.RequireClass<Button>(ui.Windows.View, "group-leave").enabledSelf, "Missing empty roster instructions.");
                Capture("contacts");
                GameplayUiValidationData.PopulateContacts(ui);
                yield return null; yield return null; yield return new WaitForEndOfFrame();
                Require(FFView.RequireClass<Label>(ui.Windows.View, "group-empty").resolvedStyle.display == DisplayStyle.None &&
                    FFView.RequireClass<Label>(ui.Windows.View, "friend-empty").resolvedStyle.display == DisplayStyle.None &&
                    FFView.RequireClass<Button>(ui.Windows.View, "group-leave").enabledSelf, "Roster actions did not refresh.");
                Require(FFView.RequireClass<Button>(ui.Windows.View, "group-leave").worldBound.xMax <=
                    FFView.RequireClass<ScrollView>(ui.Windows.View, "group-list").worldBound.xMax + 5 * scale + 1,
                    "Leave Group overflows the roster.");
                Capture("contacts-populated");
                SubmitHit(ui.Windows.View.Q<Button>("friend-chat-7"));
                yield return nanoComOpenDelay; yield return new WaitForEndOfFrame();
                Require(ui.Windows.Current == GameplayWindow.NanoCom && container.Q<Button>("buddy-7")?.ClassListContains("social-buddy-row--selected") == true,
                    "Contacts did not select the requested buddy in NanoCom.");
                Capture("buddy-chat");
                SubmitHit(more);
                yield return null; yield return null;
                SubmitHit(FFView.RequireClass<Button>(ui.Windows.View, "social-group-channel"));
                yield return nanoComOpenDelay; yield return new WaitForEndOfFrame();
                Require(ui.Windows.Current == GameplayWindow.NanoCom && container.Q(className: "ff-chat-root").ClassListContains("ff-chat-channel-group") &&
                    container.Q("buddy-list-window").resolvedStyle.display == DisplayStyle.None &&
                    container.Q<Label>(className: "party-name")?.text == "Luna Aurora", "The Group shortcut did not restore chat and the party HUD.");
                Require(Mathf.Abs(FFView.RequireClass<VisualElement>(container, "party-member-frame").worldBound.width - 198 * scale) < 1,
                    "The group did not share the player HUD scale.");
                Capture("group-chat");
                ui.ReceiveSocial(new ProtocolFrame(ProtocolSocial.Left, new byte[1]));
                ui.ReceiveSocial(new ProtocolFrame(ProtocolSocial.List, new byte[16]));
                SubmitHit(container.Q<Button>("chat-friend"));
                yield return null; yield return null;
                SubmitHit(more);
                yield return null; yield return null;
                SubmitHit(FFView.RequireClass<Button>(ui.Windows.View, "social-close"));
                Require(!ui.InputBlocked, "Closing contacts kept input blocked.");
                ui.ConfigureSocial(null, default, null, null);
            }
            ui.Windows.Open(GameplayWindow.NanoCom);
            yield return null; yield return null;
            Require(container.Q("buddy-list-window").resolvedStyle.display == DisplayStyle.Flex, "Returning to NanoCom lost the buddy tab.");
            SubmitHit(container.Q<Button>("buddy-add"));
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(container.Q<TextField>("buddy-full-name") != null && !container.Q<Button>("chat-all").enabledInHierarchy, "Add Buddy did not own input.");
            Capture("buddy-add");
            SubmitHit(container.Q<Button>("buddy-add-cancel"));
            SubmitHit(container.Q<Button>("chat-all"));
            string menuCaption = null; int menuEmote = -1, avatarEmote = -1;
            ui.RequestMenuChat = (caption, code) => { menuCaption = caption; menuEmote = code; return Task.CompletedTask; };
            ui.RequestEmote = code => { avatarEmote = code; return Task.CompletedTask; };
            if (container.Q<Button>(className: "ff-chat-quick") is { } quick) SubmitHit(quick);
            else
            {
                var button = container.Q<Button>("chat-menu");
                Hit(button);
                using var right = PointerDownEvent.GetPooled(new Event { type = EventType.MouseDown, button = 1, mousePosition = button.worldBound.center });
                right.target = button;
                button.SendEvent(right);
            }
            yield return null; yield return null;
            SubmitHit(container.Q<Button>("quick-item-0-7")); yield return null; yield return null;
            yield return new WaitForEndOfFrame();
            Capture("quick-chat");
            var readyMessage = container.Q<Button>("quick-item-7-61");
            string readyText = readyMessage.Q<Label>("quick-label").text;
            SubmitHit(readyMessage);
            Require(!string.IsNullOrWhiteSpace(readyText) && menuCaption == readyText && menuEmote == 0 &&
                history.contentContainer.childCount == 0, "Quick message was not sent with its localized text and emote.");
            SubmitHit(container.Q<Button>("chat-emotes")); yield return null; yield return null;
            Hit(container.Q<Button>("quick-item-0-1"));
            yield return new WaitForEndOfFrame();
            Capture("emote-root");
            SubmitHit(container.Q<Button>("quick-item-0-16")); yield return null; yield return null; yield return new WaitForEndOfFrame();
            Capture("emote-dances");
            foreach (var choice in container.Q("quick-submenu").Children().OfType<Button>()) Hit(choice);
            SubmitHit(container.Q<Button>("quick-item-16-328"));
            Require(avatarEmote == 42, "Tell Me Dance did not send the native emote code.");
            SubmitHit(container.Q<Button>("chat-emotes")); yield return null; yield return null;
            SubmitHit(container.Q<Button>("quick-item-0-18")); yield return null; yield return null; yield return new WaitForEndOfFrame();
            Capture("emote-menu");
            SubmitHit(container.Q<Button>("quick-item-18-330"));
            Require(avatarEmote == 44, "Retrobution Idol Pose did not send the native emote code.");
            input.value = "Offline UI validation";
            ui.SetInteractionSuspended(true);
            Require(!send.enabledInHierarchy, "External modal did not disable chat action.");
            SendNavigation(send); // Deliberate disabled-action attempt: must not dispatch the sender.
            Require(chatSends == 0 && history.contentContainer.childCount == 0, "External modal leaked chat send/history.");
            ui.SetInteractionSuspended(false);
            yield return null; yield return null;
            SubmitHit(send);
            Require(chatSends == 1 && sentChat == "Offline UI validation", "Chat did not call local sender once.");
            Require(history.contentContainer.childCount == 0, "Chat fabricated an optimistic server echo.");
            Require(!ui.Windows.IsOpen, "Source ChatModify=0 submit did not close NanoCom.");
            int beforeChatEcho = cues.Count;
            ui.ReceiveChat(ChatEcho(sentChat));
            Require(cues.Skip(beforeChatEcho).SequenceEqual(new[] { "outgoing_chat" }), "Own chat echo must play its outgoing sound once.");
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            string localSender = (locale == "ru" ? "[Локальный] " : "[Local] ") + "UI Validation: ";
            Require(history.contentContainer.childCount == 1 && history.Q<Label>("chat-message").text == localSender + sentChat,
                "Authoritative chat echo/name binding failed.");
            Capture("chat-echo");
            ui.Windows.Open(GameplayWindow.NanoCom);
            var checkChat = CheckChatOptions(chat, history, localSender);
            while (checkChat.MoveNext()) yield return checkChat.Current;
            for (int i = 0; i < 38; i++) ui.ReceiveChat(ChatEcho("Scroll " + i));
            yield return WaitRealtime(.35f); yield return new WaitForEndOfFrame();
            float chatBottom = history.scrollOffset.y;
            ScrollWheel(history.contentViewport, -8);
            yield return WaitRealtime(.3f); yield return new WaitForEndOfFrame();
            Require(chatBottom > 0 && history.scrollOffset.y < chatBottom, "Mouse wheel did not scroll populated chat history.");
            Capture("chat-wheel");
            float beforeThumb = history.scrollOffset.y;
            var dragChat = DragScrollbar(history, -16);
            while (dragChat.MoveNext()) yield return dragChat.Current;
            Require(Mathf.Abs(history.scrollOffset.y - beforeThumb) > 1, "Dragging the chat scrollbar did not scroll the history.");
            Capture("chat-thumb-dragged");
            input.value="/cashmall";
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            SubmitHit(send);
            Require(ui.Windows.Current==GameplayWindow.CashMall && chatSends==1,"Cash Mall command reached the shop without sending public chat.");
            yield return WaitRealtime(1.15f); yield return new WaitForEndOfFrame();
            RequireSlices(ui.Windows.View.Q("cash-tab-art-0"), 8, 32, 0, 0);
            Button previousTab = null;
            for (int tab = 0; tab < 5; tab++)
            {
                var button = ui.Windows.View.Q<Button>("cash-tab-" + tab);
                Require(previousTab == null || previousTab.worldBound.xMax <= button.worldBound.xMin,
                    "Adjacent shop tabs must have separate hit areas.");
                SubmitHit(button);
                previousTab = button;
            }
            yield return null; yield return new WaitForEndOfFrame();
            RequireSlices(ui.Windows.View.Q("cash-tab-art-4"), 36, 44, 0, 0);
            RequireSlices(ui.Windows.View.Q("cash-stuff"), 6, 6, 6, 4);
            var shopStatus = FFView.RequireClass<Label>(ui.Windows.View, "ff-cashmall-status");
            Require(!string.IsNullOrEmpty(shopStatus.text) && shopStatus.resolvedStyle.display == DisplayStyle.Flex &&
                ui.Windows.View.Q("cash-meter") == null && ui.Windows.View.Q("cash-scroll") == null,
                "Cash Mall must report service availability without rendering a sample balance or inert scrollbar.");
            Capture("cash-mall"); SubmitHit(ui.Windows.View.Q<Button>("cash-stuff"));
            Require(ui.Windows.Current==GameplayWindow.Inventory,"My Stuff opens the player's inventory.");
            ui.Windows.Close();

            RequirePlayedSounds(() => _ = ui.OfferTrade(91), "audio/sfx/ui/affirmation_screen_popup");
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(offerSends == 1 && trade.Snapshot.Phase == GameplayTradePhase.OutgoingOffer,
                "Sending a trade request should open a cancellable waiting dialog.");
            SubmitHit(FFView.RequireClass<Button>(container, "gameplay-prompt-cancel"));
            Require(offerCancels == 1, "The waiting dialog did not cancel its trade offer.");
            ui.ReceiveTrade(new ProtocolFrame(ProtocolTrade.OfferCancelled, ProtocolTrade.Participants(90, 90, 91)));

            int beforeTradeInvitation = cues.Count;
            var invitation = new ProtocolFrame(ProtocolTrade.Offer, ProtocolTrade.Participants(91, 91, 90));
            RequirePlayedSounds(() => ui.ReceiveTrade(invitation), "audio/sfx/ui/affirmation_screen_popup");
            ui.ReceiveTrade(invitation);
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(trade.Snapshot.Phase == GameplayTradePhase.IncomingOffer, "Incoming trade fixture was not decoded.");
            Require(cues.Skip(beforeTradeInvitation).SequenceEqual(new[] { "affirmation_screen_popup" }),
                "Opening an incoming trade invitation must play its popup cue once.");
            Capture("trade-invitation");
            SubmitHit(FFView.Require<Button>(container, "prompt-confirm"));
            Require(acceptSends == 1 && trade.Snapshot.Phase == GameplayTradePhase.IncomingOffer, "Trade acceptance fabricated server acknowledgement.");
            ui.ReceiveTrade(new ProtocolFrame(ProtocolTrade.Accepted, ProtocolTrade.Participants(90, 91, 90)));
            RequirePlayedSounds(() => ui.ReceiveTrade(TradeItemAcknowledgement()), "audio/sfx/ui/action_sucess");
            RequirePlayedSounds(() => ui.ReceiveTrade(new ProtocolFrame(ProtocolTrade.CashRegistered,
                ProtocolTrade.CashPayload(91, 91, 90, 123))), "audio/sfx/ui/action_sucess");
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(ui.Windows.Current == GameplayWindow.Trade, "Accepted trade did not open source panel.");
            Require(FFView.Require<Label>(ui.Windows.View, "trade-other-taros-label").text == "123", "Trade peer cash binding failed.");
            Require(FFView.Require<Image>(ui.Windows.View, "trade-other-slot-0-image").image != null, "Trade peer item icon missing.");
            Capture("trade-active");
            var tradeSource = FFView.Require<Button>(ui.Windows.View, "inventory-slot-0");
            var tradeDestination = FFView.Require<Button>(ui.Windows.View, "trade-own-slot-0");
            Vector2 fromPoint = tradeSource.worldBound.center, toPoint = tradeDestination.worldBound.center;
            using (var down = PointerDownEvent.GetPooled(new Event { type = EventType.MouseDown, button = 0, mousePosition = fromPoint }))
            { down.target = tradeSource; tradeSource.SendEvent(down); }
            yield return null;
            using (var moveOffer = PointerMoveEvent.GetPooled(new Event { type = EventType.MouseDrag, button = 0, mousePosition = toPoint, delta = toPoint - fromPoint }))
            { moveOffer.target = tradeSource; tradeSource.SendEvent(moveOffer); }
            yield return null;
            using (var up = PointerUpEvent.GetPooled(new Event { type = EventType.MouseUp, button = 0, mousePosition = toPoint }))
            { up.target = tradeSource; tradeSource.SendEvent(up); }
            Require(!offeredItem.IsEmpty && offeredItem.ItemId == session.Snapshot.Inventory[0].ItemId &&
                offeredItem.InventorySlot == 0 && offeredItem.TradeSlot == 0 && trade.Snapshot.OwnItems[0].IsEmpty,
                "Dropping an inventory item into the trade window must send its offer and wait for acknowledgement.");
            var tradeInput = FFView.Require<TextField>(ui.Windows.View, "trade-chat-input");
            var tradeSend = FFView.Require<Button>(ui.Windows.View, "trade-chat-send");
            Require(tradeInput.worldBound.xMax <= tradeSend.worldBound.xMin, "Trade input overlaps the send button.");
            foreach (var action in new[] { "trade-add-taros-label", "trade-submit-label", "trade-chat-send-label" })
            {
                var caption = FFView.Require<Label>(ui.Windows.View, action);
                var bounds = caption.MeasureTextSize(caption.text, 0, VisualElement.MeasureMode.Undefined,
                    0, VisualElement.MeasureMode.Undefined);
                Require(bounds.x <= caption.contentRect.width + 1, "Trade caption is clipped: " + caption.text);
            }
            var tradeHistory = FFView.Require<ScrollView>(ui.Windows.View, "trade-chat-history");
            tradeInput.value = "Offline <b>trade</b> validation";
            ui.SetInteractionSuspended(true);
            Require(!tradeSend.enabledInHierarchy, "External modal did not disable trade chat.");
            SendNavigation(tradeSend);
            Require(tradeChatSends == 0, "External modal leaked trade chat send.");
            ui.SetInteractionSuspended(false);
            yield return null; yield return null;
            SubmitHit(tradeSend);
            Require(tradeChatSends == 1 && sentTradeChat == "Offline <b>trade</b> validation", "Trade chat did not invoke local sender exactly once.");
            Require(tradeHistory.contentContainer.childCount == 0, "Trade chat fabricated an optimistic server echo.");
            RequirePlayedSounds(() => ui.ReceiveTrade(TradeChatEcho(sentTradeChat)), "audio/sfx/ui/outgoing_chat");
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(tradeHistory.contentContainer.childCount == 1, "Authoritative trade chat echo did not produce exactly one row.");
            var tradeLine = tradeHistory.contentContainer[0].Q<Label>("chat-message");
            Require(tradeLine != null && !tradeLine.enableRichText && tradeLine.text == "UI Validation: Offline <b>trade</b> validation",
                "Trade chat must preserve sender and render user markup as plain text.");
            Capture("trade-chat-echo");
            RequirePlayedSounds(() => SubmitHit(FFView.Require<Button>(ui.Windows.View, "trade-submit")), "audio/sfx/ui/yes_button");
            Require(confirmSends == 1 && !trade.Snapshot.OwnConfirmed, "Trade submit optimistically confirmed offer.");
            ui.ReceiveTrade(new ProtocolFrame(ProtocolTrade.Confirmed, ProtocolTrade.Participants(90, 91, 90)));
            Require(trade.Snapshot.OwnConfirmed, "Trade confirmation reply was not applied.");
            ui.ReceiveTrade(new ProtocolFrame(ProtocolTrade.Cancelled, ProtocolTrade.Participants(91, 91, 90)));
            Require(!ui.Windows.IsOpen && trade.Snapshot.Phase == GameplayTradePhase.Cancelled, "Server trade cancel did not close panel.");

            int requestedMentor = 0;
            ui.RequestMentor = id => { requestedMentor = id; return Task.CompletedTask; };
            ui.OpenMentor(1175, 1);
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Capture("mentor-warning");
            SubmitHit(ui.Windows.View.Q<Button>("mentor-yes"));
            yield return null; yield return null;
            var mentor = ui.Windows.View;
            Require(!mentor.Q<Button>("mentor-primary").enabledSelf, "Guide selection is enabled before a mentor was chosen.");
            foreach (string mentorArt in new[] { "ben", "dexter", "mojo", "edd" })
                Require(HasArtwork(mentor.Q(className: mentorArt + "-portrait")), "Initial guide choice is missing portrait: " + mentorArt);
            SubmitHit(FFView.RequireClass<Button>(FFView.RequireClass<VisualElement>(mentor, "mentor-card-dexter"), "mentor-card-toggle"));
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            CheckMentorLayout(mentor, "dexter");
            Capture("mentor-selection-dexter");
            SubmitHit(FFView.RequireClass<Button>(mentor, "mentor-primary"));
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            var dexterConfirm = BackgroundTexture(FFView.RequireClass<VisualElement>(mentor, "mentor-confirm-art"));
            Require(dexterConfirm && dexterConfirm.name == "dexter_confirm",
                "Dexter confirmation artwork changed.");
            CheckMentorCaption(FFView.RequireClass<Button>(mentor, "mentor-yes"));
            Capture("mentor-confirm-dexter");
            SubmitHit(FFView.RequireClass<Button>(mentor, "mentor-no"));
            yield return null; yield return null;
            SubmitHit(mentor.Q<Button>("mentor-toggle-ben"));
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            CheckMentorLayout(mentor, "ben");
            Capture("mentor-selection");
            SubmitHit(mentor.Q<Button>("mentor-primary"));
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            var benConfirm = BackgroundTexture(mentor.Q(className: "mentor-confirm-art"));
            Require(benConfirm && benConfirm.name == "ben_confirm", "Ben confirmation artwork changed.");
            Capture("mentor-confirm-ben");
            SubmitHit(mentor.Q<Button>("mentor-no"));
            yield return null; yield return null;
            Require(requestedMentor == 0 && session.Snapshot.Guide == 5, "Cancelling confirmation sent a guide change.");
            SubmitHit(mentor.Q<Button>("mentor-primary"));
            yield return null; yield return null;
            SubmitHit(mentor.Q<Button>("mentor-yes"));
            Require(requestedMentor == 4 && ui.CloseWindow() && ui.Windows.IsOpen && session.Snapshot.Guide == 5, "Guide changed before a server acknowledgement.");
            var reply = new byte[8]; Protocol0104.Write16(reply, 0, 4); Protocol0104.Write16(reply, 2, 1); Protocol0104.Write32(reply, 4, 2345);
            ui.ReceiveTravel(new ProtocolFrame(0x31000093, reply));
            Require(!ui.Windows.IsOpen && session.Snapshot.Guide == 4 && session.Snapshot.GuideCount == 1 && session.Snapshot.FusionMatter == 2345, "Guide acknowledgement did not settle the authoritative state.");
            var guideMessage = container.Q<NanoComMessageCard>("mission-nanocom-message");
            yield return null;
            Require(guideMessage?.resolvedStyle.display == DisplayStyle.Flex, "The guide message must appear when the mentor window closes.");
            Require(ui.Windows.Open(GameplayWindow.Journal), "The guide message must allow opening the journal.");
            yield return null;
            Require(guideMessage.resolvedStyle.display == DisplayStyle.None, "The guide message must not cover the open journal.");
            ui.CloseWindow();
            yield return null;
            Require(guideMessage.panel != null && guideMessage.resolvedStyle.display == DisplayStyle.Flex,
                "Closing the journal must restore the same guide message.");

            ui.OpenMentor(3035, 1);
            yield return null; yield return null;
            var change = ui.Windows.View;
            SubmitHit(FFView.RequireClass<Button>(FFView.RequireClass<VisualElement>(change, "mentor-card-mojo"), "mentor-card-toggle"));
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            CheckMentorLayout(change, "mojo");
            Capture("mentor-change");
            SubmitHit(FFView.RequireClass<Button>(change, "mentor-cancel"));
            Require(!ui.Windows.IsOpen && session.Snapshot.Guide == 4, "Cancelling a guide change must keep the current mentor.");

            int regeneration = 0, attempts = 0;
            var defeated = session.Snapshot.WithHealth(0).WithCondition(1 << 4);
            var revivalCues = new System.Collections.Generic.List<string>();
            RevivalActions NewRevival()
            {
                var actions = new RevivalActions((choice, _) =>
                {
                    regeneration = (int)choice;
                    attempts++;
                    return Task.CompletedTask;
                });
                actions.Observe(defeated);
                return actions;
            }
            var revives = NewRevival();
            void UpdateRevival(GameplayResurrection view, bool ready, float delta)
            {
                revives.Advance(ready, delta, Time.unscaledTimeAsDouble);
                view.Refresh(false);
            }
            using (var revival = new GameplayResurrection(container, locale, revives, FailMessage, revivalCues.Add))
            {
                UpdateRevival(revival, true, 0);
                yield return null; yield return null; yield return new WaitForEndOfFrame();
                Require(revivalCues.SequenceEqual(new[] { "open_screen" }), "The resurrection dialog must play its opening sound once.");
                Require(HasArtwork(revival.View.Q(className: "ff-resurrection-grim")) && revival.View.Q<Label>("resurrection-countdown").text.Contains("60"), "Resurrection art or initial countdown missing.");
                Capture("resurrection");
                SubmitHit(revival.View.Q<Button>("revive-phoenix"));
                UpdateRevival(revival, true, 61);
                Require(revivalCues.SequenceEqual(new[] { "open_screen", "button" }), "Phoenix and the countdown must not repeat the opening sound.");
                Require(regeneration == 3 && attempts == 1, "Phoenix choice leaked a second automatic request.");
            }
            revives = NewRevival();
            using (var revival = new GameplayResurrection(container, locale, revives, FailMessage, _ => { }))
            {
                UpdateRevival(revival, true, 59);
                UpdateRevival(revival, false, 2);
                Require(attempts == 1, "Automatic revival fired before the source timeout.");
                UpdateRevival(revival, true, 1);
                UpdateRevival(revival, true, 1);
                Require(regeneration == 1 && attempts == 2, "Automatic revival did not choose the nearest Resurrect 'Em.");
                Require(revival.View.Q<Label>("resurrection-countdown").text.Contains("0") &&
                    !revival.View.Q<Label>("resurrection-countdown").text.Contains("-1"), "Automatic revival countdown did not stop at zero.");
            }
            void FailMessage(string message) => throw new InvalidOperationException(message);
            using (var local = new FusionClient())
            {
                var bag = GameplayUiValidationData.Entry();
                Buffer.BlockCopy(bag.RawLoadData, 244, bag.RawLoadData, 256, 12);
                Protocol0104.Write16(bag.RawLoadData, 244 + 2 * 12, 1);
                Protocol0104.Write16(bag.RawLoadData, 244 + 2 * 12 + 2, short.MaxValue);
                session.SetWorld(bag); ui.ConfigureTravel(local, default, bag); ui.OpenCroc();
                yield return null; yield return null; yield return new WaitForEndOfFrame();
                var croc = ui.Windows.View;
                Require(HasArtwork(croc.Q(className: "croc-background")) && !croc.Q<Button>("croc-combine").enabledSelf, "Croc Pot did not start with an empty recipe.");
                var slotWithoutIcon = croc.Q<Button>("inventory-slot-2");
                var fallbackCaption = FFView.RequireClass<Label>(slotWithoutIcon, "inventory-item-count");
                Require(fallbackCaption.text == "#32767" && fallbackCaption.resolvedStyle.display == DisplayStyle.Flex,
                    "Croc Pot did not mark the occupied slot without a catalog icon.");
                SubmitHit(croc.Q<Button>("inventory-slot-0")); SubmitHit(croc.Q<Button>("croc-looks"));
                SubmitHit(croc.Q<Button>("inventory-slot-1")); SubmitHit(croc.Q<Button>("croc-stats"));
                yield return null; yield return new WaitForEndOfFrame();
                Require(croc.Q<Image>("looks-selected-icon").image && croc.Q<Image>("stats-selected-icon").image && croc.Q<Button>("croc-combine").enabledSelf, "Croc Pot failed to accept compatible style and stat items.");
                Require(!croc.Q<Image>("inventory-slot-0-image").image && !croc.Q<Image>("inventory-slot-1-image").image &&
                    FFView.RequireClass<Label>(croc, "croc-chance-number").text == "5",
                    "Croc Pot must hide selected items in the bag and show the grade for identical items.");
                Capture("croc-pot");
                SubmitHit(croc.Q<Button>("croc-combine")); yield return null; yield return null; yield return new WaitForEndOfFrame();
                Capture("croc-confirm");
                SubmitHit(container.Q<Button>("prompt-cancel")); SubmitHit(croc.Q<Button>("croc-clear"));
                Require(!croc.Q<Button>("croc-combine").enabledSelf && !session.Snapshot.Inventory[0].IsEmpty &&
                    croc.Q<Image>("inventory-slot-0-image").image && croc.Q<Image>("inventory-slot-1-image").image &&
                    FFView.RequireClass<Label>(croc, "croc-chance-number").text == "?",
                    "Clearing a Croc Pot recipe must restore both bag slots and reset the chance.");
                var sourceSlot = croc.Q<Button>("inventory-slot-0");
                var dropSlot = croc.Q<Button>("croc-looks");
                Vector2 start = sourceSlot.worldBound.center;
                Vector2 end = dropSlot.worldBound.center;
                yield return null; yield return new WaitForEndOfFrame();
                Capture("croc-before-drag");
                using (var down = PointerDownEvent.GetPooled(new Event { type = EventType.MouseDown, button = 0, mousePosition = start }))
                { down.target = sourceSlot; sourceSlot.SendEvent(down); }
                yield return null;
                using (var dragMove = PointerMoveEvent.GetPooled(new Event { type = EventType.MouseDrag, button = 0, mousePosition = end, delta = end - start }))
                { dragMove.target = sourceSlot; sourceSlot.SendEvent(dragMove); }
                yield return null; yield return new WaitForEndOfFrame();
                Capture("croc-drag-over-style");
                using (var up = PointerUpEvent.GetPooled(new Event { type = EventType.MouseUp, button = 0, mousePosition = end }))
                { up.target = sourceSlot; sourceSlot.SendEvent(up); }
                yield return null; yield return new WaitForEndOfFrame();
                Require(croc.Q<Image>("looks-selected-icon").image, "A bag item could not be dropped on the Croc Pot style slot.");
                Capture("croc-after-drag");
                session.ApplyFrame(GameplayUiValidationData.MoveAcknowledgement());
                yield return null; yield return new WaitForEndOfFrame();
                Require(!croc.Q<Image>("inventory-slot-0-image").image && croc.Q<Image>("inventory-slot-1-image").image,
                    "The open Croc Pot kept stale inventory slot icons after a move acknowledgement.");
                Capture("croc-pot-inventory-updated");
                ui.CloseWindow();

                var mentorNpc = new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = 1175, Id = 503, Hp = 1 };
                Require(ui.OpenNpcTravel(mentorNpc, WorldNpcCatalog.Load().Find(mentorNpc.NpcType)),
                    "Travel service menu for the guide NPC did not open.");
                var guideMenu = WaitForConversation();
                while (guideMenu.MoveNext()) yield return guideMenu.Current;
                yield return null; yield return new WaitForEndOfFrame();
                Require(ui.Windows.View.Q<Button>("travel-missions") == null && ui.Windows.View.Q<Button>("npc-mentor") != null,
                    "The time machine must not offer an empty mission list.");
                Capture("npc-time-machine-service");
                ui.CloseWindow();

                var services = CaptureNpcServices(local, locale);
                while (services.MoveNext()) yield return services.Current;
            }

            var weaponEntry = GameplayUiValidationData.Entry();
            Protocol0104.Write16(weaponEntry.RawLoadData, 136, 0);
            Protocol0104.Write16(weaponEntry.RawLoadData, 138, 328);
            Protocol0104.Write32(weaponEntry.RawLoadData, 140, 1);
            session.SetWorld(weaponEntry);
            Require(ui.Windows.Open(GameplayWindow.Inventory), "Unable to open equipped weapon preview.");
            yield return null; yield return null; yield return null; yield return new WaitForEndOfFrame();
            var weaponIcon = FFView.Require<Image>(ui.Windows.View, "equipment-type-0-image");
            var weaponItem = session.Snapshot.Equipment[0];
            string weaponAddress = GameplayUiCatalog.IconAddress(0, 385);
            Require(weaponItem.ItemType == 0 && weaponItem.ItemId == 328 &&
                GameplayUiCatalog.Load().Item(weaponItem, locale)?.IconAddress == weaponAddress &&
                weaponIcon.image && weaponIcon.image == FFWidgets.Texture(weaponAddress) && weaponIcon.worldBound.width > 0,
                "Equipped weapon 0/328 must display Wpnicon_385 in its inventory slot.");
            Capture("inventory-weapon-328");
            ui.CloseWindow();

            var missionFlow = CaptureMissionFlow(locale);
            while (missionFlow.MoveNext()) yield return missionFlow.Current;
            var journalContacts = CaptureJournalContacts(locale);
            while (journalContacts.MoveNext()) yield return journalContacts.Current;
            var rewardCounters = CaptureRewardCounters(locale);
            while (rewardCounters.MoveNext()) yield return rewardCounters.Current;
            var minimapDistrict = CaptureMinimapDistrict(locale);
            while (minimapDistrict.MoveNext()) yield return minimapDistrict.Current;
            // Egg acknowledgements append real chat messages. Run them after the empty-chat checks.
            var conditions = ExerciseConditionIcons(scale, locale);
            while (conditions.MoveNext()) yield return conditions.Current;
            Require(!finished, "An earlier action failed during validation.");
            Debug.Log("GAMEPLAY UI PLAYER SMOKE PASSED: HUD, NanoCom, guide pages, control cues, mentor selection/confirmation with retained Ben, inventory, NPC mission selection, journal, map, chat, trade, modal input, Nano Station, offline rankings and transport selection. Server replies were offline fixtures.");
            finished = true;
            Application.Quit(0);
        }

        IEnumerator CaptureNpcServices(FusionClient local, string locale)
        {
            // Open the production service menus. No rank provider, station command or departure is requested.
            IEnumerator OpenService(int type)
            {
                var npc = new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = type, Id = 10000 + type, Hp = 1 };
                Require(ui.OpenNpcTravel(npc, WorldNpcCatalog.Load().Find(type)) && ui.Windows.Current == GameplayWindow.NpcServices,
                    $"NPC {type} did not open its service menu.");
                return WaitForConversation();
            }

            var entry = GameplayUiValidationData.Entry();
            session.SetWorld(entry);
            ui.ConfigureTravel(local, default, entry);
            var menu = OpenService(640);
            while (menu.MoveNext()) yield return menu.Current;
            yield return null; yield return new WaitForEndOfFrame();
            Require(FFView.RequireClass<Label>(ui.Windows.View, "npc-service-name").text ==
                FFStyle.Caption(LocalizationCatalog.Lookup("content.npc.640.name", locale)), "Nano Station name must use the current language.");
            var stationAction = ui.Windows.View.Q<Button>("npc-use-service");
            Hit(stationAction);
            Capture("nano-station-service");
            SubmitHit(stationAction);
            yield return null; yield return null;
            var station = ui.Windows.View;
            Require(ui.Windows.Current == GameplayWindow.Nanos && station.ClassListContains("inventory-at-nano-station"),
                "The station opened a read-only collection.");
            int equipped = session.Snapshot.NanoSlots[0];
            var slot = station.Q<Button>("inventory-nano-" + equipped);
            station.Q<ScrollView>(className: "nano-inventory-grid").ScrollTo(slot);
            yield return null; yield return new WaitForEndOfFrame();
            SubmitHit(slot);
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            var card = FFView.RequireClass<VisualElement>(station, "nano-card-modal-live");
            Require(card.Q<Image>(className: "nano-station-portrait").image &&
                card.Query<VisualElement>(className: "nano-station-power--action").ToList().Count == 2,
                "Equipped Nano card is missing its portrait or alternative powers.");
            Hit(card.Q<Button>(className: "nano-station-unequip"));
            Capture("nano-station-card");
            SubmitHit(card.Q<Button>(className: "nano-station-close"));
            yield return null;
            Require(card.panel == null && ui.Windows.View == station && session.Snapshot.NanoSlots[0] == equipped,
                "Closing the Nano card changed its slot or dismissed the station.");
            SubmitHit(station.Q<Button>(className: "inventory-close"));
            Require(!ui.Windows.IsOpen, "Nano Station failed to close.");

            menu = OpenService(1750);
            while (menu.MoveNext()) yield return menu.Current;
            yield return null; yield return new WaitForEndOfFrame();
            Hit(ui.Windows.View.Q<Button>("race-start"));
            SubmitHit(ui.Windows.View.Q<Button>("race-rank"));
            Require(ui.Windows.Current == GameplayWindow.Race, "Race ranking menu did not open.");
            var ranks = ui.Windows.View;
            float settleBy = Time.realtimeSinceStartup + 5;
            while (!Mathf.Approximately(ranks.Q("rank-left").resolvedStyle.left, 8) ||
                   !Mathf.Approximately(ranks.Q("rank-right").resolvedStyle.left, 511))
            {
                Require(Time.realtimeSinceStartup < settleBy, "Race ranking panels did not finish sliding into view.");
                yield return null;
            }
            yield return new WaitForEndOfFrame();
            string firstPage = ranks.Q<Label>("rank-page").text;
            RequireSlices(ranks.Q(className: "ff-rank-shell"), 4, 4, 4, 4);
            RequireSlices(ranks.Q(className: "ff-rank-title"), 7, 7, 7, 7);
            RequireSlices(ranks.Q(className: "ff-rank-locations-back"), 10, 8, 30, 26);
            RequireSlices(ranks.Q(className: "ff-rank-right-back"), 10, 10, 10, 23);
            RequireSlices(ranks.Q(className: "ff-rank-tab-box"), 4, 4, 4, 4);
            RequireSlices(ranks.Q(className: "ff-rank-selection-outline"), 4, 4, 4, 4);
            RequireSlices(ranks.Q("rank-previous"), 5, 2, 0, 0);
            RequireSlices(ranks.Q("rank-next"), 2, 5, 0, 0);
            string firstLocation = ranks.Q<Label>("location").text;
            Require(firstLocation == FFStyle.Caption(LocalizationCatalog.Lookup("content.tabledata.instance.warp_name.15.str_name_string", locale)) &&
                ranks.Q<Label>("area").text == (locale == "ru" ? LocalizationCatalog.Lookup("content.transportation.region.future", locale) : "The Future") &&
                ranks.Q<Label>("rank-npc-name").text == FFStyle.Caption(LocalizationCatalog.Lookup("content.npc.1750.name", locale)),
                "The rankings must localize the agent, instance and region.");
            Require(ranks.Q<Label>("score-status-0").text == (locale == "ru" ? "Рейтинг недоступен." : "Rankings unavailable."),
                "Offline rankings must disclose the unavailable provider.");
            Capture("race-rankings-offline");
            SubmitHit(ranks.Q<Button>("rank-next"));
            yield return null; yield return null;
            Require(ranks.Q<Label>("rank-page").text != firstPage && ranks.Q<Label>("location").text == "" &&
                ranks.Q(className: "ff-rank-selection-outline") == null && ranks.Q("score-status-0") == null,
                "Changing pages must clear the selected race and its scores.");
            SubmitHit(ranks.Q<Button>(className: "ff-rank-location"));
            yield return null; yield return null;
            Require(ranks.Q<Label>("location").text.Length > 0 && ranks.Q<Label>("location").text != firstLocation,
                "Selecting a location must show its own scores.");
            RequireSlices(ranks.Q(className: "ff-rank-selection-outline"), 4, 4, 4, 4);
            var periods = ranks.Query<Button>(className: "ff-rank-period").ToList();
            string[] periodKeys = { "today", "week", "month", "all_time" };
            Require(periods.Count == periodKeys.Length, "Race rankings need all four periods.");
            var strip = ranks.Q(className: "ff-rank-periods").worldBound;
            float edge = strip.xMin;
            for (int i = 0; i < periods.Count; i++)
            {
                var period = periods[i];
                var bounds = period.worldBound;
                var face = period.Q<Label>(className: "ff-rank-period-face");
                Require(Mathf.Abs(edge - bounds.xMin) < 1 && face != null && !face.isElided &&
                    face.text == FFStyle.Caption(LocalizationCatalog.Lookup("ui.race.rank.period." + periodKeys[i], locale)),
                    "Incorrect race tab layout or label for " + periodKeys[i]);
                edge = bounds.xMax;
                Require(container.panel.Pick(new Vector2(bounds.xMin + 2, bounds.center.y)) == period &&
                    container.panel.Pick(new Vector2(bounds.xMax - 2, bounds.center.y)) == period,
                    "Race tab edges must remain clickable for " + periodKeys[i]);
                SubmitHit(period);
                yield return null; yield return new WaitForEndOfFrame();
                Require(period.focusController.focusedElement == period &&
                    periods.Single(button => button.ClassListContains("ff-rank-period--selected")) == period &&
                    ranks.Q<Label>("caption-0").text == FFStyle.Caption(LocalizationCatalog.Lookup("ui.race.rank.best." + periodKeys[i], locale)) &&
                    ranks.Q<Label>("caption-1").text == FFStyle.Caption(LocalizationCatalog.Lookup("ui.race.rank.top." + periodKeys[i], locale)),
                    "Race period selection, focus or score captions did not match " + periodKeys[i]);
                Capture("race-rankings-" + periodKeys[i].Replace('_', '-'));
            }
            Require(Mathf.Abs(edge - strip.xMax) < 1, "Race period buttons must fill their panel.");
            SubmitHit(ranks.Q<Button>("rank-previous"));
            Require(ranks.Q<Label>("rank-page").text == firstPage, "Race rankings did not return to the first page.");
            SubmitHit(ranks.Q<Button>("rank-close"));
            Require(!ui.Windows.IsOpen, "Race rankings failed to close.");

            // Same published routes as LiveGameplayTravelSmoke. Registration is initial world state only.
            var catalog = WorldTravelCatalog.Load();
            foreach (int tripId in new[] { 5, 78 })
            {
                var trip = catalog.Trips.Single(t => t.Id == tripId);
                var hub = catalog.Locations.Single(l => l.Type == trip.Type && l.Id == trip.From);
                var destination = catalog.Locations.Single(l => l.Type == trip.Type && l.Id == trip.To);
                var routeEntry = GameplayUiValidationData.Entry();
                routeEntry.X = hub.X; routeEntry.Y = hub.Y; routeEntry.Z = hub.Z;
                long flags = (1L << (trip.From - 1)) | (1L << (trip.To - 1));
                if (trip.Type == 1) Protocol0104.Write32(routeEntry.RawLoadData, 2504, checked((int)flags));
                else Protocol0104.Write64(routeEntry.RawLoadData, 2508, flags);
                session.SetWorld(routeEntry);
                ui.ConfigureTravel(local, default, routeEntry);
                int wallet = session.Snapshot.Taros;
                menu = OpenService(trip.Npc);
                while (menu.MoveNext()) yield return menu.Current;
                yield return null; yield return new WaitForEndOfFrame();
                SubmitHit(ui.Windows.View.Q<Button>("npc-use-service"));
                yield return null; yield return null;
                var routes = ui.Windows.View;
                var go = FFView.RequireClass<Button>(routes, "transport-go");
                Require(ui.Windows.Current == GameplayWindow.Travel && !go.enabledSelf && routes.Q<Image>(className: "transport-map").image,
                    "Transport must show its map and require a destination before departure.");
                Button Route() => routes.Q<Button>("transport-trip-" + trip.Id);
                string Fare() => Route().Q<Label>(className: "transport-route-fare").text;
                routes.Q<ScrollView>(className: "transport-routes").ScrollTo(Route());
                yield return null; yield return new WaitForEndOfFrame();
                Require(Fare() == trip.Cost.ToString() && Route().Q<Label>(className: "transport-route-name").text ==
                    FFStyle.Caption(GameplayUiController.TransportLocationName(destination, locale)), "Transport destination or fare mismatch.");
                SubmitHit(Route());
                yield return null; yield return null; yield return new WaitForEndOfFrame();
                Require(go.enabledInHierarchy && !Route().Q(className: "transport-route-selection").ClassListContains("transport-hidden"),
                    "Choosing an unlocked route did not highlight it and enable departure.");
                RequireSlices(Route().Q(className: "transport-route-selection"), 4, 4, 4, 4);
                RequireSlices(Route().Q(className: "transport-route-icon-back"), 5, 5, 5, 5);
                if (trip.Type == 1) Capture("transport-scamper");
                else
                {
                    Capture("transport-skyway");
                    var turbo = routes.Q<Button>(className: "transport-turbo");
                    var check = routes.Q(className: "transport-turbo-check");
                    var hint = FFView.RequireClass<Label>(routes, "transport-turbo-hint");
                    Require(turbo.enabledInHierarchy && hint.worldBound.height > 0 && !string.IsNullOrWhiteSpace(hint.text),
                        "Turbo Time must be selectable with a visible explanation.");
                    SubmitHit(turbo);
                    yield return null; yield return new WaitForEndOfFrame();
                    Require(Fare() == (2 * trip.Cost).ToString() && !check.ClassListContains("transport-hidden"),
                        "Turbo selection did not update the displayed fare and checkbox.");
                    Capture("transport-skyway-turbo");
                    SubmitHit(turbo);
                    Require(Fare() == trip.Cost.ToString(), "Turning turbo off did not restore the normal fare.");
                }
                SubmitHit(routes.Q<Button>(className: "transport-close"));
                Require(!ui.Windows.IsOpen && !ui.TravelBusy && session.Snapshot.Taros == wallet,
                    "Closing a route preview initiated travel or changed the balance.");
            }
        }

        IEnumerator CaptureMinimapDistrict(string locale)
        {
            ui.CloseWindow();
            var caption = FFView.Require<Label>(container, "hud-minimap-name");
            var entrance = CharacterLocations.Resolve(385000, 410000);
            string entranceName = CharacterLocations.District(entrance, locale);
            string exitName = CharacterLocations.District(CharacterLocations.Resolve(220000, 220000), locale);
            Require(entranceName.Length > 0 && exitName.Length > 0 && entranceName != exitName,
                "Dungeon minimap fixture needs two distinct named overworld districts.");

            session.Relocate(0, 385000, 410000, 0);
            Require(caption.text == entranceName, "Minimap did not show the overworld entrance district.");
            yield return null; yield return new WaitForEndOfFrame();
            Capture("minimap-dungeon-entrance");
            session.Relocate(0, 0, 0, 0);
            Require(caption.text.Length == 0, "Minimap named an unlabelled overworld tile.");
            session.Relocate(1, 220000, 220000, 0);
            Require(caption.text == entranceName, "Dungeon minimap forgot the last named overworld district.");
            Require(!ui.Windows.Open(GameplayWindow.Map), "A dungeon admitted the world map.");
            ui.Windows.Open(GameplayWindow.NanoCom);
            Require(!GameplayNanoComView.Action(ui.Windows.View, "map").enabledSelf, "The dungeon menu enabled its world-map button.");
            yield return dungeonMenuDelay;
            yield return null; yield return new WaitForEndOfFrame();
            Capture("dungeon-map-disabled");
            var mapButton = GameplayNanoComView.Action(ui.Windows.View, "map");
            session.Relocate(0, 385000, 410000, 0);
            Require(mapButton.enabledInHierarchy, "Leaving the instance did not enable the open menu's map.");
            session.Relocate(1, 220000, 220000, 0);
            Require(!mapButton.enabledInHierarchy, "Entering the instance left the open menu's map enabled.");
            SubmitHit(GameplayNanoComView.Action(ui.Windows.View, "close"));
            Require(!ui.Windows.IsOpen, "Closing NanoCom did not release input.");
            yield return drawerClosingStep; yield return new WaitForEndOfFrame();
            Capture("nanocom-closing");
            yield return drawerClosingStep;
            yield return null; yield return new WaitForEndOfFrame();
            Require(container.Q(className: "nanocom-drawer") == null, "The closed NanoCom menu remained attached.");
            Capture("minimap-dungeon-instance");

            session.Relocate(2, 0, 0, 0);
            Require(caption.text == entranceName, "Nested instance changed the dungeon minimap district.");
            string alternateLocale = locale == "ru" ? "en" : "ru";
            ui.SetLanguage(alternateLocale);
            Require(caption.text == CharacterLocations.District(entrance, alternateLocale),
                "Minimap did not relocalize the remembered district in an instance.");
            ui.SetLanguage(locale);
            session.Relocate(0, 220000, 220000, 0);
            Require(caption.text == exitName, "Dungeon exit did not display the new overworld district.");
            Require(ui.Windows.Supports(GameplayWindow.Map), "The dungeon exit did not restore world map access.");
            yield return null; yield return new WaitForEndOfFrame();
            Capture("minimap-dungeon-exit");

            var entry = GameplayUiValidationData.Entry();
            entry.MapNumber = 1;
            entry.PlayerId++;
            session.SetWorld(entry);
            Require(caption.text.Length == 0, "Minimap carried an overworld district into a different player's instance.");
            session.Relocate(0, 220000, 220000, 0);
            session.Clear();
            session.SetWorld(entry);
            Require(caption.text.Length == 0, "Minimap carried an overworld district into a new session after logout.");
            yield return null; yield return new WaitForEndOfFrame();
            Capture("minimap-dungeon-unknown");
        }

        IEnumerator ExerciseConditionIcons(float scale, string locale)
        {
            var entry = GameplayUiValidationData.Entry();
            Protocol0104.Write16(entry.RawLoadData, 1446 + 2 * 6, 4); // Numbuh Two, Run.
            Protocol0104.Write16(entry.RawLoadData, 1672, 1);
            session.SetWorld(entry);
            var active = FFView.RequireClass<VisualElement>(ui.Hud.View, "ff-active-nano-info");
            var strip = FFView.RequireClass<VisualElement>(ui.Hud.View, "gameplay-buffs");
            var catalog = GameplayUiCatalog.Load();
            void CheckStrip(params int[] ids)
            {
                Require(strip.childCount == ids.Length, "The status row lost an effect or retained an expired one.");
                for (int i = 0; i < ids.Length; i++)
                {
                    var cell = strip.ElementAt(i);
                    var icon = FFView.RequireClass<Image>(cell, "gameplay-buff-icon");
                    float x = 126 + i * 18;
                    Require(icon.image && icon.image == FFWidgets.Texture(catalog.BuffIcon(ids[i])) &&
                        Mathf.Abs(icon.worldBound.width - 16 * scale) < 1 &&
                        Mathf.Abs(cell.worldBound.xMin - ui.Hud.View.worldBound.xMin - x * scale) < 1 &&
                        Mathf.Abs(cell.worldBound.yMin - ui.Hud.View.worldBound.yMin - 36 * scale) < 1 &&
                        cell.worldBound.yMax <= active.worldBound.yMin + .1f &&
                        (i == 0 || strip.ElementAt(i - 1).worldBound.xMax <= cell.worldBound.xMin + .1f),
                        "Effect " + ids[i] + " is missing, out of order or covered by the active Nano.");
                }
            }
            const int running = 1, jumping = 1 << 2;
            ui.Hud.ShowConditions(running);
            yield return null; yield return new WaitForEndOfFrame();
            Require(active.resolvedStyle.display == DisplayStyle.Flex && active.worldBound.height > 0 &&
                FFView.RequireClass<Image>(active, "ff-active-nano-skill").image == FFWidgets.Texture(catalog.SkillIcon(4)),
                "Numbuh Two's selected skill must remain visible in the active panel.");
            CheckStrip(1);
            Capture("hud-nano-run");
            var buffs = new BuffState();
            buffs.Apply(new BuffUpdate { Id = 3, Operation = 1, Source = BuffState.EggSource, Condition = running | jumping,
                RemainingMilliseconds = 60000 }, Time.unscaledTimeAsDouble);
            ui.ShowEggPickup(154, 3);
            ui.ShowEggPickup(155, 1);
            ui.Tick(1.9f, null, false);
            ui.Hud.ShowConditions(buffs.Condition, buffs);
            yield return null; yield return new WaitForEndOfFrame();
            CheckStrip(1, 3);
            var egg = FFView.RequireClass<VisualElement>(container, "reward-drop--egg");
            void CheckEgg(int skill, int buff)
            {
                var icon = FFView.RequireClass<Image>(egg, "reward-egg-icon");
                Require(egg.worldBound.height > 0 && icon.image && icon.image == FFWidgets.Texture(catalog.BuffIcon(buff)) &&
                    FFView.RequireClass<Label>(egg, "reward-drop-text").text == catalog.SkillName(skill, locale),
                    "Coco's Egg must show the confirmed power independently of the active Nano.");
            }
            CheckEgg(154, 3);
            Require(FFView.RequireClass<Label>(strip.ElementAt(1), "gameplay-buff-timer").resolvedStyle.display == DisplayStyle.None &&
                buffs.EggFraction(3, Time.unscaledTimeAsDouble) is > 0 and <= 1,
                "The jump egg should count down on the icon without a numeric timer.");
            Capture("hud-nano-egg");
            ui.Tick(2.2f, null, false);
            ui.Tick(1.9f, null, false);
            ui.Hud.ShowConditions(buffs.Condition | GameplayHudController.Infection, buffs);
            yield return null; yield return new WaitForEndOfFrame();
            CheckStrip(17, 1, 3);
            CheckEgg(155, 1);
            Capture("hud-nano-egg-infection");
            ui.Tick(2.2f, null, false);
            Require(!egg.ClassListContains("reward-drop--visible"), "The egg notification must expire.");
            ui.Hud.ShowConditions(running);
            yield return null; yield return new WaitForEndOfFrame();
            CheckStrip(1);
            ui.Hud.ShowConditions(0);
            session.SetWorld(GameplayUiValidationData.Entry());
        }

        void RequirePlayedSounds(Action interaction, params string[] addresses)
        {
            var played = new System.Collections.Generic.List<string>();
            audioController.UiCuePlayed += played.Add;
            try { interaction(); }
            finally { audioController.UiCuePlayed -= played.Add; }
            foreach (string address in addresses)
            {
                var clip = ContentAssets.Load<AudioClip>(address);
                Require(clip && clip.samples > 0, "Missing or empty effect " + address);
            }
            if (AudioListener.volume > 0 && audioController.UiEffects.volume > 0)
                Require(played.SequenceEqual(addresses), "Unexpected UI sound sequence " + string.Join(", ", played));
        }

        IEnumerator CaptureRewardCounters(string locale)
        {
            var fm = FFView.RequireClass<VisualElement>(container, "reward-counter--fusion");
            var taros = FFView.RequireClass<VisualElement>(container, "reward-counter--taros");
            Require(fm.parent.parent == UiLayers.For(container).Host(UiLayer.Notification),
                "Reward counters must render above the chat and other HUD elements.");
            Require(!fm.ClassListContains("reward-counter--visible") && !taros.ClassListContains("reward-counter--visible"),
                "World entry or unrelated balance updates exposed a reward counter.");
            var before = session.Snapshot;
            var packet = new byte[56];
            Protocol0104.Write32(packet, 0, before.Taros + 12);
            Protocol0104.Write32(packet, 4, before.FusionMatter + 8);
            Protocol0104.Write32(packet, 8, before.NanoBattery + 3);
            Protocol0104.Write32(packet, 12, before.WeaponBattery + 4);
            packet[16] = 1;
            Protocol0104.Write16(packet, 36, 9);
            Protocol0104.Write16(packet, 38, 9);
            Protocol0104.Write32(packet, 40, 1);
            Protocol0104.Write32(packet, 48, 1);
            Protocol0104.Write32(packet, 52, before.Inventory.First(item => item.IsEmpty).Slot);
            RequirePlayedSounds(() =>
            {
                Require(session.ApplyFrame(new ProtocolFrame(ProtocolGameplay.Reward, packet)), "Currency reward packet was not applied.");
                Require(session.ApplyFrame(new ProtocolFrame(ProtocolGameplay.Reward, packet)), "Repeated reward post-state was not accepted.");
            }, "audio/sfx/environment/taros", "audio/sfx/world_events/fusionmatter");
            var drops = new[] { "crate", "potion", "boost" }
                .Select(role => FFView.RequireClass<VisualElement>(container, "reward-drop--" + role)).ToArray();
            var labels = drops.Select(drop => FFView.RequireClass<Label>(drop, "reward-drop-text")).ToArray();
            for (int frame = 0; frame < 15; frame++)
            {
                ui.Tick(.11f, null, false);
                yield return null; yield return new WaitForEndOfFrame();
                foreach (var label in labels)
                {
                    var bounds = label.worldBound;
                    Require(bounds.height > 0 && bounds.yMin >= container.worldBound.yMin &&
                        bounds.yMax <= Mathf.Min(fm.worldBound.yMin, taros.worldBound.yMin),
                        $"Reward caption crossed the currency row on frame {frame}: {label.text}");
                }
                if (frame == 0) Capture("reward-bounce");
            }

            string artLocale = locale == "ru" ? "ru" : "en";
            void Check(VisualElement lane, string art, int expectedTotal)
            {
                var image = FFView.RequireClass<Image>(lane, "reward-counter-art").image;
                Require(image && image == ContentAssets.Load<Texture2D>(GameplayRewardCounters.ArtAddress(artLocale, art)),
                    "Reward counter did not bind the published " + artLocale + " artwork for " + art + ".");
                Require(lane.resolvedStyle.display == DisplayStyle.Flex && lane.worldBound.width > 0,
                    "Reward lane is absent or has no rendered bounds: " + art);
                string digits = string.Concat(lane.Query<Label>(className: "reward-counter-digit").ToList().Select(label => label.text));
                Require(int.TryParse(digits, out var total) && total == expectedTotal, "Reward counter did not reach the authoritative " + art + " total.");
            }
            Check(fm, "fusion-matter", session.Snapshot.FusionMatter);
            Check(taros, "taros", session.Snapshot.Taros);
            Require(drops.All(drop => drop.resolvedStyle.display == DisplayStyle.Flex &&
                (drop.resolvedStyle.backgroundImage.texture || drop.resolvedStyle.backgroundImage.sprite) &&
                drop.Q<Label>(className: "reward-drop-text").text.StartsWith("+", StringComparison.Ordinal)),
                "Crate, potion and boost reward icons must each show their artwork and a localized count.");
            if (locale == "ru")
            {
                // JEFFE uses separate kerning pairs for capitals and small caps.
                float Width(string text) => labels[0].MeasureTextSize(text, 0, VisualElement.MeasureMode.Undefined,
                    0, VisualElement.MeasureMode.Undefined).x;
                float minimumAdvance = Width(".") * .5f;
                foreach (string letter in new[] { "Р", "р", "P", "p" })
                {
                    Require(Width(letter + ".") >= Width(letter) + minimumAdvance,
                        $"The full stop after {letter} collapses inside the crate caption.");
                }
            }
            for (int i = 0; i < labels.Length; i++)
            {
                var label = labels[i];
                var size = label.MeasureTextSize(label.text, 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined);
                Require(size.x <= label.contentRect.width + 1 && size.y <= label.contentRect.height + 1 &&
                    (i == 0 || labels[i - 1].worldBound.xMax <= label.worldBound.xMin),
                    "Reward caption is clipped or overlaps another reward: " + label.text);
            }
            var fullBag = FFView.RequireClass<VisualElement>(container, "reward-inventory-full");
            Require(fullBag.resolvedStyle.display == DisplayStyle.None,
                "The full inventory warning appeared with free slots.");
            Capture("reward-counters");
            ui.OpenNpcConversation(new WorldEntity { Kind = WorldEntityKind.Npc, Id = 611, NpcType = 769, Hp = 1 });
            var reveal = WaitForConversation();
            while (reveal.MoveNext()) yield return reveal.Current;
            ui.Tick(0, null, false);
            yield return null; yield return new WaitForEndOfFrame();
            Require(ui.Windows.Current == GameplayWindow.NpcMissions &&
                fm.resolvedStyle.display == DisplayStyle.None && taros.resolvedStyle.display == DisplayStyle.None &&
                drops.All(drop => drop.resolvedStyle.display == DisplayStyle.None), "NPC conversation leaked reward notifications.");
            Capture("npc-rewards-hidden");
            ui.CloseWindow();
            var closing = WaitForConversation();
            while (closing.MoveNext()) yield return closing.Current;
            for (int frame = 0; frame < 24; frame++) ui.Tick(.11f, null, false);
            Require(!fm.ClassListContains("reward-counter--visible") && !taros.ClassListContains("reward-counter--visible"),
                "Reward counters remained visible after the two-second hold and fade.");
            Require(drops.All(drop => !drop.ClassListContains("reward-drop--visible")), "Repeated reward post-state queued duplicate drops.");
            var task = WorldMissionCatalog.Load().Tasks.First(r => r.KillTypes.Length > 0 &&
                r.KillTypes[0] > 0 && r.ItemIds[0] > 0 && r.KillCounts[0] == 0);
            Protocol0104.Write32(packet, 28, task.KillTypes[0]);
            Protocol0104.Write16(packet, 36, 8);
            Protocol0104.Write16(packet, 38, (short)task.ItemIds[0]);
            Protocol0104.Write32(packet, 48, 2);
            Protocol0104.Write32(packet, 52, 0);
            Require(session.ApplyFrame(new ProtocolFrame(ProtocolGameplay.Reward, packet)), "Quest loot did not bind.");
            ui.Tick(.1f, null, false);
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            var notice = FFView.RequireClass<Label>(container, "reward-quest-notice");
            Require(notice.worldBound.height > 0 && notice.worldBound.xMin >= 0 &&
                notice.worldBound.xMax <= container.worldBound.xMax &&
                Mathf.Approximately(notice.resolvedStyle.scale.value.x, RetrobutionLayout.HudScale(container.layout.height)),
                "Quest pickup text must fit the screen at HUD scale.");
            Capture("quest-loot");
            ui.Tick(3.1f, null, false);
        }

        IEnumerator CaptureGuideHandIn(string locale)
        {
            // Number Two receives the first task of mission 508 and offers 522 independently.
            var contact = WorldMissionCatalog.Load().Find(467);
            var guide = WorldMissionCatalog.Load().Find(613);
            var speaker = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 611, NpcType = guide.GiverNpc, Hp = 1 };
            var entry = GameplayUiValidationData.Entry();
            Protocol0104.Write32(entry.RawLoadData, 2032, contact.TaskId);
            Protocol0104.Write32(entry.RawLoadData, 2500, contact.MissionId);
            session.SetWorld(entry);
            int submitted = 0, accepted = 0;
            ui.ConfigureMissions((task, npc) => {
                if (npc == speaker.Id) accepted = task;
                return Task.CompletedTask;
            }, (task, npc) => {
                if (npc == speaker.Id) submitted = task;
                return Task.CompletedTask;
            }, null, null);
            ui.OpenNpcConversation(speaker);
            yield return null;
            var opening = WaitForConversation();
            while (opening.MoveNext()) yield return opening.Current;
            var active = FFView.RequireClass<VisualElement>(ui.Windows.View, "npc-mission-active");
            SubmitHit(FFView.RequireClass<Button>(active, "npc-mission-option"));
            Require(submitted == contact.TaskId, "Selecting the active contact submitted a different task.");

            session.MissionEdge += ui.QueueMissionDialogue;
            try
            {
                Require(session.ApplyFrame(new ProtocolFrame(0x3100001e, ProtocolTravel.Words(contact.TaskId))) &&
                    session.ApplyFrame(new ProtocolFrame(0x3100001c, ProtocolTravel.Words(contact.NextTask, 0))),
                    "Mission hand-in and follow-up fixtures did not settle.");
                var bubble = FFView.RequireClass<VisualElement>(container, "world-speech--quest");
                var tail = FFView.RequireClass<VisualElement>(bubble, "world-speech-tail");
                var catalog = GameplayUiCatalog.Load();
                var line = catalog.MissionLine(contact.SuccessDialogue.BubbleString, locale);
                var guideMenu = ui.Windows.View;
                bubble.AddToClassList("world-annotation--visible");
                yield return null; yield return null;
                GameplayWorldAnnotations.PlaceAnnotation(bubble, container, new Vector3(.5f, .45f, 1), 38, tail, true);
                yield return null; yield return new WaitForEndOfFrame();
                var menu = FFView.RequireClass<VisualElement>(guideMenu, "npc-mission-panel");
                Require(FFView.RequireClass<Label>(bubble, "world-speech-copy").text == line &&
                    bubble.visible && Mathf.Approximately(menu.resolvedStyle.scale.value.x, bubble.resolvedStyle.scale.value.x) &&
                    !menu.worldBound.Overlaps(bubble.worldBound), "Quest speech lost priority or overlapped the NPC menu.");
                Capture("npc-guide-quest-speech");
                var offer = catalog.Mission(guide.TaskId, locale);
                var row = guideMenu.Q(className: "npc-mission-offers").Query<Button>(className: "npc-mission-option").ToList()
                    .Single(option => FFView.RequireClass<Label>(option, "npc-mission-option-title").text == offer.Title);
                SubmitHit(row);
                yield return null; yield return new WaitForEndOfFrame();
                var journal = ui.Windows.View;
                Require(journal.ClassListContains("ff-journal-root--offer") &&
                    FFView.RequireClass<Label>(journal, "mission-description-copy").text == offer.OfferDescription &&
                    offer.OfferDescription != line, "The guide offer reused the previous hand-in text.");
                CheckMissionTracker(FFView.RequireClass<VisualElement>(journal, "ff-mission-row--current"), true);
                Capture("journal-guide-offer");
                SubmitHit(FFView.RequireClass<Button>(journal, "mission-primary"));
                Require(accepted == guide.TaskId, "The guide offer dispatched a different starting task.");
                Require(session.ApplyFrame(new ProtocolFrame(0x3100001c, ProtocolTravel.Words(guide.TaskId, 0))) &&
                    session.Snapshot.RunningQuests.Any(q => q.TaskId == contact.NextTask) &&
                    session.Snapshot.RunningQuests.Any(q => q.TaskId == guide.TaskId) &&
                    bubble.parent == null, "Accepting a guide offer lost progress or left the previous speech on screen.");
            }
            finally
            {
                session.MissionEdge -= ui.QueueMissionDialogue;
            }
            ui.CloseWindow();
            yield return null;
        }

        IEnumerator CaptureTransportOffer(string locale)
        {
            var mission = WorldMissionCatalog.Load().Find(657);
            var entry = GameplayUiValidationData.Entry();
            entry.Level = mission.MinimumLevel;
            Protocol0104.Write32(entry.RawLoadData, 2032, 0);
            Protocol0104.Write32(entry.RawLoadData, 2500, 0);
            session.SetWorld(entry);
            var giver = new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = mission.GiverNpc, Id = 612, Hp = 1 };
            int accepted = 0;
            ui.ConfigureMissions((task, npc) => {
                if (npc == giver.Id) accepted = task;
                return Task.CompletedTask;
            }, null, null, null);
            var copy = GameplayUiCatalog.Load().Mission(mission.TaskId, locale);
            ui.OpenNpcConversation(giver);
            var opening = WaitForConversation();
            while (opening.MoveNext()) yield return opening.Current;
            var menu = ui.Windows.View;
            var row = menu.Q(className: "npc-mission-offers").Query<Button>(className: "npc-mission-option").ToList()
                .Single(option => FFView.RequireClass<Label>(option, "npc-mission-option-title").text == copy.Title);
            menu.Q<ScrollView>(className: "npc-mission-body").ScrollTo(row);
            yield return null;
            SubmitHit(row);
            yield return null; yield return new WaitForEndOfFrame();
            var journal = ui.Windows.View;
            Require(FFView.RequireClass<Label>(journal, "mission-description-copy").text == copy.OfferDescription &&
                copy.OfferDescription.Contains(locale == "ru" ? "Номер Два" : "Numbuh Two"),
                "The transport offer does not match the invitation from Numbuh Two.");
            Capture("journal-going-places-offer");
            SubmitHit(FFView.RequireClass<Button>(journal, "mission-primary"));
            Require(accepted == mission.TaskId &&
                session.ApplyFrame(new ProtocolFrame(0x3100001c, ProtocolTravel.Words(mission.TaskId, 0))),
                "Failed to accept the transport mission from Numbuh 1337.");
            ui.CloseWindow();
            yield return null;

            // Numbuh 599 is both the first contact and a S.C.A.M.P.E.R. operator.
            // An unlocked hub keeps the fixture completely offline.
            var hub = WorldTravelCatalog.Load().Locations.Single(h => h.Type == 1 && h.Npc == mission.EndNpc);
            Protocol0104.Write32(entry.RawLoadData, 2504, 1 << (hub.Id - 1));
            using var client = new FusionClient();
            ui.ConfigureTravel(client, default, entry);
            var contact = new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = hub.Npc, Id = 613, Hp = 1 };
            int submitted = 0;
            ui.ConfigureMissions(null, (task, npc) => {
                if (npc == contact.Id) submitted = task;
                return Task.CompletedTask;
            }, null, null);
            Require(ui.OpenNpcTravel(contact, WorldNpcCatalog.Load().Find(hub.Npc)) &&
                ui.Windows.Current == GameplayWindow.NpcServices && !ui.TravelBusy, "Missing transport and mission menu.");
            var reveal = WaitForConversation();
            while (reveal.MoveNext()) yield return reveal.Current;
            Require(container.Q(className: "world-speech--ordinary") == null,
                "The operator with an empty XDT greeting must not invent a speech bubble.");
            Capture("npc-transport-greeting");
            var missionRow = ui.Windows.View.Q<Button>("npc-missions");
            var missionIcon = FFView.RequireClass<VisualElement>(missionRow, GameplayUiController.MissionServiceIcon);
            var otherIcon = ui.Windows.View.Query<Image>(className: "npc-service-icon").ToList().First(i => i.image);
            var page = FFView.RequireClass<VisualElement>(missionIcon, "npc-service-page");
            Require(missionIcon.layout.size == otherIcon.layout.size && page.layout.height > 0 &&
                    missionIcon.worldBound.Contains(page.worldBound.center),
                "The mission and other service icons should have equal dimensions.");
            Capture("npc-mission-service");
            SubmitHit(missionRow);
            yield return null; yield return new WaitForEndOfFrame();
            Require(ui.CloseWindow() && ui.Windows.Current == GameplayWindow.NpcServices, "Esc bypassed the operator menu.");
            yield return null; yield return new WaitForEndOfFrame();
            SubmitHit(ui.Windows.View.Q<Button>("npc-missions"));
            yield return null; yield return new WaitForEndOfFrame();
            Require(ui.Windows.Current == GameplayWindow.NpcMissions && ui.ConversationNpcId == contact.Id,
                "The mission list lost the operator.");
            var active = FFView.RequireClass<VisualElement>(ui.Windows.View, "npc-mission-active");
            SubmitHit(FFView.RequireClass<Button>(active, "npc-mission-option"));
            session.MissionEdge += ui.QueueMissionDialogue;
            try
            {
                Require(submitted == mission.TaskId &&
                    session.ApplyFrame(new ProtocolFrame(0x3100001e, ProtocolTravel.Words(mission.TaskId))) &&
                    session.ApplyFrame(new ProtocolFrame(0x3100001c, ProtocolTravel.Words(mission.NextTask, 0))),
                    "The operator did not advance the accepted mission.");
            }
            finally { session.MissionEdge -= ui.QueueMissionDialogue; }
            yield return null; yield return new WaitForEndOfFrame();
            SubmitHit(FFView.RequireClass<Button>(ui.Windows.View, "npc-mission-corner"));
            yield return null; yield return new WaitForEndOfFrame();
            var greeting = FFView.RequireClass<VisualElement>(container, "world-speech--quest");
            var tail = FFView.RequireClass<VisualElement>(greeting, "world-speech-tail");
            greeting.AddToClassList("world-annotation--visible");
            yield return null; yield return null;
            GameplayWorldAnnotations.PlaceAnnotation(greeting, container, new Vector3(.5f, .45f, 1), 38, tail, true);
            yield return null; yield return new WaitForEndOfFrame();
            Require(ui.Windows.Current == GameplayWindow.NpcServices && ui.ConversationNpcId == contact.Id &&
                !ui.TravelBusy && greeting.ClassListContains("world-speech--quest") &&
                FFView.RequireClass<Label>(greeting, "world-speech-copy").text ==
                    GameplayUiCatalog.Load().MissionLine(mission.SuccessDialogue.BubbleString, locale),
                "Closing missions must restore the service choices without replacing the quest line.");
            Hit(ui.Windows.View.Q<Button>("npc-use-service"));
            Hit(ui.Windows.View.Q<Button>("npc-dismiss"));
            Capture("npc-transport-return");
            Require((ui.Windows.View.Q<Button>("npc-missions") != null) ==
                MissionRules.HasNpcMissions(contact.NpcType, WorldMissionCatalog.Load(), session.Snapshot),
                "The operator must only offer missions while there is something in the list.");
            SubmitHit(ui.Windows.View.Q<Button>("npc-dismiss"));
            Require(!ui.Windows.IsOpen && ui.ConversationNpcId == null, "Closing the operator did not release the conversation.");
            greeting.RemoveFromClassList("world-annotation--visible");
            yield return null;
        }

        IEnumerator CaptureMissionFlow(string locale)
        {
            var handIn = CaptureGuideHandIn(locale);
            while (handIn.MoveNext()) yield return handIn.Current;
            var transport = CaptureTransportOffer(locale);
            while (transport.MoveNext()) yield return transport.Current;

            // This authored level-four task has distinct giver/receiver NPCs,
            // a reward and no kill or item objectives or follow-up task.
            var mission = WorldMissionCatalog.Load().Find(2092);
            Require(mission is { IsFirst: true, IsFinal: true, NextTask: 0, RewardId: > 0 },
                "The journal visual fixture no longer describes a complete mission.");
            var entry = GameplayUiValidationData.Entry();
            entry.Level = mission.MinimumLevel;
            Protocol0104.Write32(entry.RawLoadData, 2032, 0);
            Protocol0104.Write32(entry.RawLoadData, 2500, 0);
            session.SetWorld(entry);

            var giver = new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = mission.GiverNpc, Id = 501, Hp = 1 };
            var receiver = new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = mission.EndNpc, Id = 502, Hp = 1 };
            int accepted = 0, completed = 0;
            ui.ConfigureMissions((task, npc) => {
                if (npc == giver.Id) accepted = task;
                return Task.CompletedTask;
            }, (task, npc) => {
                if (npc == receiver.Id) completed = task;
                return Task.CompletedTask;
            }, null, null);
            string title = GameplayUiCatalog.Load().Mission(mission.TaskId, locale)?.Title;
            Require(!string.IsNullOrWhiteSpace(title), "The journal fixture has no localized mission title.");
            ui.OpenNpcConversation(giver);
            Require(ui.Windows.Current == GameplayWindow.NpcMissions, "NPC dialogue bypassed the mission selection screen.");
            var offers = ui.Windows.View;
            yield return null; yield return null;
            var offer = offers.Q(className: "npc-mission-offers").Query<Button>(className: "npc-mission-option").ToList()
                .Single(row => row.Q<Label>(className: "npc-mission-option-title").text == title);
            offers.Q<ScrollView>(className: "npc-mission-body").ScrollTo(offer);
            var opening = WaitForConversation();
            while (opening.MoveNext()) yield return opening.Current;
            yield return null; yield return new WaitForEndOfFrame();
            Require(offer.Q<Image>(className: "npc-mission-option-icon").image &&
                !string.IsNullOrWhiteSpace(offers.Q<Label>(className: "npc-mission-name").text), "NPC mission name or icon is missing.");
            var optionTitle = FFView.RequireClass<Label>(offer, "npc-mission-option-title");
            Require(optionTitle.resolvedStyle.unityTextAlign == TextAnchor.MiddleLeft &&
                optionTitle.worldBound.xMin >= FFView.RequireClass<Image>(offer, "npc-mission-option-icon").worldBound.xMax,
                "The NPC mission title must align left after its icon.");
            Hit(offer);
            Capture("npc-mission-offers");
            SubmitHit(offer);
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            var journal = ui.Windows.View;
            Require(ui.Windows.Current == GameplayWindow.Journal && journal.Q<Label>(className: "ff-mission-title-label").text == title,
                "The selected NPC mission did not open its localized journal details.");
            Button MissionRow() => journal.Query<Button>("select-mission").ToList()
                .Single(button => button.parent.Q<Label>(className: "ff-row-title-label")?.text == title);
            Require(journal.Q(className: "ff-journal-details--offer") != null, "Journal did not show a mission offer.");
            Require(journal.Q(className: "ff-mission-reward-card") != null, "Missing reward preview.");
            Require(journal.Q(className: "ff-mission-row") == null, "Unaccepted offer appeared in the active journal.");
            CheckDialogTitle(journal);
            Capture("journal-offer");
            SubmitHit(FFView.RequireClass<Button>(journal, "ff-tutorial-mission-decline"));
            yield return null; yield return null;
            Require(accepted == 0 && ui.Windows.Current == GameplayWindow.NpcMissions, "Decline must return to the NPC without accepting.");
            var again = ui.Windows.View.Q(className: "npc-mission-offers").Query<Button>(className: "npc-mission-option").ToList()
                .Single(row => row.Q<Label>(className: "npc-mission-option-title").text == title);
            ui.Windows.View.Q<ScrollView>(className: "npc-mission-body").ScrollTo(again);
            yield return null;
            SubmitHit(again);
            yield return null; yield return null;
            var action = FFView.RequireClass<Button>(ui.Windows.View, "mission-primary");
            SubmitHit(action);
            Require(accepted == mission.TaskId, "Mission offer did not dispatch the giver and task.");
            Require(session.ApplyFrame(new ProtocolFrame(0x3100001c, ProtocolTravel.Words(mission.TaskId, 0))),
                "Mission start fixture was not applied.");
            Require(ui.Windows.Current == GameplayWindow.NpcMissions, "Confirmed acceptance must return to the giver.");
            yield return null; yield return new WaitForEndOfFrame();
            Capture("mission-accepted-menu");
            SubmitHit(FFView.RequireClass<Button>(ui.Windows.View, "npc-mission-close"));
            Require(!ui.Windows.IsOpen, "The giver menu did not close.");
            var acceptWait = WaitForConversation();
            while (acceptWait.MoveNext()) yield return acceptWait.Current;

            IEnumerator SelectActiveMission(WorldEntity npc)
            {
                ui.OpenNpcConversation(npc);
                yield return null; yield return null;
                var reveal = WaitForConversation();
                while (reveal.MoveNext()) yield return reveal.Current;
                var current = ui.Windows.View.Q(className: "npc-mission-active").Query<Button>(className: "npc-mission-option").ToList()
                    .Single(row => row.Q<Label>(className: "npc-mission-option-title").text == title);
                SubmitHit(current);
                yield return null; yield return null;
            }
            ui.OpenNpcConversation(giver);
            yield return null; yield return null;
            Require(!ui.Windows.View.Query<Label>(className: "npc-mission-option-title").ToList().Any(row => row.text == title),
                "The giver still lists an accepted mission whose next contact is a different NPC.");
            Require(session.Snapshot.RunningQuests.Any(quest => quest.TaskId == mission.TaskId),
                "Removing the giver option must keep the accepted task in the journal.");
            ui.CloseWindow();
            var visitWait = WaitForConversation();
            while (visitWait.MoveNext()) yield return visitWait.Current;
            var turnIn = SelectActiveMission(receiver);
            while (turnIn.MoveNext()) yield return turnIn.Current;
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            action = FFView.RequireClass<Button>(ui.Windows.View, "mission-primary");
            Require(action.ClassListContains("mission-primary--complete"), "Journal did not show the turn-in action.");
            CheckDialogTitle(ui.Windows.View);
            Capture("journal-turn-in");
            SubmitHit(action);
            Require(completed == mission.TaskId, "Turn-in did not dispatch the receiver and task.");
            Require(session.ApplyFrame(new ProtocolFrame(0x3100001e, ProtocolTravel.Words(mission.TaskId))) &&
                session.Snapshot.CompletedMissions.Contains(mission.MissionId), "Mission completion fixture did not settle.");

            Require(ui.Windows.Current == GameplayWindow.NpcMissions, "Confirmed completion must return to the receiver.");
            yield return null; yield return new WaitForEndOfFrame();
            Capture("mission-completed-menu");
            SubmitHit(FFView.RequireClass<Button>(ui.Windows.View, "npc-mission-close"));
            Require(!ui.Windows.IsOpen, "The receiver menu did not close.");
            var turnInWait = WaitForConversation();
            while (turnInWait.MoveNext()) yield return turnInWait.Current;
            Require(ui.Windows.Open(GameplayWindow.Journal), "The journal could not be reopened after turn-in.");
            journal = ui.Windows.View;
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            SubmitHit(FFView.RequireClass<Button>(journal, "ff-tab-completed"));
            yield return null; yield return null;
            SubmitHit(MissionRow());
            yield return null; yield return new WaitForEndOfFrame();
            Require(journal.Q(className: "ff-journal-details--complete") != null, "Completed mission details did not render.");
            CheckJournalHeadings(journal);
            Capture("journal-completed");
            var archivedMission = MissionRow();
            var archivedGroup = journal.Query(className: "ff-tutorial-mission-category").ToList()
                .Single(group => group.Contains(archivedMission));
            var archivedRows = FFView.RequireClass<VisualElement>(archivedGroup, "ff-tutorial-mission-category-rows");
            var expand = FFView.RequireClass<Button>(archivedGroup, "ff-journal-expand");
            RequireSlices(expand.Q(className: "retro-background"), 0, 0, 0, 0);
            SubmitHit(expand);
            yield return null; yield return new WaitForEndOfFrame();
            Require(archivedRows.resolvedStyle.display == DisplayStyle.None &&
                journal.Q<Label>(className: "ff-mission-title-label").text == title, "Collapsing a group lost the open note.");
            Capture("journal-completed-collapsed");
            SubmitHit(expand);
            yield return null; yield return null;
            Hit(MissionRow());
            SubmitHit(FFView.RequireClass<Button>(journal, "ff-tab-active"));
            yield return null; yield return new WaitForEndOfFrame();
            Require(journal.Q(className: "ff-mission-row") == null &&
                journal.Query(className: "ff-journal-empty-slot").ToList().Count == 6,
                "Returning to an empty journal must restore one empty place per visible category.");
            Capture("journal-active-empty");
            ui.CloseWindow();
            var closing = WaitForConversation();
            while (closing.MoveNext()) yield return closing.Current;
        }

        static void CheckMissionTracker(VisualElement row, bool readOnly)
        {
            var frame = FFView.RequireClass<VisualElement>(row, "ff-mission-row-frame");
            var check = FFView.RequireClass<VisualElement>(row, readOnly ? "ff-mission-row-tracked" : "ff-track-mission");
            var art = FFView.RequireClass<VisualElement>(check, "retro-background");
            Require(check.worldBound.height > 0 && Mathf.Abs(check.worldBound.width - check.worldBound.height) < 1 &&
                Mathf.Abs(check.worldBound.center.y - frame.worldBound.center.y) <= 1 &&
                Mathf.Abs(art.layout.width - 24) < 1 && Mathf.Abs(art.layout.height - 23) < 1,
                "The journal tracker is off center or its padded artwork was resized.");
            if (!readOnly) return;
            var tag = FFView.RequireClass<VisualElement>(row, "ff-mission-row-current");
            var title = FFView.RequireClass<Label>(row, "ff-row-title-label");
            var objective = FFView.RequireClass<Label>(row, "ff-row-objective-label");
            var button = FFView.RequireClass<Button>(row, "ff-select-mission");
            Require(tag.worldBound.yMax <= frame.worldBound.yMin + 1 && title.worldBound.yMin > frame.worldBound.yMin &&
                objective.worldBound.yMax <= frame.worldBound.yMax + 1 && button.layout.height >= 55 &&
                Mathf.Abs(frame.layout.height - button.layout.height - 6) <= 1 && row.layout.height >= 80,
                "The current mission must preserve the original row dimensions below its tag.");
        }

        static void CheckDialogTitle(VisualElement journal, bool multiline = false)
        {
            var header = FFView.RequireClass<VisualElement>(journal, "ff-mission-header");
            var title = FFView.RequireClass<Label>(header, "ff-mission-title-label");
            var level = FFView.RequireClass<Label>(header, "ff-mission-level-label");
            Require(!string.IsNullOrWhiteSpace(title.text) && title.resolvedStyle.unityTextAlign == TextAnchor.MiddleLeft &&
                Mathf.Abs(title.worldBound.xMin - level.worldBound.xMin) <= 2 && title.worldBound.yMax <= level.worldBound.yMin,
                "The mission dialog title must align left above the level.");
            var size = title.MeasureTextSize(title.text, title.contentRect.width, VisualElement.MeasureMode.AtMost,
                0, VisualElement.MeasureMode.Undefined);
            var line = title.MeasureTextSize("A", 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined);
            Require(size.y <= title.contentRect.height + 1 && (!multiline || size.y > line.y),
                $"Mission title '{title.text}' needs {size.y}px in {title.contentRect.height}px.");
        }

        IEnumerator CaptureJournalContacts(string locale)
        {
            var entry = GameplayUiValidationData.Entry();
            entry.Level = 15;
            var tracked = WorldMissionCatalog.Load().Find(2248);
            Protocol0104.Write32(entry.RawLoadData, 2500, tracked.MissionId);
            session.SetWorld(entry);
            // The first chapter of Genius Groves, Candy Coves wraps in the original title font.
            ui.OpenMissionReward(526, new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = 758, Id = 503,
                Hp = 1, X = 421583, Y = 381808, Z = -5273 });
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            CheckDialogTitle(ui.Windows.View, true);
            var row = FFView.RequireClass<VisualElement>(ui.Windows.View, "ff-mission-row--current");
            var tag = FFView.RequireClass<VisualElement>(row, "ff-mission-row-current");
            var frame = FFView.RequireClass<VisualElement>(row, "ff-mission-row-frame");
            Require(tag.worldBound.height > 0 && tag.worldBound.yMax <= frame.worldBound.yMin + 2 * row.worldTransform.m00 + 1,
                "The current mission tag overlapped the compact offer row.");
            Capture("journal-offer-long");
            ui.CloseWindow();

            // Flapjack has two placements on the same map. Away from a conversation the closest one wins.
            Protocol0104.Write32(entry.RawLoadData, 2032, 5069);
            Protocol0104.Write32(entry.RawLoadData, 2500, 803);
            session.SetWorld(entry);
            ui.ReceiveTravel(new ProtocolFrame(0x31000141, Array.Empty<byte>()));
            string cove = locale == "ru" ? "КОНФЕТНАЯ БУХТА - ПРИГОРОД" : "CANDY COVE - THE SUBURBS";
            string lake = locale == "ru" ? "ПРОТЕКАЮЩЕЕ ОЗЕРО - ПРИРОДА" : "LEAKEY LAKE - THE WILDS";
            void CheckLocation(string expected)
            {
                var label = FFView.RequireClass<Label>(ui.Windows.View, "mission-contact-location");
                Require(label.worldBound.height > 0 && label.text == expected, $"Expected contact at {expected}, got {label.text}.");
            }

            session.SetLocalPosition(new Vector3(4372, -59, 3040));
            Require(ui.Windows.Open(GameplayWindow.Journal), "Could not open journal near Candy Cove.");
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            var openContact = FFView.RequireClass<Label>(ui.Windows.View, "mission-contact-location");
            ui.ReceiveTravel(new ProtocolFrame(0x3100013b, ProtocolTravel.Words(1, 1, 505, 3150, 533200, 479200, -5377)));
            Require(openContact.text != lake, "The journal used an incomplete placement snapshot.");
            ui.ReceiveTravel(new ProtocolFrame(0x3100013b, ProtocolTravel.Words(2, 1, 504, 3150, 437200, 304000, -5901)));
            yield return null; yield return new WaitForEndOfFrame();
            Require(openContact.panel != null && openContact.text == cove, "The open contact did not update after the last placement chunk.");
            CheckLocation(cove);
            Capture("journal-contact-cove");
            ui.CloseWindow();
            session.SetLocalPosition(new Vector3(5332, -54, 4792));
            Require(ui.Windows.Open(GameplayWindow.Journal), "Could not open journal near Leakey Lake.");
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            CheckLocation(lake);
            Capture("journal-contact-lake");
            ui.CloseWindow();
            // A stale player position must never override the actual speaker.
            ui.OpenMissionReward(5069, new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = 3150, Id = 504,
                Hp = 1, X = 437200, Y = 304000, Z = -5901 });
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            CheckLocation(cove);
            Capture("journal-contact-speaker");
            ui.CloseWindow();
        }

        IEnumerator ExerciseInventoryTabs(VisualElement inventory, ScrollView grid)
        {
            var cabinet = FFView.RequireClass<VisualElement>(inventory, "inventory-stuff");
            var equipment = FFView.RequireClass<Button>(cabinet, "inventory-equipment-tab");
            var nanos = FFView.RequireClass<Button>(cabinet, "inventory-nanos-tab");
            var collection = FFView.RequireClass<VisualElement>(cabinet, "nano-inventory-slots");
            Require(collection.Q<Button>() == null, "Hidden Nano slots were built on equipment open.");
            var offset = grid.scrollOffset;
            Require(offset.y > 0, "Inventory did not scroll before switching tabs.");
            Require(cabinet.panel.Pick(cabinet.LocalToWorld(new Vector2(110, 12))) == equipment &&
                cabinet.panel.Pick(cabinet.LocalToWorld(new Vector2(140, 12))) == nanos,
                "Overlapping tab artwork intercepted the other tab's label.");
            var gap = cabinet.panel.Pick(cabinet.LocalToWorld(new Vector2(125, 12)));
            Require(gap != equipment && gap != nanos, "The gap between labels must not switch tabs.");
            var hover = HoverTab(nanos, "nanos");
            while (hover.MoveNext()) yield return hover.Current;
            SubmitHit(nanos);
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(collection.Query<Button>().ToList().Count == GameplayUiCatalog.Load().NanoIds.Count() &&
                Mathf.Abs(grid.scrollOffset.y - offset.y) < 1, "Nano tab did not inherit the cabinet scroll position.");
            var first = collection.Q<Button>();
            Capture("inventory-tab-nanos");
            hover = HoverTab(equipment, "equipment");
            while (hover.MoveNext()) yield return hover.Current;
            SubmitHit(equipment);
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            Require(Mathf.Abs(grid.scrollOffset.y - offset.y) < 1, "Equipment tab lost the shared scroll position.");
            Capture("inventory-tab-equipment");
            SubmitHit(nanos);
            Require(collection.Q<Button>() == first, "Reopening the Nano tab replaced the slot bindings.");
            SubmitHit(equipment);

            IEnumerator HoverTab(Button tab, string role)
            {
                var artwork = FFView.RequireClass<VisualElement>(cabinet, "inventory-inactive-" + role);
                var resting = artwork.resolvedStyle.backgroundImage;
                using (var enter = PointerEnterEvent.GetPooled())
                {
                    enter.target = tab;
                    tab.SendEvent(enter);
                }
                yield return null; yield return new WaitForEndOfFrame();
                Require(BackgroundTexture(artwork) && !resting.Equals(artwork.resolvedStyle.backgroundImage),
                    "Hover did not replace the inactive " + role + " tab artwork.");
                Capture("inventory-hover-" + role);
                using var leave = PointerLeaveEvent.GetPooled();
                leave.target = tab;
                tab.SendEvent(leave);
            }
        }

        IEnumerator ExerciseInventoryDrag(Button source, Button destination, Button equipment)
        {
            Hit(source);
            Hit(destination);
            Vector2 start = source.worldBound.center, end = destination.worldBound.center;
            using (var down = PointerDownEvent.GetPooled(new Event { type = EventType.MouseDown, button = 0, mousePosition = start }))
            {
                down.target = source;
                source.SendEvent(down);
            }
            yield return null;
            using (var motion = PointerMoveEvent.GetPooled(new Event { type = EventType.MouseDrag, button = 0, mousePosition = end, delta = end - start }))
            {
                motion.target = source;
                source.SendEvent(motion);
            }
            yield return null; yield return new WaitForEndOfFrame();
            Require(Mathf.Abs(source.resolvedStyle.opacity - .5f) < .01f &&
                destination.ClassListContains("inventory-drop-target") && equipment.ClassListContains("inventory-drop-target"),
                "Dragging did not mark the source, empty cell and matching equipment slot.");
            var floating = FFView.RequireClass<Image>(container, "inventory-drag-preview");
            Require(Vector2.Distance(floating.worldBound.center, end) < 2 && container.panel.Pick(end) == destination,
                "Inventory drag preview must follow the cursor without intercepting the target.");
            Capture("inventory-drag-over");
            using (var up = PointerUpEvent.GetPooled(new Event { type = EventType.MouseUp, button = 0, mousePosition = start }))
            {
                up.target = source;
                source.SendEvent(up);
            }
            yield return null; yield return new WaitForEndOfFrame();
            Require(itemSends == 0 && !source.ClassListContains("inventory-drag-source") &&
                !destination.ClassListContains("inventory-drop-target") && !equipment.ClassListContains("inventory-drop-target"),
                "Cancelling a drag left feedback active or sent a move.");
            Capture("inventory-drag-cancelled");
        }

        static void CheckMentorLayout(VisualElement view, string selected)
        {
            var intro = FFView.RequireClass<VisualElement>(view, "mentor-computress-frame");
            var heading = FFView.RequireClass<Label>(view, "mentor-heading");
            var action = FFView.RequireClass<Button>(view, "mentor-primary");
            Require(heading.layout.xMin >= intro.layout.xMax + 8, "Guide heading overlaps the introduction.");
            CheckMentorCaption(heading);
            CheckMentorCaption(action);
            foreach (var card in view.Query(className: "mentor-card").ToList())
            {
                var name = FFView.RequireClass<Label>(card, "mentor-card-name");
                var toggle = FFView.RequireClass<Button>(card, "mentor-card-toggle");
                Require(name.layout.xMax + 4 <= toggle.layout.xMin, "Guide name overlaps the selection control.");
                Require(card.ClassListContains("mentor-card--selected") == card.ClassListContains("mentor-card-" + selected),
                    "Incorrect guide selection marker.");
                CheckMentorCaption(name);
                if (card.ClassListContains("mentor-card--current"))
                    CheckMentorCaption(FFView.RequireClass<Label>(card, "mentor-card-current"));
            }
        }

        static void CheckEquipmentCaptions(VisualElement inventory)
        {
            var slots = inventory.Query(className: "inventory-equipment-slot").ToList();
            Require(slots.Count == 9, $"Expected 9 equipment slots, found {slots.Count}.");
            foreach (var slot in slots)
            {
                var caption = FFView.RequireClass<Label>(slot, "inventory-item-caption");
                Require(caption.worldBound.width > 0 && !string.IsNullOrWhiteSpace(caption.text),
                    $"Missing equipment caption on {slot.name}.");
                Require(Mathf.Approximately(caption.resolvedStyle.fontSize, 9f),
                    $"Equipment caption {caption.text} has font size {caption.resolvedStyle.fontSize}px, expected 9px.");
                float width = caption.MeasureTextSize(caption.text, 0, VisualElement.MeasureMode.Undefined,
                    0, VisualElement.MeasureMode.Undefined).x;
                Require(width > 0 && width <= caption.contentRect.width,
                    $"Equipment caption {caption.text} needs {width}px in {caption.contentRect.width}px.");
            }
        }

        static void CheckMentorCaption(TextElement caption)
        {
            if (caption is Button)
                Require(caption.resolvedStyle.paddingLeft >= 8 && caption.resolvedStyle.paddingRight >= 8, "Guide action needs text margins.");
            float width = caption.MeasureTextSize(caption.text, 0, VisualElement.MeasureMode.Undefined,
                0, VisualElement.MeasureMode.Undefined).x;
            Require(width > 0 && width <= caption.contentRect.width + 1,
                $"Guide caption {caption.text} needs {width}px in {caption.contentRect.width}px.");
        }

        static void CheckJournalHeadings(VisualElement journal)
        {
            var headings = journal.Query(className: "ff-tutorial-mission-category-heading").ToList();
            Require(headings.Count == 6, "Journal category headings are missing.");
            foreach (var heading in headings)
            {
                var title = FFView.RequireClass<Label>(heading, "ff-tutorial-mission-category-title");
                var count = FFView.RequireClass<Label>(heading, "ff-tutorial-mission-category-count");
                float width = title.MeasureTextSize(title.text, 0, VisualElement.MeasureMode.Undefined,
                    0, VisualElement.MeasureMode.Undefined).x;
                Require(title.layout.xMin + width + 4 <= count.layout.xMin,
                    $"Journal heading {title.text} touches its counter {count.text}.");
            }
        }

        IEnumerator CheckChatOptions(VisualElement chat, ScrollView history, string localSender)
        {
            var options = SettingsPreferences.Defaults();
            options["display"]["chat_timestamp"] = true;
            options["display"]["nanocom_clock"] = false;
            options["colors"]["general"] = 12;
            ui.ApplyDisplayPreferences(options);
            ui.ReceiveChat(ChatEcho("Clock check"));
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            var clockPanel = FFView.RequireClass<VisualElement>(container, "ff-minimap-clock");
            var messages = history.Query<Label>(className: "ff-chat-message").ToList();
            Require(clockPanel.resolvedStyle.display == DisplayStyle.None && messages.Count == 2 &&
                messages[0].text.StartsWith(localSender) && messages[1].text.StartsWith("[") &&
                messages[1].text.EndsWith("] " + localSender + "Clock check") && messages[1].resolvedStyle.color.r < .01f,
                "Chat changed an old timestamp, lost its palette, or left a disabled clock visible.");
            Capture("chat-timestamp");
            ui.ApplyDisplayPreferences(SettingsPreferences.Defaults());
            yield return null; yield return new WaitForEndOfFrame();
            Require(clockPanel.resolvedStyle.display == DisplayStyle.Flex, "Re-enabling the HUD clock had no effect.");
            var grip = FFView.RequireClass<Button>(chat, "ff-chat-resize");
            Vector2 saved = default;
            void Save(Vector2 size) => saved = size;
            ui.ChatResized += Save;
            try
            {
                Hit(grip);
                var start = grip.worldBound.center;
                var end = start + new Vector2(-300, 130);
                using (var down = PointerDownEvent.GetPooled(new Event { type = EventType.MouseDown, button = 0, mousePosition = start }))
                { down.target = grip; grip.SendEvent(down); }
                yield return null;
                using (var drag = PointerMoveEvent.GetPooled(new Event { type = EventType.MouseDrag, button = 0, mousePosition = end, delta = end - start }))
                { drag.target = grip; grip.SendEvent(drag); }
                yield return null; yield return new WaitForEndOfFrame();
                Capture("chat-resizing");
                using (var up = PointerUpEvent.GetPooled(new Event { type = EventType.MouseUp, button = 0, mousePosition = end }))
                { up.target = grip; grip.SendEvent(up); }
                yield return null; yield return new WaitForEndOfFrame();
                Require(saved == new Vector2(325, 135) && Mathf.Abs(chat.worldBound.yMax - container.worldBound.yMax) < 1 &&
                    chat.ClassListContains("ff-chat-window") && container.Q(className: "ff-chat-compact") != null,
                    "Chat did not commit its compact size or lost the bottom edge.");
                Capture("chat-compact");
            }
            finally { ui.ChatResized -= Save; }
        }

        IEnumerator WaitForConversation()
        {
            float deadline = Time.realtimeSinceStartup + 4;
            while (container.Q(className: "npc-conversation-entering") != null)
            {
                Require(Time.realtimeSinceStartup < deadline, "NPC conversation did not finish opening.");
                yield return null;
            }
        }

        static Texture2D BackgroundTexture(VisualElement element)
        {
            var background = element.resolvedStyle.backgroundImage;
            if (background.texture) return background.texture;
            return background.sprite ? background.sprite.texture : null;
        }

        static bool HasArtwork(VisualElement element) =>
            element.worldBound.width > 0 && element.worldBound.height > 0 && BackgroundTexture(element) != null;

        static ProtocolFrame ChatEcho(string text)
        {
            var bytes = new byte[264]; Protocol0104.Write32(bytes, 0, 90);
            Protocol0104.WriteUtf16(bytes, 4, 128, text);
            return new ProtocolFrame(ProtocolChat.Success, bytes);
        }

        static ProtocolFrame TradeChatEcho(string text)
        {
            // Success has no request-only freechat byte or failure error code: exact size272.
            var bytes = new byte[272];
            Array.Copy(ProtocolTrade.Participants(90, 91, 90), bytes, 12);
            Protocol0104.WriteUtf16(bytes, 12, 128, text);
            return new ProtocolFrame(ProtocolTradeChat.Success, bytes);
        }

        IEnumerator CheckJournalScroll(int trackedMission)
        {
            var journal = ui.Windows.View;
            var list = FFView.RequireClass<ScrollView>(journal, "ff-journal-list");
            var body = FFView.RequireClass<ScrollView>(journal, "mission-description");
            var current = FFView.RequireClass<VisualElement>(journal, "ff-mission-row--current");
            // Exercise both scroll bars even with the shortest translations. The caller
            // closes this test view before the next capture.
            list.style.height = 150;
            FFView.RequireClass<Label>(body, "mission-description-copy").style.minHeight = 260;
            yield return null; yield return null;
            ScrollWheel(list.contentViewport, 2);
            ScrollWheel(body.contentViewport, 2);
            yield return null; yield return null;
            float listOffset = list.scrollOffset.y;
            float bodyOffset = body.scrollOffset.y;
            Require(listOffset > 0 && bodyOffset > 0, "Journal list or description did not scroll.");
            var tick = new byte[32];
            Protocol0104.Write32(tick, 0, session.Snapshot.Hp);
            Protocol0104.Write32(tick, 24, session.Snapshot.NanoBattery);
            for (int i = 0; i < 3; i++)
            {
                Protocol0104.Write16(tick, 4 + i * 6, (short)(i + 1));
                Protocol0104.Write16(tick, 6 + i * 6, 1);
                Protocol0104.Write16(tick, 8 + i * 6, (short)(29 + i * 30));
            }
            Require(session.ApplyFrame(new ProtocolFrame(ProtocolGameplay.Tick, tick)), "Journal tick fixture failed.");
            yield return null; yield return null;
            Require(journal.Contains(current), "A stamina tick rebuilt journal rows.");
            Require(session.ApplyFrame(new ProtocolFrame(0x310000ef, ProtocolTravel.Words(trackedMission))),
                "Journal tracking acknowledgement failed.");
            yield return null; yield return null;
            Require(Mathf.Abs(list.scrollOffset.y - listOffset) < 1 && Mathf.Abs(body.scrollOffset.y - bodyOffset) < 1,
                $"Journal scroll reset after updates: list {listOffset} to {list.scrollOffset.y}, description {bodyOffset} to {body.scrollOffset.y}.");
            Debug.Log($"JOURNAL SCROLL PRESERVED: list={listOffset}, description={bodyOffset}");
        }

        IEnumerator ExerciseFirstUse(string locale)
        {
            // The chat checks below start with an empty history and verify the first server echo.
            var options = SettingsPreferences.Defaults();
            options["display"]["npc_messages_in_chat"] = false;
            ui.ApplyDisplayPreferences(options);
            var entry = GameplayUiValidationData.Entry();
            ui.ConfigureFirstUse(entry, _ => Task.CompletedTask);
            ui.CheckFirstUse(46);
            ui.Tick(0, null, false);
            yield return null; yield return new WaitForEndOfFrame();
            var welcome = FFView.RequireClass<VisualElement>(container, "ff-world-welcome");
            ui.Tick(14.9f, null, false);
            Require(welcome.parent != null, "The sector welcome disappeared before its XDT duration.");
            Capture("computress-welcome");
            ui.Tick(.2f, null, false);
            yield return null; yield return new WaitForEndOfFrame();
            Require(welcome.parent == null, "The sector welcome remained visible after 15 seconds.");
            Capture("computress-expired");
            ui.CheckFirstUse(2);
            ui.Tick(0, null, false);
            yield return null; yield return new WaitForEndOfFrame();
            SubmitHit(FFView.RequireClass<Button>(container, "ff-world-welcome-dismiss"));
            Require(container.Q(className: "ff-world-welcome") == null, "Dismiss did not clear the next hint.");
            var accepted = new ProtocolFrame(0x3100001c, ProtocolTravel.Words(467, 0));
            Require(session.ApplyFrame(accepted), "Task start fixture did not bind.");
            ui.Tick(0, null, false);
            yield return null; yield return new WaitForEndOfFrame();
            var message = FFView.RequireClass<Label>(container, "ff-world-welcome-body");
            Require(message.text == GameplayUiCatalog.Load().FirstUseMessage(15, locale).message,
                "Accepted task did not show the localized map hint.");
            Capture("computress-map-after-task");
            SubmitHit(FFView.RequireClass<Button>(container, "ff-world-welcome-dismiss"));
            Require(session.ApplyFrame(accepted), "Repeated task fixture did not bind.");
            ui.Tick(0, null, false);
            Require(container.Q(className: "ff-world-welcome") == null, "Map hint repeated for an already recorded flag.");
            Require(session.ApplyFrame(new ProtocolFrame(0x3100002d, ProtocolTravel.Words(467))), "Failed to retire the hint fixture.");
            ui.ConfigureFirstUse(entry, null);
            ui.ApplyDisplayPreferences(SettingsPreferences.Defaults());
        }

        static IEnumerator DragScrollbar(ScrollView view, float deltaY)
        {
            var thumb = view.verticalScroller.slider.Q(className: "unity-base-slider__dragger");
            Require(thumb != null && thumb.worldBound.height > 0 && view.verticalScroller.resolvedStyle.display == DisplayStyle.Flex,
                "The scroll view must expose a draggable thumb.");
            var thumbStart = thumb.worldBound.center;
            var thumbEnd = thumbStart + new Vector2(0, deltaY);
            var hit = view.panel.Pick(thumbStart);
            Require(hit != null && view.verticalScroller.slider.Contains(hit), "The thumb is covered by " + hit);
            using (var down = PointerDownEvent.GetPooled(new Event { type = EventType.MouseDown, button = 0, mousePosition = thumbStart }))
            { down.target = hit; hit.SendEvent(down); }
            yield return null;
            using (var motion = PointerMoveEvent.GetPooled(new Event { type = EventType.MouseDrag, button = 0, mousePosition = thumbEnd, delta = thumbEnd - thumbStart }))
            { motion.target = hit; hit.SendEvent(motion); }
            yield return null;
            using (var up = PointerUpEvent.GetPooled(new Event { type = EventType.MouseUp, button = 0, mousePosition = thumbEnd }))
            { up.target = hit; hit.SendEvent(up); }
            yield return null; yield return new WaitForEndOfFrame();
        }

        static void ScrollWheel(VisualElement target, float amount)
        {
            using var wheel = WheelEvent.GetPooled(new Event { type = EventType.ScrollWheel,
                mousePosition = target.worldBound.center, delta = new Vector2(0, amount) });
            wheel.target = target;
            target.SendEvent(wheel);
        }

        void ValidateNanoBelt()
        {
            var belt = ui.NanoHud.View;
            Require(FFView.Require<Image>(belt, "nano-belt-background").image != null, "Source Nano belt texture missing from bundle.");
            for (int slot = 0; slot < 3; slot++)
            {
                Require(session.Snapshot.NanoSlots[slot] == slot + 1, "Fixture Nano equipment slot was not decoded.");
                Require(FFView.Require<VisualElement>(belt, "nano-slot-" + slot).resolvedStyle.display == DisplayStyle.Flex,
                    "Equipped Nano slot is hidden: " + slot);
                foreach (string part in new[] { "portrait", "skill", "skill-back", "key" })
                    Require(FFView.Require<Image>(belt, $"nano-{slot}-{part}").image != null, "Nano source/catalog texture missing: " + slot + " " + part);
                foreach (string part in new[] { "skill", "key" })
                {
                    var control = FFView.Require<Image>(belt, $"nano-{slot}-{part}");
                    var bounds = control.worldBound;
                    Require(bounds.width > 0 && bounds.height > 0, "Nano control has no rendered area: " + slot + " " + part);
                    var originalPickingMode = control.pickingMode;
                    control.pickingMode = PickingMode.Position;
                    try
                    {
                        var lowerEdge = new Vector2(bounds.center.x, bounds.yMax - 1);
                        Require(control.panel.Pick(lowerEdge) == control,
                            "The lower edge of a Nano control is clipped or covered: " + slot + " " + part);
                    }
                    finally { control.pickingMode = originalPickingMode; }
                    Require(bounds.xMin >= container.worldBound.xMin && bounds.xMax <= container.worldBound.xMax &&
                        bounds.yMin >= container.worldBound.yMin &&
                        bounds.yMax <= container.worldBound.yMax - 9 * RetrobutionLayout.HudScale(container.resolvedStyle.height),
                        "Nano control has lost its lower screen margin: " + slot + " " + part);
                }
                var portrait = FFView.Require<Image>(belt, $"nano-{slot}-portrait");
                var clip = FFView.Require<VisualElement>(belt, $"nano-{slot}-portrait-clip");
                float sourceScale = RetrobutionLayout.HudScale(container.resolvedStyle.height);
                Require(Mathf.Abs(clip.resolvedStyle.height - 72) < .1f && clip.worldBound.height > 0,
                    "Nano portrait clip lost its source height before first layout: " + slot);
                Require(Mathf.Abs(portrait.worldBound.width - 72 * sourceScale) < .8f &&
                    Mathf.Abs(portrait.worldBound.height - 160 * sourceScale) < .8f &&
                    Mathf.Abs(portrait.worldBound.yMax - clip.worldBound.yMax) < .8f &&
                    clip.resolvedStyle.overflow == Overflow.Visible,
                    "Nano portrait must extend above the belt without moving its lower edge: " + slot);
                AvatarPixelEvidence(portrait, "nano-model-" + slot);
                int selectedStyles = 0;
                for (int style = 0; style < 3; style++)
                {
                    var front = FFView.Require<Image>(belt, $"nano-{slot}-front-{style}");
                    if (front.resolvedStyle.display != DisplayStyle.Flex) continue;
                    selectedStyles++;
                    Require(front.image != null && FFView.Require<Image>(belt, $"nano-{slot}-back-{style}").image != null &&
                        FFView.Require<Image>(belt, $"nano-{slot}-style-{style}").image != null, "Visible Nano type frame has missing texture.");
                }
                Require(selectedStyles == 1, "Nano type must select exactly one original frame family.");
            }
            Require(FFView.Require<Label>(belt, "nano-battery-count").text == "0050" &&
                FFView.Require<Label>(belt, "weapon-battery-count").text == "0025", "Battery counts do not retain source four-digit formatting.");
            foreach (string kind in new[] { "nano", "weapon" })
                Require(FFView.Require<VisualElement>(belt, kind + "-battery").resolvedStyle.display == DisplayStyle.Flex &&
                    FFView.Require<Image>(belt, kind + "-battery-background").image != null, "Known battery texture/count is hidden or missing: " + kind);
        }

        static ProtocolFrame TradeItemAcknowledgement()
        {
            var item = new TradeItem(1, 1, 0, 0, 0);
            var first = ProtocolTrade.ItemPayload(91, 91, 90, item);
            var bytes = new byte[44]; Array.Copy(first, bytes, first.Length);
            Array.Copy(first, 12, bytes, 28, 16);
            return new ProtocolFrame(ProtocolTrade.ItemRegistered, bytes);
        }

        static void RequireSlices(VisualElement element, int left, int right, int top, int bottom)
        {
            Require(element != null, "Missing sliced background.");
            var style = element.resolvedStyle;
            var background = style.backgroundImage;
            var texture = background.sprite ? background.sprite.texture : background.texture;
            Require(texture && texture.width > left + right && texture.height > top + bottom &&
                style.unitySliceLeft == left && style.unitySliceRight == right &&
                style.unitySliceTop == top && style.unitySliceBottom == bottom,
                $"Invalid 9-slice on {element.name} ({string.Join(" ", element.GetClasses())}).");
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        static Color32[] ReadPixels(RenderTexture source)
        {
            // Resolve MSAA before reading the camera target on Vulkan as well as D3D.
            var image = UiSmokeCapture.Resolve(source);
            try { return image.GetPixels32(); }
            finally { Destroy(image); }
        }

        void AvatarPixelEvidence(Image binding, string name)
        {
            var texture = binding.image as RenderTexture;
            Require(texture && texture.IsCreated(), "Avatar has no live render texture: " + name);
            var physical = binding.worldBound.size * binding.panel.scaledPixelsPerPoint;
            float sampleScale = Mathf.Min(2, 4096 / Mathf.Max(physical.x, physical.y));
            Require(texture.width >= physical.x * sampleScale - 2 && texture.height >= physical.y * sampleScale - 2,
                $"Preview is undersized for its displayed pixels: {name}, texture={texture.width}x{texture.height}, display={physical}.");
            int supportedMsaa = SystemInfo.GetRenderTextureSupportedMSAASampleCount(new RenderTextureDescriptor(texture.width, texture.height, RenderTextureFormat.ARGB32, 24) { msaaSamples = 4 });
            var samples = previewSamples.Read(texture);
            Require(samples.Color >= supportedMsaa && samples.Depth >= supportedMsaa,
                $"Preview MSAA mismatch for {name}: color={samples.Color}, depth={samples.Depth}, expected={supportedMsaa}.");
            var pixels = ReadPixels(texture);
            int foreground = pixels.Count(c => c.a > 32 && (c.r < 240 || c.g < 240 || c.b < 240));
            int transparent = pixels.Count(c => c.a < 16);
            int colors = pixels.Where(c => c.a > 32).Select(c => (c.r / 8, c.g / 8, c.b / 8)).Distinct().Count();
            // Save even a failed target so a clear-only or all-white frame can be examined.
            var image = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false);
            try
            {
                image.SetPixels32(pixels); image.Apply();
                string directory = UiSmokeLaunch.OutputDirectory("GameplayUiValidation");
                Directory.CreateDirectory(directory); File.WriteAllBytes(Path.Combine(directory, name + ".png"), image.EncodeToPNG());
            }
            finally { Destroy(image); }
            Debug.Log($"GAMEPLAY AVATAR PIXELS {name}: {texture.width}x{texture.height}, foreground={foreground}, transparent={transparent}, colors={colors}");
            foreach (var camera in preview.GetComponentsInChildren<Camera>())
                if (camera.targetTexture == texture)
                    Debug.Log($"GAMEPLAY AVATAR CAMERA {name}: enabled={camera.enabled}, position={camera.transform.position}, near={camera.nearClipPlane}, far={camera.farClipPlane}, mask={camera.cullingMask}");
            Require(foreground > Mathf.Max(12, pixels.Length / 200) && transparent > pixels.Length / 100 && colors >= 12,
                $"Avatar pixels are blank, white, or lack a rendered character: {name} (foreground={foreground}, transparent={transparent}, colors={colors}).");
        }

        void AssertCompositedAvatar(Image binding, Color32[] shown, Color32[] hidden, string name)
        {
            var rect = binding.worldBound;
            int left = Mathf.Clamp(Mathf.FloorToInt(rect.xMin), 0, target.width), right = Mathf.Clamp(Mathf.CeilToInt(rect.xMax), 0, target.width);
            int top = Mathf.Clamp(Mathf.FloorToInt(rect.yMin), 0, target.height), bottom = Mathf.Clamp(Mathf.CeilToInt(rect.yMax), 0, target.height);
            int changed = 0;
            for (int y = top; y < bottom; y++)
                for (int x = left; x < right; x++)
                {
                    int index = (target.height - 1 - y) * target.width + x;
                    var a = shown[index]; var b = hidden[index];
                    if (Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b) > 24) changed++;
                }
            Debug.Log($"GAMEPLAY AVATAR COMPOSITE {name}: changed={changed}, bounds={rect}");
            Require(changed > Mathf.Max(8, (right - left) * (bottom - top) / 500), "Rendered avatar did not contribute visible panel pixels: " + name);
        }

        void Hit(Button button)
        {
            Require(button.enabledInHierarchy, "Disabled hit target: " + button.name);
            Require(button.worldBound.width > 0 && button.worldBound.height > 0, "Empty hit target: " + button.name);
            Require(container.panel.Pick(button.worldBound.center) == button, "Covered or displaced hit target: " + button.name);
        }

        void SubmitHit(Button button) { Hit(button); button.Focus(); SendNavigation(button); }

        static void SendNavigation(Button button)
        {
            using var evt = NavigationSubmitEvent.GetPooled(); evt.target = button; button.SendEvent(evt);
        }

        void Capture(string name)
        {
            Require(target && target.IsCreated(), "UI render target was not initialized.");
            var image = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
            var previous = RenderTexture.active;
            try
            {
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0); image.Apply();
                Require(image.GetPixels32().Where((_, index) => index % 64 == 0).Select(c => (c.r, c.g, c.b, c.a)).Distinct().Count() > 20,
                    "Blank gameplay UI capture: " + name);
                string directory = UiSmokeLaunch.OutputDirectory("GameplayUiValidation");
                Directory.CreateDirectory(directory);
                File.WriteAllBytes(Path.Combine(directory, name + ".png"), image.EncodeToPNG());
                Debug.Log("GAMEPLAY UI CAPTURE: " + name);
            }
            finally { RenderTexture.active = previous; Destroy(image); }
        }

        void Fail(Exception error)
        {
            if (finished) return;
            finished = true; Debug.LogException(error);
            Debug.LogError("GAMEPLAY UI PLAYER SMOKE FAILED"); Application.Quit(1);
        }

        void OnDestroy()
        {
            if (preview) { preview.SetGameplayAvatar(null); preview.SetGameplayPortrait(null); }
            ui?.Dispose(); container?.RemoveFromHierarchy();
            FrontendController.ReleaseCapturePanel(frontend, panel);
            if (target) { target.Release(); Destroy(target); }
        }
    }
}
#endif
