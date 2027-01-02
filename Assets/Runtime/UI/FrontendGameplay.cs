using FFOne.Integration;

using FFOne.Content;

using FFOne.Network;

using System;

using System.Threading.Tasks;

using System.Collections.Generic;

using System.Linq;

using FFOne.World;

using UnityEngine;

using UnityEngine.InputSystem;

using CharacterInfo = FFOne.Network.CharacterInfo;



namespace FFOne.UI

{

    public sealed partial class FrontendController

    {

        static readonly GameplayAction[] nanoActions = { GameplayAction.Nano1, GameplayAction.Nano2, GameplayAction.Nano3 };
        NanoSummonGuard nanoSummonGuard;

        void ObserveNanoUi()
        {
            bool open = gameplayUi.InputBlocked || revivePrompt != null || worldMenu != null || settings?.Visible == true ||
                modal != null || networkWorld && (networkWorld.AimingLauncher || networkWorld.DetachedCameraActive);
            nanoSummonGuard.Observe(open, Time.unscaledTimeAsDouble);
        }

        GameplayUiSession gameplayState;

        GameplayUiController gameplayUi;

        GameplayResurrection revivePrompt;

        readonly Queue<NetworkEvent> deferredGameplayEvents = new();




        bool DeferGameplayEvent(NetworkEvent value)

        {

            if (!networkWorld || gameplayUi != null || worldLifetime == null || !value.IsShard || value.Kind != NetworkEventKind.Packet) return false;

            // LOADING_COMPLETE is acknowledged before the buddy list is sent. Asset loading

            // may still yield on the main thread before StartGameplayUiAsync subscribes.

            if (deferredGameplayEvents.Count >= 4096)

            {

                DisposeWorldFlow(); Session?.Dispose(); Session = new FusionClient();

                SetWorldPresentation(false); ShowLogin(); SetBusy(false);

                ShowError("Excessive gameplay startup event backlog."); return true;

            }

            deferredGameplayEvents.Enqueue(value); return true;

        }



        async Task StartGameplayUiAsync(WorldEntry entry, CharacterInfo character)

        {

            StopGameplayUi();

            gameplayState = new GameplayUiSession();

            var operation = worldLifetime;

            var activeSession = Session;

            gameplayState.MissionEdge += QueueMissionDialogue;
            var cancellation = operation.Token;
            networkWorld.EnterGameplay(gameplayState, entry, character, activeSession, cancellation,
                () => worldTransition, ShowError);

            // EnterGameplay applies extended Nano pages and initial buffs. Later packets
            // stay in deferredGameplayEvents until the HUD has subscribed.
            bool animatedNanos = (bool?)preferences.Committed["display"]?["animated_nanos"] ?? true;
            var icons = GameplayHudController.EntryIcons(gameplayState.Snapshot, gameplayState.Buffs.Condition, animatedNanos);
            await Task.WhenAll(icons.Select(address => ContentAssets.GetAsync<Texture2D>(address, cancellation)));
            if (!CurrentWorldOperation(operation)) return;

            gameplayState.ContentChanged += SyncWorldNano;
            SyncWorldNano(gameplayState.Snapshot);
            BindWorldEffects();

            gameplayUi = new GameplayUiController(Root, gameplayState, language, OpenSettings, () => ToggleWorldMenuCore(true), PlayUiSound, ToggleFullscreen);

            void PlayNpcVoice(int type, string cue, Transform speaker)
            {
                if (!audio || !CurrentWorldOperation(operation)) return;
                _ = audio.PlayNpcVoice(WorldNpcCatalog.Load().Find(type), cue,
                    VoiceLanguage, AudioGain(preferences.Committed, "voice"), operation.Token, speaker);
            }
            gameplayUi.ServiceVoice = (npc, cue) =>
            {
                if (npc == null || !networkWorld || !networkWorld.Replicas || !audio || !CurrentWorldOperation(operation))
                    return Task.CompletedTask;
                var actor = networkWorld.Replicas.FindNpc(npc.Id);
                var speaker = actor ? actor.transform : null;
                var definition = WorldNpcCatalog.Load().Find(npc.NpcType);
                float gain = AudioGain(preferences.Committed, "voice");
                return cue == "ClickMove"
                    ? audio.PlayTransportDeparture(definition, VoiceLanguage, gain, operation.Token, speaker)
                    : audio.PlayNpcVoice(definition, cue, VoiceLanguage, gain, operation.Token, speaker);
            };

            gameplayUi.PresetServer = profiles?.Current.Key;
            gameplayUi.AdminPreferences = preferences;
            gameplayUi.NanoRewardWorld = networkWorld;
            gameplayUi.MissionSpeaker = FindMissionSpeaker;
            gameplayUi.MissionVoiceRequested = PlayNpcVoice;

            gameplayUi.NanoComPresented = (npcType, nanoMission) => {
                if (!CurrentWorldOperation(operation)) return;
                PlayNpcVoice(npcType, "CommOut", null);
                if (!nanoMission || !networkWorld || !networkWorld.Player || !networkWorld.View) return;
                NativeCombatEffect.Spawn(networkWorld.Player, GameplayMissionProgression.NanoTimeEffect, 1, false, networkWorld.View, -1);
                PlayUiSound("nano_creation_complete");
            };

            gameplayUi.ChatResized += preferences.SaveChatSize;
            gameplayUi.ChatVisibilityChanged += preferences.SaveChatVisibility;
            gameplayUi.ApplyDisplayPreferences(preferences.Committed);

            gameplayUi.ConfigureFirstUse(entry, id => activeSession.SetFirstUseAsync(id, operation.Token));

            gameplayUi.FirstUseVoice = cue => {

                const string prefix = "Computress_";

                if (!audio) return;
                if (cue == null) audio.StopFirstUseVoice();
                else if (cue.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))

                    _ = audio.PlayServiceVoice("computress", cue.Substring(prefix.Length), VoiceLanguage,

                        AudioGain(preferences.Committed, "voice"), operation.Token);

            };

