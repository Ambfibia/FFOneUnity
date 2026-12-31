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

        static readonly GameplayAction[] NanoActions = { GameplayAction.Nano1, GameplayAction.Nano2, GameplayAction.Nano3 };
        NanoSummonGuard nanoSummonGuard;

        void ObserveNanoUi()
        {
            bool open = gameplayUi.InputBlocked || revivePrompt != null || worldMenu != null || settings?.Visible == true ||
                modal != null || networkWorld && (networkWorld.AimingLauncher || networkWorld.DetachedCameraActive);
            nanoSummonGuard.Observe(open, Time.unscaledTimeAsDouble);
        }

        GameplayUiSession gameplayState;

        GameplayUiController gameplayUi;

        bool gameplayCommandSending;

        GameplayResurrection revivePrompt;

        readonly NanoCooldowns nanoCooldowns = new();

        readonly Queue<NetworkEvent> deferredGameplayEvents = new();

        readonly HashSet<int> pendingMissionFollowUps = new();



        bool DeferGameplayEvent(NetworkEvent value)

        {

            if (!networkWorld || gameplayUi != null || worldLifetime == null || !value.IsShard || value.Kind != NetworkEventKind.Packet) return false;

            // LOADING_COMPLETE is acknowledged before the buddy list is sent. Asset loading

            // may still yield on the main thread before StartGameplayUi subscribes.

            if (deferredGameplayEvents.Count >= 4096)

            {

                DisposeWorldFlow(); Session?.Dispose(); Session = new FusionClient();

                SetWorldPresentation(false); ShowLogin(); SetBusy(false);

                ShowError("Excessive gameplay startup event backlog."); return true;

            }

            deferredGameplayEvents.Enqueue(value); return true;

        }



        void StartGameplayUi(WorldEntry entry, CharacterInfo character)

        {

            StopGameplayUi();

            gameplayState = new GameplayUiSession();

            var operation = worldLifetime;

            var activeSession = Session;

            gameplayState.FollowUpTask += (task, completed) => _ = StartFollowUpMission(task, completed, activeSession, operation);

            ConfigureMissionProgression();

            gameplayState.ContentChanged += SyncWorldNano;

            gameplayState.SetWorld(entry, character);

            ConfigureCombat(entry);

            StartBuffEffects(entry);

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

            networkWorld.CanInteractWithMissionMarker = type => gameplayState != null &&
                GameplayUiController.CanInteractWithMissionMarker(type, WorldMissionCatalog.Load(), gameplayState.Snapshot);
            networkWorld.TrackedTalkNpc = () => gameplayUi?.TrackedTask?.TalkNpc ?? 0;

            gameplayUi.ConfigureAppearancePreview(character, preview, () => {
                SaveCharacterVoice(character.Uid, character.Voice);

                preview?.RefreshGameplayAppearance(character);

                if (networkWorld && !networkWorld.RefreshAppearance(character, out var failure)) ShowError(failure);

            });

            if (preview) gameplayUi.InventoryAvatarChanged += preview.SetGameplayAvatar;

            if (preview) gameplayUi.InventoryRotationRequested += preview.Rotate;

            gameplayUi.ConfigureMissions(

                (task, npc) => StartNpcMission(task, npc, activeSession, operation),

                (task, npc) => activeSession.CompleteTaskAsync(task, npc, cancellationToken: operation.Token),

                task => activeSession.StopTaskAsync(task, operation.Token),

                mission => activeSession.TrackMissionAsync(mission, operation.Token));

            gameplayUi.ConfigureServices(activeSession, operation.Token);

            gameplayUi.ResolveServiceNpc = id => networkWorld && networkWorld.Replicas ?

                networkWorld.Replicas.FindNpc(id) : null;

            gameplayUi.ConfigureTravel(activeSession, operation.Token, entry);

            gameplayUi.SyncWarpPosition = SyncNpcWarpPositionAsync;

            gameplayUi.RetainWarpActors = networkWorld.Replicas.RetainWarpActors;

            gameplayUi.ConfigureRankProvider(profiles.Current?.Endpoint.Host);

            gameplayUi.ConfigureVehicle(activeSession.SetVehicleAsync, operation.Token, () => networkWorld && networkWorld.IsReady && !worldTransition && !networkWorld.Riding && networkWorld.SliderId == 0);

            gameplayUi.ConfigureSocial(activeSession, operation.Token,

                () => networkWorld?.Replicas?.Session.Entities ?? Array.Empty<WorldEntity>(), entry.BootstrapPackets);

            gameplayUi.SetChatSender(text => activeSession.SendFreeChatAsync(text, operation.Token));

            gameplayUi.ConfigureChatCommands(entry.UserLevel, networkWorld);
            try { gameplayUi.LoadTranslations(); }
            catch (Exception error) { Debug.LogWarning("ToSer: " + error.Message); }

            gameplayUi.RequestMenuChat = (text, emote) => activeSession.SendMenuChatAsync(text, emote, operation.Token);

            gameplayUi.RequestEmote = emote => networkWorld.SendAvatarEmoteAsync(emote, false,
                code => activeSession.SendAvatarEmoteAsync(entry.PlayerId, code, operation.Token));

            gameplayUi.SetItemMover((from, fromSlot, to, toSlot) => activeSession.SendItemMoveAsync(from, fromSlot, to, toSlot, operation.Token));

            gameplayUi.DeleteItem = slot => activeSession.DeleteInventoryItemAsync(slot, operation.Token);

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

            rosterPreview?.SetGameplayPortrait(gameplayUi.Hud.Portrait);

            RefreshGameplayEquipmentAppearance();

            ApplyWorldInputGate();

        }



        void SyncWorldNano(GameplayUiState state)

        {

            if (!networkWorld || !state.IsActive) return;

            networkWorld.SetPlayerDead(state.Hp <= 0);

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
            networkWorld.LocalNano.SetNano(id, stamina, slot < 0 && stamina == 0);

        }



        void TickGameplayUi()

        {

            if (gameplayUi == null) return;

            TickCombatMode();
            TickBuffEffects();

            TickMissionProgression();

            gameplayUi.SetLanguage(language);

            UpdateNanoCooldowns();
            gameplayUi.Tick(Time.deltaTime, preferences.Committed, worldMenu != null || settings?.Visible == true || busy || gameplayState.Snapshot.Hp == 0);

            if (networkWorld && !networkWorld.DetachedCameraActive && !worldTransition && !busy && !gameplayCommandSending && Application.isFocused &&

                !gameplayUi.InputBlocked && !gameplayUi.VehicleBusy &&

                (GameplayInput.Pressed(GameplayAction.Fire1) ||

                    GameplayInput.Pressed(GameplayAction.Jump) && Gamepad.current?.buttonSouth.wasPressedThisFrame == true) &&

                !networkWorld.UsingLauncher && (networkWorld.TryStartZipline() || networkWorld.TryStartLauncher()))

                CancelProjectileInput();

            if (gameplayState.Snapshot.Hp == 0)

            {

                if (revivePrompt == null)

                {

                    gameplayUi.CloseWindow();
                    gameplayUi.CheckFirstUse(29);

                    revivePrompt = new GameplayResurrection(UiLayers.For(Root).Host(UiLayer.Dialog), language, (type, slot) => type switch {

                        3 => Session.RevivePhoenixAsync(false, worldLifetime.Token),

                        6 => Session.ReviveWithItemAsync(slot, worldLifetime.Token),

                        _ => Session.ReviveAsync(worldLifetime.Token)

                    }, ShowError, PlayUiSound);

                    ApplyWorldInputGate();

                }

                revivePrompt.Tick(gameplayState.Snapshot, networkWorld && networkWorld.IsReady, worldMenu != null || settings?.Visible == true || busy, Time.unscaledDeltaTime);

            }

            else if (revivePrompt != null) { revivePrompt.Dispose(); revivePrompt = null; ApplyWorldInputGate(); }

            // South doubles as Jump. Consume an interaction before the motor
            // and gamepad navigation can use the same press.
            if (Gamepad.current?.buttonSouth.wasPressedThisFrame == true && GameplayInput.Pressed(GameplayAction.Jump) &&
                !WorldActionsBlocked() && networkWorld.IsReady && !worldTransition &&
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
            if (gameplayUi == null) return;
            ObserveNanoUi();
            // 0104 has a toggle, not a setter. Coalesce window changes until the shard confirms the last one.
            if (networkWorld && !worldTransition && worldLifetime != null && !worldLifetime.IsCancellationRequested &&
                Session.IsWorldLoaded && Session.World is { FullUiPending: false } entry &&
                entry.FullUi != (networkWorld.FullUiRequested && networkWorld.CanUseComputer))
                _ = SendFullUiSwitch(entry);
            // Turning in place does not send a movement event. Free look rotates only the camera.
            if (networkWorld && networkWorld.Player)
            {
                // Skyway follows server waypoints without sending player movement packets.
                if (networkWorld.Riding && gameplayState.Snapshot.IsActive)
                    gameplayState.SetLocalPosition(networkWorld.Player.position);
                gameplayUi.SetMapHeading(networkWorld.Player.eulerAngles.y);
            }
            gameplayUi.PresentMap(networkWorld && networkWorld.View ? networkWorld.View.transform.eulerAngles.y : 0);
            gameplayUi.ShowLauncher(networkWorld && networkWorld.AimingLauncher, networkWorld ? networkWorld.LauncherGauge : 0);

            bool worldBlocked = !networkWorld || networkWorld.DetachedCameraActive || !networkWorld.IsReady || networkWorld.Riding || networkWorld.Ziplining ||
                networkWorld.Sliding || networkWorld.UsingLauncher || worldTransition || worldMenu != null || settings?.Visible == true || busy;
            bool targetBlocked = worldBlocked || gameplayUi.WorldHudBlocked || !Application.isFocused;

            Vector3? contact = null;
            WeaponSelection selection = default;
            var aimTarget = targetBlocked ? null : networkWorld.Target(out contact, out selection);
            var nanoTarget = aimTarget && TryGetReadyNanoSkill(out _, out _, out var power) &&
                CanTargetEnemy(power, aimTarget, networkWorld.Player.position, networkWorld.NanoDirection(aimTarget)) ? aimTarget : null;

            gameplayUi.UpdateTarget(aimTarget, networkWorld?.Player, networkWorld?.View, targetBlocked,
                !targetBlocked && (networkWorld.HasZiplineTarget || networkWorld.HasLauncherTarget), nanoTarget, selection);

            gameplayUi.UpdateWorldAnnotations(networkWorld, worldBlocked, detectorShinies.Values);

            if (!targetBlocked) gameplayUi.TickAmbientBarks(networkWorld);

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
                GameplayInput.Pressed(GameplayAction.VehicleToggle)) && !gameplayCommandSending)

            {

                CancelProjectileInput();

                _ = gameplayUi.ToggleVehicle();

                return;

            }

            if (gameplayUi.VehicleBusy) { CancelProjectileInput(); return; }

            // The GM attack packet requires deliberate input, even on a developer shard.
            bool playerInteraction = !projectileBlocked && aimTarget && aimTarget.Entity.Kind == WorldEntityKind.Player &&
                !(characterAttackPermission && Keyboard.current?.ctrlKey.isPressed == true);
            if (playerInteraction)
            {
                CancelProjectileInput();
                if (mounted ? GameplayInput.VehicleActionPressed(GameplayAction.Fire1) : GameplayInput.Pressed(GameplayAction.Fire1))
                {
                    if (InInteractionRange(aimTarget.Entity)) gameplayUi.OpenPlayer(aimTarget.Entity);
                    else gameplayUi.ShowSystemChat(ChatLine.Localized("ui.hud.chat.player_distance"));
                    return;
                }
                projectileBlocked = true;
            }

            if (mounted)
            {
                CancelProjectileInput();
                if (!gameplayCommandSending && GameplayInput.VehicleActionPressed(GameplayAction.Fire1))
                    _ = gameplayUi.ToggleVehicle();
                return;
            }

            if (gameplayCommandSending)

            {

                if (!projectileBlocked) TickProjectileInput(aimTarget);

                return;

            }

            for (int slot = 0; slot < 3; slot++)

                if (GameplayInput.NanoPressed(NanoActions[slot], nanoSummonGuard, gameplayState.Snapshot.ActiveNanoSlot == slot))

                {

                    CancelProjectileInput();

                    var snapshot = gameplayState.Snapshot;

                    int requested = snapshot.ActiveNanoSlot == slot ? -1 : slot;

                    if (requested >= 0)

                    {

                        if (slot >= snapshot.NanoSlots.Count) return;

                        var nano = snapshot.Nanos.FirstOrDefault(candidate => candidate.Id == snapshot.NanoSlots[slot]);

                        int maximumStamina = GameplayUiCatalog.Load().Nano(nano.Id)?.NanoMaxStamina ?? 0;

                        if (!nano.IsOwned || nano.SkillId <= 0 || maximumStamina <= 0 || nano.Stamina * 5 <= maximumStamina) return;

                    }

                    _ = SendGameplayCommand(() => Session.ActivateNanoAsync(requested, worldLifetime.Token));

                    return;

                }

            if (GameplayInput.Pressed(GameplayAction.WeaponChange) && networkWorld.IsReady && !worldTransition)

            {

                CancelProjectileInput();

                ChangeEquippedWeapon();

            }

            else if (GameplayInput.Pressed(GameplayAction.NanoCharge))

            {

                CancelProjectileInput();

                _ = SendGameplayCommand(() => Session.ChargeNanoAsync(worldLifetime.Token));

            }

            else if (GameplayInput.Pressed(GameplayAction.Fire2))

            {

                CancelProjectileInput();

                UseActiveNanoSkill();

            }

            else if (!projectileBlocked && aimTarget && !aimTarget.Hostile && aimTarget.Entity.Kind == WorldEntityKind.Npc)
            {
                CancelProjectileInput();
                if (GameplayInput.Pressed(GameplayAction.Fire1)) TryTalkToNpc(aimTarget);
            }
            else if (!projectileBlocked && !TickProjectileInput(aimTarget) && GameplayInput.Held(GameplayAction.Fire1))
                TryFireWeapon(aimTarget, selection, contact: contact);
        }

        bool TryInteract(NetworkEntityView target)
        {
            if (!target) return false;
            if (target.Entity.Kind == WorldEntityKind.Player)
                return InInteractionRange(target.Entity) && gameplayUi.OpenPlayer(target.Entity);
            if (!CanTalkToNpc(target)) return false;
            // A also jumps. Consume repeated presses while the shard confirms the toggle.
            if (gameplayUi.VehicleBusy) return true;
            if (!gameplayState.Snapshot.VehicleMounted) return TryTalkToNpc(target);
            if (gameplayCommandSending) return true;

            var operation = worldLifetime;
            var world = networkWorld;
            var ui = gameplayUi;
            int map = world.MapNumber;
            int npcId = target.Entity.Id;
            _ = ui.ToggleVehicle(() =>
            {
                if (!CurrentWorldOperation(operation) || gameplayUi != ui || networkWorld != world ||
                    WorldActionsBlocked() || worldTransition || !world.IsReady || world.MapNumber != map ||
                    world.PersonalVehicleMounted || world.SliderId != 0 || ui.WeaponChangePending ||
                    !target || target.Entity.Id != npcId || world.Target() != target) return;
                TryTalkToNpc(target);
            });
            return true;
        }

        bool InInteractionRange(WorldEntity target)
        {
            // The shard truncates RANGE_INTERACT to centimetres before comparing with 800.
            var player = WorldCoordinates.ToServer(networkWorld.Player.position);
            double x = (double)player.x - target.X, y = (double)player.y - target.Y, z = (double)player.z - target.Z;
            return x*x + y*y + z*z < 801d*801d;
        }

        bool CanTalkToNpc(NetworkEntityView target) =>
            target && target.Entity.Kind == WorldEntityKind.Npc && target.Definition?.Team == 1 &&
            target.Entity.Hp > 0 && !target.Entity.Hidden && target.CanInteract && InInteractionRange(target.Entity);

        internal bool TryTalkToNpc(NetworkEntityView target)
        {
            if (!CanTalkToNpc(target)) return false;
            var npc = target.Entity;

            if (target.Definition.Category == 17) return gameplayUi.OpenNpcTravel(npc, target.Definition);
            bool technicalOnly = gameplayUi.ActivateTechnicalMissions(npc);
            if (gameplayUi.OpenNpcTravel(npc, target.Definition) || technicalOnly) return true;

            if (target.Definition.IsVendor || target.Definition.IsBank) return false;
            gameplayUi.OpenNpcConversation(npc);

            return true;

        }



        void UpdateNanoCooldowns()
        {
            var state = gameplayState.Snapshot;
            for (int i = 0; i < 3; i++)
            {
                int id = i < state.NanoSlots.Count ? state.NanoSlots[i] : 0;
                int skill = 0;
                for (int n = 0; id > 0 && n < state.Nanos.Count; n++)
                    if (state.Nanos[n].Id == id) { skill = state.Nanos[n].SkillId; break; }
                gameplayUi.ShowNanoCooldown(i, nanoCooldowns.Remaining(id, skill, Time.unscaledTime));
            }
        }

        bool TryGetReadyNanoSkill(out int slot, out GameplayNanoState nano, out WorldSkillDefinition skill)
        {
            var state = gameplayState.Snapshot;
            slot = state.ActiveNanoSlot;
            nano = default;
            skill = null;
            if (slot < 0 || slot >= state.NanoSlots.Count || CombatUnavailable) return false;
            int id = state.NanoSlots[slot];
            for (int i = 0; i < state.Nanos.Count; i++)
            {
                if (state.Nanos[i].Id != id) continue;
                nano = state.Nanos[i];
                skill = WorldSkillCatalog.Load().Find(nano.SkillId);
                return skill != null && skill.CanActivate(nano.Stamina, state.HasBuff(21 + slot)) &&
                    nanoCooldowns.Remaining(nano.Id, skill.Id, Time.unscaledTime) <= 0;
            }
            return false;
        }

        void UseActiveNanoSkill()
        {
            if (!TryGetReadyNanoSkill(out int slot, out var nano, out var skill)) return;
            var state = gameplayState.Snapshot;

            int[] targets; int focus;

            if (skill.IsRecall) { focus = 0; targets = Array.Empty<int>(); }

            else if (skill.TargetType == 1)

            {

                if (!TrySelectNanoTargets(skill, out focus, out targets)) return;

            }

            else if (skill.TargetType == 3) { focus = 0; targets = Array.Empty<int>(); }

            else
            {
                focus = state.PlayerId;
                targets = FriendlyNanoTargets(skill, focus, networkWorld.Player.position, networkWorld.Replicas.Actors);
            }

            _ = SendGameplayCommand(() => SendNanoSkillAsync(slot, nano, skill, targets, focus));
        }

        internal async Task SendNanoSkillAsync(int slot, GameplayNanoState nano, WorldSkillDefinition skill,
            IReadOnlyList<int> targets, int focus)
        {
            var operation = worldLifetime;
            float requested = Time.unscaledTime;
            await Session.UseNanoSkillAsync(targets, focus, operation.Token);
            if (!CurrentWorldOperation(operation)) return;
            nanoCooldowns.Start(nano.Id, skill.Id, skill.Cooldown, requested);
            // cnAvatarAttack starts the local motion on send. Recall and movement
            // can complete without a NANO_SKILL_USE_SUCC packet.
            networkWorld.LocalNano?.ShowSkill(nano.Id, skill.Id);
            if (skill.MovementPower != null) networkWorld.LaunchNanoMovement(skill, slot);
        }

        internal static int[] FriendlyNanoTargets(WorldSkillDefinition skill, int casterId,
            Vector3 origin, IEnumerable<NetworkEntityView> actors)
        {
            const int HealHp = 2, FriendlyPlayers = 2, SelfArea = 5;
            if (skill.Type != HealHp || skill.TargetType != FriendlyPlayers || skill.TargetingType != SelfArea)
                return new[] { casterId };

            // Group skills are resolved by the shard. Local heals require explicit player IDs, including the caster.
            float radiusSquared = skill.Area * skill.Area;
            return actors.Where(actor => actor && actor.Entity is { Kind: WorldEntityKind.Player, Hidden: false, Hp: > 0, Id: > 0 })
                .Where(actor => (actor.transform.position - origin).sqrMagnitude <= radiusSquared)
                .OrderBy(actor => (actor.transform.position - origin).sqrMagnitude)
                .ThenBy(actor => actor.Entity.Id)
                .Select(actor => actor.Entity.Id).Prepend(casterId).Distinct()
                .Take(Mathf.Clamp(skill.TargetCount, 1, ProtocolNanoSkill.MaxTargets)).ToArray();
        }

        bool TrySelectNanoTargets(WorldSkillDefinition skill, out int focus, out int[] targets)

        {

            const int Cone = 3, SelfArea = 5, TargetArea = 6;

            bool centeredOnCaster = skill.TargetingType == SelfArea;

            var origin = networkWorld.Player.position;

            NetworkEntityView primary = null;
            if (!centeredOnCaster)
            {
                var aim = networkWorld.Target();
                if (CanTargetEnemy(skill, aim, origin, networkWorld.NanoDirection(aim))) primary = aim;
            }

            focus = 0;

            targets = Array.Empty<int>();

            if (!centeredOnCaster && !primary) return false;

            if (primary) focus = primary.Entity.Id;

            if (skill.TargetingType != Cone && skill.TargetingType != SelfArea && skill.TargetingType != TargetArea)

            {

                if (primary) targets = new[] { focus };

                return targets.Length != 0;

            }



            var center = skill.TargetingType == TargetArea ? primary.transform.position : origin;

            var facing = networkWorld.NanoDirection(primary);
            var enemies = networkWorld.Replicas.Actors
                .Where(actor => ValidEnemy(actor) && actor != primary)
                .Select(actor => (actor, distance: NanoTargetDistanceSquared(skill, actor, center, facing)))
                .Where(hit => hit.distance < float.PositiveInfinity)
                .OrderBy(hit => hit.distance)
                .Select(hit => hit.actor);

            if (primary) enemies = enemies.Prepend(primary);

            targets = enemies.Take(Mathf.Min(ProtocolNanoSkill.MaxTargets, skill.TargetCount)).Select(actor => actor.Entity.Id).ToArray();

            return targets.Length != 0;



        }

        internal static bool CanTargetEnemy(WorldSkillDefinition skill, NetworkEntityView actor, Vector3 origin, Vector3 facing = default) =>
            skill is { Passive: false, TargetType: 1, TargetingType: 1 or 3 or 5 or 6 } &&
            ValidEnemy(actor) && (skill.TargetingType is 3 or 5
                ? NanoTargetDistanceSquared(skill, actor, origin, facing) < float.PositiveInfinity
                : Vector3.Distance(origin, actor.transform.position) < skill.Range + TargetExtent(actor));

        static bool ValidEnemy(NetworkEntityView actor) => actor && actor.Hostile && actor.Entity is { Hidden: false, Hp: > 0 };

        static float TargetExtent(NetworkEntityView actor) =>
            Mathf.Max(actor.Definition?.Radius ?? 0, (actor.Definition?.Height ?? 0) * .5f);

        // NpcContainer sorts by the same 3D distance used to test the target bounds.
        static float NanoTargetDistanceSquared(WorldSkillDefinition skill, NetworkEntityView actor,
            Vector3 center, Vector3 facing)
        {
            float height = actor.Definition?.Height ?? 0;
            Vector3 delta = actor.transform.position - center;
            bool cone = skill.TargetingType == 3;
            if (cone)
            {
                delta = WeaponTargetCone.NearestOffset(center, actor.transform.position, height);
                if (facing != Vector3.zero && Vector3.Angle(facing, delta) * Mathf.Deg2Rad > skill.Angle * (3.14f / 180f))
                    return float.PositiveInfinity;
            }
            else delta.y += height * .5f;
            float range = (cone ? skill.Range : skill.Area) + TargetExtent(actor);
            return delta.sqrMagnitude < range * range ? delta.sqrMagnitude : float.PositiveInfinity;
        }



        async Task SendGameplayCommand(Func<Task> action)

        {

            var operation = worldLifetime; gameplayCommandSending = true;

            try { await action(); }

            catch (OperationCanceledException) { }

            catch (Exception failure) { if (CurrentWorldOperation(operation)) ShowError(failure.Message); }

            finally { if (CurrentWorldOperation(operation)) gameplayCommandSending = false; }

        }



        async Task StartFollowUpMission(int task, WorldMissionDefinition completed, FusionClient activeSession,
            System.Threading.CancellationTokenSource operation)

        {

            if (!pendingMissionFollowUps.Add(task)) return;

            try

            {

                var definition = WorldMissionCatalog.Load().Find(task);

                if (definition == null) throw new ProtocolException("Unknown outgoing mission task: " + task);

                float escortRange = GameplayMissionProgression.FollowUpEscortRange(definition, completed);
                float deadline = Time.realtimeSinceStartup + 120;

                int escort = 0, giver = 0;

                while (CurrentWorldOperation(operation))

                {

                    operation.Token.ThrowIfCancellationRequested();

                    bool ready = activeSession.IsWorldLoaded && !worldTransition && networkWorld && networkWorld.IsReady &&

                        (definition.MapNumber == 0 || definition.MapNumber == networkWorld.MapNumber);

                    if (ready && definition.GiverNpc > 0)

                    {

                        var actor = networkWorld.Replicas?.Actors.FirstOrDefault(a => a.Entity.Kind == WorldEntityKind.Npc &&

                            a.Entity.NpcType == definition.GiverNpc && a.Entity.Hp > 0 && !a.Entity.Hidden && a.Entity.Interactable &&

                            Vector3.Distance(a.transform.position, networkWorld.Player.position) <= 8);

                        giver = actor?.Entity.Id ?? 0; ready = giver > 0;

                    }

                    if (ready && definition.EscortNpc > 0)

                    {

                        var actor = networkWorld.Replicas?.Actors.FirstOrDefault(a => a.Entity.Kind == WorldEntityKind.Npc &&

                            a.Entity.NpcType == definition.EscortNpc && a.Entity.Hp > 0 && !a.Entity.Hidden &&

                            Vector3.Distance(a.transform.position, networkWorld.Player.position) <= escortRange);

                        escort = actor?.Entity.Id ?? 0; ready = escort > 0;

                    }

                    if (ready)

                    {

                        await activeSession.StartTaskAsync(task, giver, escort, operation.Token);

                        return;

                    }

                    if (Time.realtimeSinceStartup >= deadline) throw new TimeoutException("Outgoing mission task is waiting for its map, giver or escort: " + task);

                    await Task.Yield();

                }

            }

            catch (OperationCanceledException) { }

            catch (Exception failure) { if (CurrentWorldOperation(operation)) ShowError(failure.Message); }

            finally { pendingMissionFollowUps.Remove(task); }

        }



        void StopGameplayUi()

        {

            StopCombat();

            StopBuffEffects();

            revivePrompt?.Dispose(); revivePrompt = null; gameplayCommandSending = false; nanoCooldowns.Clear(); pendingMissionFollowUps.Clear();

            NetworkEventReceived -= HandleGameplayEvent;

            rosterPreview?.SetGameplayPortrait(null);

            rosterPreview?.SetGameplayAvatar(null);

            if (gameplayUi != null)

            {

                if (networkWorld) networkWorld.ConversationNpcId = null;
                gameplayUi.InputGateChanged -= ApplyWorldInputGate;
                gameplayUi.Error -= gameplayUi.ShowSystemChat;

                gameplayUi.Dispose(); gameplayUi = null;

            }

            if (gameplayState != null) { gameplayState.ContentChanged -= SyncWorldNano; gameplayState.Clear(); gameplayState = null; }

        }



        internal static bool PlayNanoPotionFor(uint packetType, int before, int after) =>
            packetType == ProtocolGameplay.ChargeNano && after < before ||
            packetType == ProtocolServices.BatteryBought && after > before;

        void HandleGameplayEvent(NetworkEvent value)

        {

            if (gameplayUi == null || !value.IsShard || value.Kind != NetworkEventKind.Packet) return;

            try

            {

                BindCombatWorld();

                networkWorld?.Replicas?.Receive(value.Frame);

                // Validate the echoed slots before publishing the new wallet and bag.
                if (value.Frame.PacketType is ProtocolCroc.Ok or ProtocolCroc.Fail)
                {
                    gameplayUi.ReceiveTravel(value.Frame);
                    return;
                }

                var before = gameplayState.Snapshot;
                gameplayUi?.ReceiveChatGameplay(value.Frame);

                if (value.Frame.PacketType != ProtocolInventory.MoveSuccess && value.Frame.PacketType != ProtocolInventory.EquipmentChanged && value.Frame.PacketType != ProtocolInventory.DeleteSuccess)

                    gameplayState.ApplyFrame(value.Frame);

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

                if (value.Frame.PacketType == ProtocolGameplay.Reward && after.FusionMatter > before.FusionMatter)
                    networkWorld?.Replicas?.ReceiveFusionMatter(ProtocolGameplay.I(value.Frame.Payload, 28));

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

                        networkWorld?.LocalNano?.ShowSkill(id, nano.SkillId);

                    }

                }

                gameplayUi.ReceiveNpcSpeech(value.Frame);

                gameplayUi.ReceiveCombat(value.Frame);

                ApplyBuffPacket(value.Frame);

                if (ProtocolNanoSkill.TryDecode(value.Frame, out var nanoSkill))

                {

                    foreach (var effect in nanoSkill.Effects)

                        if (effect.Kind == WorldEntityKind.Player && effect.Id == gameplayState.Snapshot.PlayerId && effect.Map.HasValue)

                        {

                            TeleportTo(effect.Map.Value, effect.X, effect.Y, effect.Z);

                        }

                }

                if (gameplayUi == null) return; // Relocation can synchronously retire the previous world UI.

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

                gameplayUi.ReceiveChat(value.Frame); gameplayUi.ReceiveInventory(value.Frame); gameplayUi.ReceiveTrade(value.Frame);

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
                        owner.PlayAvatarEmote(Protocol0104.Read32(value.Frame.Payload, 0), local, code,
                            next => _ = SendGameplayCommand(() => owner.SendAvatarEmoteAsync(next, true,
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

                RefreshPersonalVehicle();
                gameplayUi.ReceiveVehicle(value.Frame);

            }

            catch (ProtocolException error) { ShowError(error.Message); }

        }



        void ApplyServerRelocation(int map, int x, int y, int z)

        {

            if (!networkWorld) return;

            if (map != networkWorld.MapNumber)

            {

                networkWorld.LocalNano?.Clear();

                networkWorld.Replicas?.Session.Clear();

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