            gameplayUi.InputGateChanged += ApplyWorldInputGate;

            var preview = rosterPreview;

            networkWorld.LandedOnNpc = actor => gameplayUi?.OnNpcHeadLanding(actor);

            gameplayUi.ConfigureAppearancePreview(character, preview, () => {
                SaveCharacterVoice(character.Uid, character.Voice);

                if (preview) preview.RefreshGameplayAppearance(character);

                if (networkWorld && !networkWorld.RefreshAppearance(character, out var failure)) ShowError(failure);

            });

            if (preview) gameplayUi.InventoryAvatarChanged += preview.SetGameplayAvatar;

            if (preview) gameplayUi.InventoryRotationRequested += preview.Rotate;

            BindMissionUi();

            gameplayUi.ConfigureServices(activeSession, operation.Token);

            gameplayUi.ResolveServiceNpc = id => networkWorld && networkWorld.Replicas ?

                networkWorld.Replicas.FindNpc(id) : null;

            gameplayUi.ConfigureTravel(activeSession, operation.Token, entry);

            gameplayUi.SyncWarpPosition = SyncNpcWarpPositionAsync;

            gameplayUi.RetainWarpActors = networkWorld.Replicas.RetainWarpActors;

            gameplayUi.ConfigureRankProvider(profiles.Current?.Endpoint.Host);

            gameplayUi.ConfigureSocial(activeSession, operation.Token,

                () => networkWorld && networkWorld.Replicas ? networkWorld.Replicas.Session.Entities : Array.Empty<WorldEntity>(), entry.BootstrapPackets);

            gameplayUi.SetChatSender(text => activeSession.SendFreeChatAsync(text, operation.Token));

            gameplayUi.ConfigureChatCommands(entry.UserLevel, networkWorld);
            try { gameplayUi.LoadTranslations(); }
            catch (Exception error) { Debug.LogWarning("ToSer: " + error.Message); }

            gameplayUi.RequestMenuChat = (text, emote) => activeSession.SendMenuChatAsync(text, emote, operation.Token);

            gameplayUi.RequestEmote = emote => networkWorld.SendAvatarEmoteAsync(emote, false,
                code => activeSession.SendAvatarEmoteAsync(entry.PlayerId, code, operation.Token));

            gameplayUi.ConfigureTrade(new GameplayTradeSession(entry.PlayerId), new GameplayTradeActions {

                Offer = peer => activeSession.SendTradeOfferAsync(peer, operation.Token),

                Accept = (from, to) => activeSession.SendTradeAcceptAsync(from, to, operation.Token),

                Refuse = (from, to) => activeSession.SendTradeRefuseAsync(from, to, operation.Token),

                CancelOffer = (from, to) => activeSession.SendTradeCancelOfferAsync(from, to, operation.Token),

                Confirm = (from, to) => activeSession.SendTradeConfirmAsync(from, to, operation.Token),

                Cancel = (from, to) => activeSession.SendTradeCancelAsync(from, to, operation.Token),

                Cash = (from, to, amount) => activeSession.SendTradeRegisterCashAsync(from, to, amount, operation.Token),

                Chat = (from, to, text) => activeSession.SendTradeChatAsync(from, to, text, operation.Token),

                AddItem = (from, to, item) => activeSession.SendTradeRegisterItemAsync(from, to, item, operation.Token),

                RemoveItem = (from, to, item) => activeSession.SendTradeUnregisterItemAsync(from, to, item, operation.Token)

            });

            gameplayUi.Error += gameplayUi.ShowSystemChat;

            NetworkEventReceived += HandleGameplayEvent;

            if (rosterPreview) rosterPreview.SetGameplayPortrait(gameplayUi.Hud.Portrait);

            RefreshGameplayEquipmentAppearance();

            ApplyWorldInputGate();

        }



        void SyncWorldNano(GameplayUiState state)

        {

            if (!networkWorld || !state.IsActive) return;

            if (!networkWorld.LocalNano || worldTransition && (LoadingPhase != FrontendLoadingPhase.Scene ||
                LoadingStage is not (FrontendLoadingStage.FutureArea or FrontendLoadingStage.PastArea))) return;

            ApplyWorldNano(state);
        }

        void ApplyWorldNano(GameplayUiState state)
        {
            int slot = state.ActiveNanoSlot;

            networkWorld.LocalNano.SetWeapon(state.Equipment[0].ItemId);

            int id = !state.VehicleMounted && !networkWorld.Riding && !networkWorld.Ziplining && slot >= 0 && slot < state.NanoSlots.Count
                ? state.NanoSlots[slot] : 0;
            int stamina = -1;
            int statusId = id > 0 ? id : networkWorld.LocalNano.NanoId;
            if (statusId > 0)
            {
                for (int i = 0; i < state.Nanos.Count; i++)
                {
                    if (state.Nanos[i].Id != statusId) continue;
                    stamina = state.Nanos[i].Stamina;
                    break;
                }
            }
            networkWorld.LocalNano.SetNano(id, stamina, slot < 0 && stamina == 0, state.NanoStyle(id));

        }



        void TickGameplayUi()

        {

            if (gameplayUi == null || !networkWorld) return;

            TickBuffEffects();

            PresentMissionDialogues();

            gameplayUi.SetLanguage(language);

            for (int slot = 0; slot < nanoActions.Length; slot++)
                gameplayUi.ShowNanoCooldown(slot, networkWorld.Nanos.Remaining(slot));
            gameplayUi.Tick(Time.deltaTime, preferences.Committed, worldMenu != null || settings?.Visible == true || busy || gameplayState.Snapshot.Hp == 0);

            if (networkWorld && !networkWorld.DetachedCameraActive && !worldTransition && !busy && !networkWorld.Commands.Sending && Application.isFocused &&

                !gameplayUi.InputBlocked && !gameplayUi.WindowChangedThisFrame && !gameplayUi.VehicleBusy &&

                (GameplayInput.Pressed(GameplayAction.Fire1) ||

                    GameplayInput.PressedOnGamepad(GameplayAction.Jump)) &&

                !networkWorld.UsingLauncher && (networkWorld.TryStartZipline() || networkWorld.TryStartLauncher()))

                CancelProjectileInput();

            if (gameplayState.Snapshot.Hp == 0)

            {

                if (revivePrompt == null)

                {

                    gameplayUi.CloseWindow();
                    gameplayUi.CheckFirstUse(29);

                    revivePrompt = new GameplayResurrection(UiLayers.For(Root).Host(UiLayer.Dialog),
                        language, networkWorld.Revival, ShowError, PlayUiSound);
                    ApplyWorldInputGate();

                }

            }

            else if (revivePrompt != null) { revivePrompt.Dispose(); revivePrompt = null; ApplyWorldInputGate(); }

            // Consume a gamepad interaction before the motor
            // and gamepad navigation can use the same press.
            if (GameplayInput.PressedOnGamepad(GameplayAction.Jump) &&
                !WorldActionsBlocked() && networkWorld.AimReady && !worldTransition &&
                !gameplayUi.WeaponChangePending && networkWorld.SliderId == 0 && TryInteract(networkWorld.Target()))
            {
                networkWorld.ConsumeHudInput();
                CancelProjectileInput();
            }
        }

        bool WorldActionsBlocked() =>
            !networkWorld || networkWorld.DetachedCameraActive || networkWorld.Riding || networkWorld.Ziplining || networkWorld.Sliding || networkWorld.UsingLauncher ||
            gameplayUi.InputBlocked || gameplayUi.WindowChangedThisFrame || revivePrompt != null || worldMenu != null || settings?.Visible == true ||
            busy || !Application.isFocused || gameplayState.Snapshot.Hp <= 0;

        async Task SendFullUiSwitch(WorldEntry entry)
        {
            var operation = worldLifetime;
            entry.FullUiPending = true;
            try
            {
                await Session.ToggleFullUiAsync(operation.Token);
            }
            catch (OperationCanceledException) { entry.FullUiPending = false; }
            catch (Exception failure)
            {
                entry.FullUiPending = false;
                if (CurrentWorldOperation(operation)) ShowError(failure.Message);
            }
        }

        void PresentGameplayFrame()
        {
            if (gameplayUi == null || !networkWorld) return;
            revivePrompt?.Refresh(worldMenu != null || settings?.Visible == true || busy);
            ObserveNanoUi();
            // 0104 has a toggle, not a setter. Coalesce window changes until the shard confirms the last one.
            if (!worldTransition && worldLifetime != null && !worldLifetime.IsCancellationRequested &&
                Session.IsWorldLoaded && Session.World is { FullUiPending: false } entry &&
                entry.FullUi != (networkWorld.FullUiRequested && networkWorld.CanUseComputer))
                _ = SendFullUiSwitch(entry);
            // Turning in place does not send a movement event. Free look rotates only the camera.
            if (networkWorld.Player)
            {
                // Skyway follows server waypoints without sending player movement packets.
                if (networkWorld.Riding && gameplayState.Snapshot.IsActive)
                    gameplayState.SetLocalPosition(networkWorld.Player.position);
                gameplayUi.SetMapHeading(networkWorld.Player.eulerAngles.y);
            }
            gameplayUi.PresentMap(networkWorld.View ? networkWorld.View.transform.eulerAngles.y : 0);
            gameplayUi.ShowLauncher(networkWorld.AimingLauncher, networkWorld.LauncherGauge);

            bool worldBlocked = networkWorld.DetachedCameraActive || !networkWorld.LocalReady || networkWorld.Riding || networkWorld.Ziplining ||
                networkWorld.Sliding || networkWorld.UsingLauncher || worldTransition || worldMenu != null || settings?.Visible == true || busy;
            bool hudBlocked = worldBlocked || gameplayUi.WorldHudBlocked || !Application.isFocused;
            bool targetBlocked = hudBlocked || !networkWorld.AimReady;

            Vector3? contact = null;
            WeaponSelection selection = default;
            var aimTarget = targetBlocked ? null : networkWorld.Target(out contact, out selection);
            var nanoTarget = networkWorld.Nanos.CanTarget(aimTarget, worldTransition) ? aimTarget : null;

            gameplayUi.UpdateTarget(aimTarget, networkWorld.Player, networkWorld.View, hudBlocked,
                !hudBlocked && (networkWorld.HasZiplineTarget || networkWorld.HasLauncherTarget), nanoTarget, selection);

            var shinies = networkWorld.Shinies;
            gameplayUi.UpdateWorldAnnotations(networkWorld, worldBlocked, shinies ? shinies.Interests : Array.Empty<ShinyInterest>());

            if (!hudBlocked) gameplayUi.TickAmbientBarks(networkWorld);

            if (WorldActionsBlocked() || networkWorld.HudConsumedInput)
            {
                CancelProjectileInput();
                return;
            }

            bool projectileBlocked = targetBlocked || gameplayUi.WeaponChangePending || networkWorld.SliderId != 0;
            if (projectileBlocked) CancelProjectileInput();
            else if (GameplayInput.Pressed(GameplayAction.CameraFocus))
                networkWorld.ToggleCameraFocus(aimTarget);

            bool mounted = gameplayState.Snapshot.VehicleMounted;
            if ((mounted ? GameplayInput.VehicleActionPressed(GameplayAction.VehicleToggle) :
                GameplayInput.Pressed(GameplayAction.VehicleToggle)) && !networkWorld.Commands.Sending)

            {

                CancelProjectileInput();

                _ = gameplayUi.ToggleVehicle();

                return;

            }

            if (gameplayUi.VehicleBusy) { CancelProjectileInput(); return; }

            // The GM attack packet requires deliberate input, even on a developer shard.
            bool playerInteraction = !projectileBlocked && aimTarget && aimTarget.Entity.Kind == WorldEntityKind.Player &&
                !(networkWorld.Weapons.CanAttackPlayers && Keyboard.current?.ctrlKey.isPressed == true);
            if (playerInteraction)
            {
                CancelProjectileInput();
                if (mounted ? GameplayInput.VehicleActionPressed(GameplayAction.Fire1) : GameplayInput.Pressed(GameplayAction.Fire1))
                {
                    if (networkWorld.InInteractionRange(aimTarget.Entity)) gameplayUi.OpenPlayer(aimTarget.Entity);
                    else gameplayUi.ShowSystemChat(ChatLine.Localized("ui.hud.chat.player_distance"));
                    return;
                }
                projectileBlocked = true;
            }

            if (mounted)
            {
                CancelProjectileInput();
                if (!networkWorld.Commands.Sending && GameplayInput.VehicleActionPressed(GameplayAction.Fire1))
                    _ = gameplayUi.ToggleVehicle();
                return;
            }

            if (networkWorld.Commands.Sending)

            {

                if (!projectileBlocked) TickProjectileInput(aimTarget);

                return;

            }

            for (int slot = 0; slot < nanoActions.Length; slot++)
            {
                if (!GameplayInput.NanoPressed(nanoActions[slot], nanoSummonGuard, gameplayState.Snapshot.ActiveNanoSlot == slot)) continue;
                CancelProjectileInput();
                _ = networkWorld.Nanos.ToggleAsync(slot);
                return;
            }

            if (GameplayInput.Pressed(GameplayAction.WeaponChange) && networkWorld.LocalReady && !worldTransition)

            {

                CancelProjectileInput();

                ChangeEquippedWeapon();

            }

            else if (GameplayInput.Pressed(GameplayAction.NanoCharge))

            {

                CancelProjectileInput();

                _ = networkWorld.Nanos.ChargeAsync();

            }

            else if (GameplayInput.Pressed(GameplayAction.Fire2))

            {

                CancelProjectileInput();

                _ = networkWorld.Nanos.UseSkillAsync(worldTransition);

            }

            else if (!projectileBlocked && aimTarget && !aimTarget.Hostile && aimTarget.Entity.Kind == WorldEntityKind.Npc)
            {
                CancelProjectileInput();
                if (GameplayInput.Pressed(GameplayAction.Fire1)) TryTalkToNpc(aimTarget);
            }
            else if (!projectileBlocked && !TickProjectileInput(aimTarget) && GameplayInput.Held(GameplayAction.Fire1))
                networkWorld.Weapons.TryFireWeapon(aimTarget, selection, worldTransition, contact: contact);
        }

        bool TryInteract(NetworkEntityView target)
        {
            if (!target) return false;
            if (target.Entity.Kind == WorldEntityKind.Player)
                return networkWorld.InInteractionRange(target.Entity) && gameplayUi.OpenPlayer(target.Entity);
            if (!networkWorld.CanTalkToNpc(target)) return false;
            // A also jumps. Consume repeated presses while the shard confirms the toggle.
            if (gameplayUi.VehicleBusy) return true;
            if (!gameplayState.Snapshot.VehicleMounted) return TryTalkToNpc(target);
            if (networkWorld.Commands.Sending) return true;

            var operation = worldLifetime;
            var world = networkWorld;
            var ui = gameplayUi;
            int map = world.MapNumber;
            int npcId = target.Entity.Id;
            _ = ui.ToggleVehicle(() =>
            {
                if (!CurrentWorldOperation(operation) || gameplayUi != ui || networkWorld != world ||
                    WorldActionsBlocked() || worldTransition || !world.AimReady || world.MapNumber != map ||
                    world.PersonalVehicleMounted || world.SliderId != 0 || ui.WeaponChangePending ||
                    !target || target.Entity.Id != npcId || world.Target() != target) return;
                TryTalkToNpc(target);
            });
            return true;
        }

        internal bool TryTalkToNpc(NetworkEntityView target)
        {
            if (!networkWorld.CanTalkToNpc(target)) return false;
            var npc = target.Entity;

            if (target.Definition.Category == 17) return gameplayUi.OpenNpcTravel(npc, target.Definition);
            bool technicalOnly = gameplayUi.CanSubmitMission && networkWorld.Missions.ActivateTechnicalMissions(npc);
            if (gameplayUi.OpenNpcTravel(npc, target.Definition) || technicalOnly) return true;

            if (target.Definition.IsVendor || target.Definition.IsBank) return false;
            gameplayUi.OpenNpcConversation(npc);

            return true;

        }



        void StopGameplayUi()

        {

            UnbindMissionUi();
            gameplayUi?.Hud.SetRocketAim(false);

            StopBuffEffects();

            revivePrompt?.Dispose(); revivePrompt = null;
            nanoSummonGuard = default;

            NetworkEventReceived -= HandleGameplayEvent;

            if (rosterPreview)
            {
                rosterPreview.SetGameplayPortrait(null);
                rosterPreview.SetGameplayAvatar(null);
            }

            if (gameplayUi != null)

            {

                if (networkWorld) networkWorld.ConversationNpcId = null;
                gameplayUi.InputGateChanged -= ApplyWorldInputGate;
                gameplayUi.Error -= gameplayUi.ShowSystemChat;

                gameplayUi.Dispose(); gameplayUi = null;

            }

            if (gameplayState != null)
            {
                gameplayState.ContentChanged -= SyncWorldNano;
                gameplayState = null;
            }

        }



        internal static bool PlayNanoPotionFor(uint packetType, int before, int after) =>
            packetType == ProtocolGameplay.ChargeNano && after < before ||
            packetType == ProtocolServices.BatteryBought && after > before;

        void HandleGameplayEvent(NetworkEvent value)

        {

            if (gameplayState == null || !networkWorld || !value.IsShard || value.Kind != NetworkEventKind.Packet) return;

            try
            {
                if (networkWorld.Replicas) networkWorld.Replicas.Receive(value.Frame);

                var before = gameplayState.Snapshot;
                gameplayUi?.ReceiveChatGameplay(value.Frame);

                networkWorld.ApplyGameplayFrame(value.Frame);
                if (gameplayUi == null || !networkWorld) return; // A relocation may have retired this world.
                var after = gameplayState.Snapshot;

                // A tick, drain, failed request or repeated post-state is not a potion use.
                if (value.Frame.PacketType == ProtocolGameplay.ChargeNano && after.NanoBattery < before.NanoBattery)
                    gameplayUi?.NanoPotionConsumed();
                if (PlayNanoPotionFor(value.Frame.PacketType, before.NanoBattery, after.NanoBattery))
                    PlayUiSound("nano_potion");

                // Include revives in place and preserve the living player's Warp Away cue.
                if (before.PlayerId == after.PlayerId && after.Hp > 0 &&
                    (before.Hp <= 0 || value.Frame.PacketType == ProtocolGameplay.RegenSuccess))
                    PlayUiSound("resurrectm_warp");

                if (value.Frame.PacketType == ProtocolGameplay.Reward && after.FusionMatter > before.FusionMatter && networkWorld.Replicas)
                    networkWorld.Replicas.ReceiveFusionMatter(ProtocolGameplay.I(value.Frame.Payload, 28));

                if (value.Frame.PacketType == ProtocolGameplay.NanoCreate)

                {

                    int nano = Protocol0104.Read16(value.Frame.Payload,20);

                    if (!before.Nanos.Any(n => n.Id == nano && n.IsOwned) && !gameplayUi.IsChatGrowthNano(nano))
                        gameplayUi.ShowNanoAcquisition(nano);

                }

                if (after.Level > before.Level && before.IsActive) gameplayUi.QueueGuideMessage(after.Guide, true);

                if (networkWorld && before.PlayerId == after.PlayerId && before.Hp > 0)
                {
                    // Status.BuffTimeTick plays both cues even when a Nano absorbs the damage.
                    if (ProtocolBuff.IsInfectionTick(value.Frame, after.PlayerId))
                    {
                        gameplayUi.CheckFirstUse(57);
                        networkWorld.PlayPlayerDamageReaction(AvatarDamage.Infection);
                        PlayUiSound("sfx_poisondamage");
                    }
                    else if (after.Hp < before.Hp)
                    {
                        bool critical = ProtocolGameplay.TryCombat(value.Frame, out var attack) &&
                            attack.Hits.Any(hit => hit.Kind == WorldEntityKind.Player && hit.Id == after.PlayerId && hit.Critical);
                        networkWorld.PlayPlayerDamageReaction(critical ? AvatarDamage.Critical : AvatarDamage.Hit);
                    }
                }

                if (value.Frame.PacketType == ProtocolGameplay.NanoActiveSuccess && Protocol0104.Read32(value.Frame.Payload, 4) != 0)

                {

                    var state = gameplayState.Snapshot;

                    if (state.ActiveNanoSlot >= 0 && state.ActiveNanoSlot < state.NanoSlots.Count)

                    {

                        int id = state.NanoSlots[state.ActiveNanoSlot];

                        var nano = state.Nanos.FirstOrDefault(n => n.Id == id);

                        if (networkWorld && networkWorld.LocalNano) networkWorld.LocalNano.ShowSkill(id, nano.SkillId);

                    }

                }

                gameplayUi.ReceiveNpcSpeech(value.Frame);

                gameplayUi.ReceiveCombat(value.Frame);

                gameplayUi.ReceiveServices(value.Frame);

                gameplayUi.ReceiveSocial(value.Frame);

                if (settings?.Visible == true && value.Frame.PacketType is ProtocolSocial.List or ProtocolSocial.Removed or ProtocolSocial.Blocked)

                    RefreshBlockedPlayers();

                gameplayUi.ReceiveBarber(value.Frame);

                gameplayUi.ReceiveTravel(value.Frame);

                gameplayUi.ReceiveRace(value.Frame);

                gameplayUi.ReceiveNanoStation(value.Frame);

                HandleTravelFrame(value.Frame);

                if (gameplayUi == null) return;

                gameplayUi.ReceiveChat(value.Frame); gameplayUi.ReceiveTrade(value.Frame);

                if (value.Frame.PacketType == ProtocolChat.EmoteReply || value.Frame.PacketType == ProtocolChat.MenuSuccess || value.Frame.PacketType == ProtocolChat.Success)

                {

                    bool standalone = value.Frame.PacketType == ProtocolChat.EmoteReply;

                    Protocol0104.RequireSize(value.Frame.Payload, standalone ? 8 : 264);

                    int code = Protocol0104.Read32(value.Frame.Payload, standalone ? 4 : 260);

                    int local = gameplayState.Snapshot.PlayerId;

                    if (code > 0 && networkWorld)
                    {
                        var owner = networkWorld;
                        var client = Session;
                        var token = worldLifetime.Token;
                        var commands = networkWorld.Commands;
                        owner.PlayAvatarEmote(Protocol0104.Read32(value.Frame.Payload, 0), local, code,
                            next => _ = commands.SendAsync(() => owner.SendAvatarEmoteAsync(next, true,
                                repeat => client.SendAvatarEmoteAsync(local, repeat, token))), standalone);
                    }

                }

                if (value.Frame.PacketType == ProtocolGameplay.RegenSuccess)

                {

                    var state = gameplayState.Snapshot;

                    var p = value.Frame.Payload;

                    ApplyServerRelocation(state.MapNumber, ProtocolGameplay.I(p, 8), ProtocolGameplay.I(p, 12), ProtocolGameplay.I(p, 16));

                    revivePrompt?.Dispose(); revivePrompt = null;

                    ApplyWorldInputGate();

                }

                RefreshGameplayEquipmentAppearance();

            }

            catch (ProtocolException error) { ShowError(error.Message); }

        }



        void ApplyServerRelocation(int map, int x, int y, int z)

        {

            if (!networkWorld) return;

            if (map != networkWorld.MapNumber)

            {

                if (networkWorld.LocalNano) networkWorld.LocalNano.Clear();

                if (networkWorld.Replicas) networkWorld.Replicas.Session.Clear();

                networkWorld.RelocateMap(map, x, y, z);

                if (gameplayState != null) SyncWorldNano(gameplayState.Snapshot);

            }

            networkWorld.SetServerPosition(x, y, z);

            lastMovementPosition = movementPosition = networkWorld.Player.position;

            lastMovementAt = Time.unscaledTime; movementPending = lastMovementWasMoving = false;

            gameplayState?.SetLocalPosition(lastMovementPosition);

        }

    }

}

