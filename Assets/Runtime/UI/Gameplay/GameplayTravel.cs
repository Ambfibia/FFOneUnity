using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Network;
using FFOne.World;
using FFOne.Content;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        FusionClient travelClient;
        Network.CharacterInfo travelCharacter;
        NpcWarp timeLab;
        bool timeLabPending;
        CancellationToken travelToken;
        WorldEntity travelNpc;
        WorldTravelCatalog travelCatalog;
        uint travelPending;
        float travelDeadline;
        bool travelFaulted, crocView;
        bool travelRiding;
        int warpFlags, looksSlot = -1, statsSlot = -1, selectedRecallPoint;
        long skyway0, skyway1;
        string travelStatus = "";
        public bool TravelBusy => travelPending != 0 || warpBuddyUid != 0 || travelFaulted || travelRiding || CrocBusy;
        internal bool AwaitingTransport => travelPending == ProtocolTravel.TripOk || warpBuddyUid != 0;
        internal Func<int, NetworkEntityView> ResolveServiceNpc;
        internal Func<WorldEntity, string, Task> ServiceVoice;
        internal Func<WorldEntity, CancellationToken, Task<bool>> SyncWarpPosition;
        internal Action<bool> RetainWarpActors;
        public void ConfigureTravel(FusionClient client, CancellationToken token, WorldEntry entry)
        {
            travelClient = client; travelToken = token; travelCatalog = WorldTravelCatalog.Load();
            RequestNanoSlot = (slot, id) => id == 0 ? client.UnequipNanoAsync(slot, token) : client.EquipNanoAsync(id, slot, token);
            RequestMentor = mentor => client.ChangeMentorAsync(mentor, token);
            LoadMapPreferences();
            travelCharacter = client.Characters.FirstOrDefault(c => c.Slot == client.SelectedSlot);
            timeLab = travelCharacter?.Style.Payzone == true ? null : travelCatalog.Warps.FirstOrDefault(w => w.Id == 28);
            if (entry.RawLoadData?.Length >= 2524)
            { warpFlags = Protocol0104.Read32(entry.RawLoadData, 2504); skyway0 = Protocol0104.Read64(entry.RawLoadData, 2508); skyway1 = Protocol0104.Read64(entry.RawLoadData, 2516); }
        }
        bool TravelAvailable => travelClient != null && !disposed && !interactionSuspended && !ApplyingNanoPreset && !TravelBusy && !MailBusy && !ServiceActive && !serviceFaulted && !inventoryPending && !TradeWindowActive &&
            trade?.Snapshot.Phase != GameplayTradePhase.OutgoingOffer && trade?.Snapshot.Phase != GameplayTradePhase.IncomingOffer && session.Snapshot.Hp > 0;
        bool InFuture(GameplayUiState state) => timeLab != null && state.IsActive && !state.IsTutorial &&
            state.MapNumber == 0 && CurrentMapZone() == RetrobutionMapLayout.Future;

        internal static bool HasPastCharacter(IReadOnlyList<Network.CharacterInfo> characters, int selectedSlot) =>
            characters.Any(character => character.Slot != selectedSlot && character.Style.Payzone);

        bool CanVisitTimeLab => TravelAvailable && !VehicleBusy && !expandedInvitation &&
            prompt == null && gameGuide == null && Windows.Current == GameplayWindow.NanoCom;

        void VisitTimeLab()
        {
            if (!InFuture(session.Snapshot) || !CanVisitTimeLab) return;
            if (!HasPastCharacter(travelClient.Characters, travelClient.SelectedSlot))
            {
                Error?.Invoke(FFOne.Content.LocalizationCatalog.Lookup("ui.nanocom.time_lab.requires_past", language));
                return;
            }
            ClearWarpCountdown();
            timeLabPending = true;
            _ = BeginTravel(ProtocolTravel.WarpOk, () => travelClient.WarpToTimeLabAsync(travelToken, true));
        }

        internal static bool CarriesRecallNano(GameplayUiState state) =>
            state.Nanos.Any(nano => nano.IsOwned && state.NanoSlots.Contains(nano.Id) &&
                WorldSkillCatalog.Load().Find(nano.SkillId)?.IsRecall == true);

        void NotifyRecall(string key)
        {
            EnqueueMissionCall(new MissionCall(T("ui.nano.recall.title"), T(key), MapIconRoute(27)));
        }

        public bool OpenNpcTravel(WorldEntity npc, WorldNpcDefinition definition)
        {
            if (npc == null || npc.Hidden || !npc.Interactable || definition == null) return false;
            // A Recall Point never opens a conversation, including while a registration is pending.
            if (definition.Category == 17)
            {
                if (!TravelAvailable) return true;
                if (!CarriesRecallNano(session.Snapshot)) NotifyRecall("ui.nano.recall.no_nano");
                else if (session.Snapshot.MapNumber == 0) NotifyRecall("ui.nano.recall.registration_failed");
                else if (selectedRecallPoint == npc.Id) NotifyRecall("ui.nano.recall.registered");
                else
                {
                    travelNpc = npc;
                    _ = BeginTravel(ProtocolRecall.Success, () => travelClient.RegisterRecallPointAsync(npc.Id, travelToken));
                }
                return true;
            }
            if (!TravelAvailable) return false;
            if (definition.Category is 13 or 14) { OpenRaceNpc(npc,definition.Category); return true; }
            transportHub = travelCatalog.Locations.FirstOrDefault(l => l.Npc == npc.NpcType);
            selectedTrip = null; turboTravel = false;
            bool hasWarps = travelCatalog.Warps.Any(w => w.Npc == npc.NpcType);
            // A vendor may also operate a warp. That menu already offers the shop and missions.
            if (definition.Category is >=7 and <=9 or 26 or 28 || transportHub!=null || npc.NpcType is >=643 and <=650 ||
                (definition.IsBank || definition.IsVendor) && !hasWarps)
            {
                serviceMenuNpc = npc;
                travelStatus = "";
                if (!Windows.Open(GameplayWindow.NpcServices)) return false;
                var hub = transportHub;
                if (hub != null && !Unlocked(hub.Type, hub.Id))
                    _ = BeginTravel(ProtocolTravel.RegisterOk,
                        () => travelClient.RegisterTransportAsync(npc.Id, hub.Type, hub.Id, travelToken));
                return true;
            }
            if (!hasWarps && !definition.IsGroupNpc && !IsGuideMachine(npc.NpcType)) return false;
            travelNpc = npc; crocView = false; travelStatus = ""; Windows.Open(GameplayWindow.Travel); return true;
        }
        public void OpenCroc(WorldEntity npc = null)
        {
            if (!TravelAvailable) return;
            crocView = true;
            travelNpc = npc;
            ResetCroc();
            travelStatus = "";
            Windows.Open(GameplayWindow.Travel);
        }
        internal async Task BeginTravel(uint expected, Func<Task> action, Task boardingAudio = null)
        {
            if (!TravelAvailable) return;
            travelPending = expected;
            travelDeadline = float.PositiveInfinity;
            travelStatus = T("ui.travel.waiting_for_server");
            RefreshTravel();
            if (AwaitingTransport) InputGateChanged?.Invoke();
            if (expected == ProtocolTravel.WarpOk) RetainWarpActors?.Invoke(true);
            try
            {
                if (boardingAudio != null)
                {
                    // Skyway movement starts on the shard as soon as it receives the request.
                    await boardingAudio;
                    double earliestDeparture = Time.realtimeSinceStartupAsDouble + .5;
                    while (!disposed && !travelToken.IsCancellationRequested &&
                        Time.realtimeSinceStartupAsDouble < earliestDeparture) await Task.Yield();
                    if (disposed || travelToken.IsCancellationRequested || travelPending != expected) return;
                    if (session.Snapshot.Hp <= 0) { EndTravelRequest(); return; }
                }
                travelDeadline = Time.unscaledTime + 12;
                await action();
            }
            catch (OperationCanceledException) when (travelToken.IsCancellationRequested) { }
            catch (Exception e) { if (!disposed) FaultTravel(e.Message); }
        }
        void EndTravelRequest(bool warpAccepted = false)
        {
            if (travelPending == ProtocolTravel.WarpOk && !warpAccepted) RetainWarpActors?.Invoke(false);
            bool boarding = AwaitingTransport;
            travelPending = 0;
            if (boarding) InputGateChanged?.Invoke();
        }
        void FaultTravel(string text)
        { timeLabPending = false; EndTravelRequest(); travelFaulted = true; travelStatus = text + T("ui.travel.re_enter_the_world_to_synchronize"); RefreshTravel(); Error?.Invoke(travelStatus); }
        const float WarpAwayDelay = 20;
        int warpStartFrame;
        float warpAwayDeadline, nextWarpAway;
        Label warpCountdown;
        bool CanWarpAway => TravelAvailable && session.Snapshot.Hp > 0 && !session.Snapshot.IsTutorial && !VehicleBusy &&
            !session.Snapshot.VehicleMounted && Time.unscaledTime >= nextWarpAway && prompt == null && gameGuide == null;

        void ToggleWarpAway()
        {
            if (!CanWarpAway) return;
            if (warpCountdown != null)
            {
                ClearWarpCountdown();
                RefreshShortcuts();
                return;
            }
            warpCountdown = (Label)FFView.InstantiateClass("ui/views/GameplayPrompt", "ff-warp-countdown");
            layers.Add(warpCountdown, UiLayer.Notification);
            warpAwayDeadline = Time.unscaledTime + WarpAwayDelay;
            warpStartFrame = Time.frameCount;
            UpdateWarpCountdown(WarpAwayDelay);
            Windows.Close();
        }

        void UpdateWarpCountdown(float remaining)
        {
            // CnGuiChat.OnOwnGUI uses the BigFont70 style and the "0" number format.
            warpCountdown.text = FFOne.Content.LocalizationCatalog.Lookup("ui.mission.chat.warp_countdown", language)
                .Substitute("{seconds}", remaining.ToString("0"));
        }

        void ClearWarpCountdown()
        {
            warpCountdown?.RemoveFromHierarchy();
            warpCountdown = null;
            warpAwayDeadline = 0;
        }

        async Task WarpAway()
        {
            nextWarpAway = Time.unscaledTime + 60;
            Windows.Close();
            try { await travelClient.UnstickAsync(travelToken); }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                nextWarpAway = 0;
                if (!disposed) Error?.Invoke(error.Message);
            }
        }

        internal static bool WarpInputInterrupted()
        {
            if (UnityEngine.InputSystem.Keyboard.current?.anyKey.wasPressedThisFrame == true) return true;
            for (var action = GameplayAction.Up; action <= GameplayAction.Jump; action++)
                if (GameplayInput.Held(action) || GameplayInput.Pressed(action)) return true;
            return GameplayInput.Pressed(GameplayAction.AutoRun) ||
                GameplayInput.Pressed(GameplayAction.Fire1) || GameplayInput.Held(GameplayAction.Fire1) ||
                GameplayInput.Pressed(GameplayAction.Fire2) || GameplayInput.Held(GameplayAction.Fire2);
        }

        void TickTravel()
        {
            if (warpCountdown != null)
            {
                float remaining = warpAwayDeadline - Time.unscaledTime;
                // The submit that started the timer can also be bound to attack.
                if (!CanWarpAway || !session.Snapshot.IsActive ||
                    Time.frameCount != warpStartFrame && WarpInputInterrupted())
                {
                    ClearWarpCountdown();
                    if (Windows.Current == GameplayWindow.NanoCom) RefreshShortcuts();
                }
                else if (remaining <= 0)
                {
                    ClearWarpCountdown();
                    _ = WarpAway();
                }
                else UpdateWarpCountdown(remaining);
            }
            if (mentorPending != 0 && !travelFaulted && Time.unscaledTime >= mentorReplyDeadline)
                FaultTravel(T("ui.travel.no_guide_change_acknowledgement"));
            if (travelPending != 0 && Time.unscaledTime >= travelDeadline) FaultTravel(T("ui.travel.no_acknowledgement"));
        }
        public void ReceiveTravel(ProtocolFrame f)
        {
            if (f.PacketType == ProtocolWorld.PlayerLevelChanged && travelCharacter != null)
            {
                var level = ProtocolWorld.ReadPlayerLevel(f.Payload);
                if (level.PlayerId == session.Snapshot.PlayerId) travelCharacter.Level = level.Level;
                return;
            }
            if (ReceiveMentor(f)) return;
            if (ReceiveMapPresence(f)) return;
            if (ProtocolRecall.TryDecode(f, out var recall))
            {
                if (!recall.Failed && travelPending == ProtocolRecall.Success && recall.NpcId != travelNpc?.Id)
                    throw new ProtocolException("Recall reply does not match the selected NPC.");
                if (!recall.Failed) selectedRecallPoint = recall.NpcId;
                if (travelPending == ProtocolRecall.Success)
                {
                    EndTravelRequest();
                    NotifyRecall(recall.Failed ? "ui.nano.recall.registration_failed" : "ui.nano.recall.registered");
                }
            }
            if (ProtocolTravel.TryDecode(f, out var u))
            {
                if (u.Type == ProtocolTravel.WarpOk)
                {
                    selectedRecallPoint = 0;
                    // The login roster survives returning to character selection on this connection.
                    if (travelCharacter != null && timeLab?.Map == session.Snapshot.MapNumber &&
                        travelCatalog.Warps.Any(w => w.Id == 76 && w.Npc == 1425 && w.X == u.X && w.Y == u.Y && w.Z == u.Z))
                    {
                        travelCharacter.Style.Payzone = true;
                        timeLab = null;
                    }
                    // Also applies to passengers, who have no outgoing travel request.
                    if (raceRunning || racePending != 0) StopRace();
                }
                if ((u.Type == ProtocolTravel.Riding || u.Type == ProtocolTravel.PeerRiding) && u.PlayerId == session.Snapshot.PlayerId) travelRiding = u.Ride != 0;
                bool newlyRegistered = false;
                if (u.Type == ProtocolTravel.RegisterOk)
                {
                    bool known = Unlocked(u.Transport, u.Location);
                    warpFlags = u.WarpFlags;
                    skyway0 = u.SkywayFlags0;
                    skyway1 = u.SkywayFlags1;
                    // GM commands also push a complete flag snapshot without registering a station.
                    newlyRegistered = !known && Unlocked(u.Transport, u.Location);
                    if (transportHub == null || u.Transport != transportHub.Type || u.Location != transportHub.Id) return;
                }
                uint failure = travelPending == ProtocolTravel.WarpOk ? ProtocolTravel.WarpFail : travelPending - 1;
                if (travelPending == 0 || (u.Type != travelPending && u.Type != failure)) return;
                if(travelPending==ProtocolTravel.TripOk)playSound?.Invoke(u.Failed?"action_failure01":"action_sucess");
                EndTravelRequest(warpAccepted: u.Type == ProtocolTravel.WarpOk);
                travelStatus = T("ui.travel.confirmed");
                if (u.Failed)
                {
                    travelStatus = u.Error == 0
                        ? T("ui.travel.the_server_declined_the_trip")
                        : T("ui.travel.trip_declined_error") + u.Error;
                }
                if (timeLabPending)
                {
                    timeLabPending = false;
                    if (u.Failed) Error?.Invoke(T("ui.travel.unable_to_travel_to_the_time_machine"));
                }
                if (u.Failed && u.Type == ProtocolTravel.RegisterFail)
                    Error?.Invoke(T("ui.travel.unable_to_register_this_station"));
                if (u.Type == ProtocolTravel.TripFail)
                    Error?.Invoke(travelStatus);
                if (u.Type == ProtocolTravel.RegisterOk)
                    travelStatus = newlyRegistered ? FFOne.Content.LocalizationCatalog.Lookup(
                        u.Transport == 1 ? "ui.transportation.registered.warp" : "ui.transportation.registered.hub", language) : "";
                if (!u.Failed && u.Type != ProtocolTravel.RegisterOk)
                {
                    // ClickMove is the operator's departure line. Only a manual close needs Farewell.
                    if (u.Type == ProtocolTravel.TripOk && Windows.Current == GameplayWindow.Travel && conversationNpc?.Id == travelNpc?.Id)
                        ClearConversation();
                    if (u.Type != ProtocolTravel.TripOk || Windows.Current == GameplayWindow.Travel) Windows.Close();
                }
                else RefreshTravel();
            }
        }
        internal bool Unlocked(int type, int id) => id > 0 && (type == 1 ? id <= 31 && ((uint)warpFlags & (1u << (id - 1))) != 0 : id <= 128 &&
            ((unchecked((ulong)(id <= 64 ? skyway0 : skyway1)) >> ((id - 1) % 64)) & 1) != 0);
        internal static Dictionary<NpcWarp, string> NpcWarpNames(NpcWarp[] warps, string language, int sourceMap)
        {
            string Label(NpcWarp warp)
            {
                // Some doors connect two areas of the overworld, including indoor rooms.
                if (warp.Map == 0 && sourceMap == 0) return LocalizationCatalog.Lookup("ui.travel.warp", language);
                if (warp.Map == 0) return LocalizationCatalog.Lookup("ui.travel.exit", language);
                if (string.IsNullOrWhiteSpace(warp.Name)) return LocalizationCatalog.Lookup("ui.travel.enter", language);
                string key = $"content.tabledata.instance.warp_name.{warp.Map}.str_name_string";
                string name = FFOne.Content.LocalizationCatalog.Lookup(key, language);
                return name == key || string.IsNullOrWhiteSpace(name) ? warp.Name : name.Trim();
            }

            var names = warps.ToDictionary(warp => warp, Label);
            // Some authored alternatives share the same NPC, destination scenery and name.
            foreach (var group in warps.GroupBy(warp => names[warp]).Where(group => group.Count() > 1))
            {
                int number = 1;
                foreach (var warp in group) names[warp] = $"{group.Key} ({number++})";
            }
            return names;
        }

        VisualElement BuildTravelView()
        {
            if (crocView) return BuildCrocView();
            if (transportHub != null) return BuildTransportView();
            var npc = travelNpc;
            var definition = WorldNpcCatalog.Load().Find(npc.NpcType);
            var rows = new List<(string id,string label,string icon,Action run)>();
            const string quest = "ui/en/gameplay/mission/npc/";
            // Some XDT warp sources also run a shop or a membership bank.
            AddCommerceAction(rows, npc, definition);
            int category = definition.Category;
            if (IsGuideMachine(npc.NpcType))
            {
                string text = category == 23 ? MentorText("warp.action") : MentorText("action." + (session.Snapshot.Guide == 5 ? "choose" : "change"));
                rows.Add(("npc-mentor", text, category == 23 ? quest+"npcicon_warp" : "ui/en/gameplay/journal/npcicon_guide",
                    () => OpenMentor(npc.NpcType, travelClient.PaymentFlag)));
            }
            var warps = travelCatalog.Warps.Where(w => w.Npc == npc.NpcType && !(category == 23 && w.Id == 76)).ToArray();
            var availability = new Dictionary<NpcWarp,bool>();
            var names = NpcWarpNames(warps, language, session.Snapshot.MapNumber);
            // A shopkeeper can be the only entrance to two instances with the same scenery.
            // Solo travel may skip confirmation, so distinguish the destinations before the click.
            bool showDestinations = definition.IsVendor && warps.Length > 1;
            foreach (var warp in warps)
            {
                availability.Add(warp, NetworkWorldController.HasCoverage(warp.Map, WorldCoordinates.FromServer(warp.X, warp.Y, warp.Z)));
                string name = names[warp];
                rows.Add(("npc-warp-" + warp.Id, showDestinations ? name : T("ui.travel.warp"), quest + "npcicon_warp",
                    () => ConfirmNpcWarp(warp, name)));
            }
            if (definition.IsGroupNpc)
                rows.Add(("npc-group-action", T("ui.travel.invite"), "ui/en/gameplay/system/messicon_group", () =>
                    _ = SocialSend(() => social.Npcs.Any(n => n.Id == npc.Id) ? travelClient.KickNpcAsync(npc.Id, travelToken) : travelClient.InviteNpcAsync(npc.Id, travelToken))));
            if (ShowServiceMissions(npc))
                rows.Add(("travel-missions", T("ui.travel.missions"), MissionServiceIcon, () => OpenNpcConversation(npc)));
            rows.Add(("npc-dismiss", T("ui.travel.close"), quest+"npcicon_exit", () => Windows.Close()));
            var controls = new Dictionary<string, Button>();
            var root = BuildServiceRows(definition, rows, controls);
            if (showDestinations)
                foreach (var warp in warps)
                    controls["npc-warp-" + warp.Id].AddToClassList("npc-service-destination");
            var status = FFView.RequireClass<Label>(root, "npc-service-status");
            FFWidgets.AutoFit(status);
            void UpdateActions()
            {
                status.text = string.IsNullOrEmpty(travelStatus) && warps.Length > 0 && warps.All(w => session.Snapshot.Level < w.Level)
                    ? FFOne.Content.LocalizationCatalog.Lookup("content.tabledata.message.message.111.sz_string", language)
                    : travelStatus;
                foreach (var row in rows) controls[row.id].SetEnabled(!TravelBusy);
                if (IsGuideMachine(npc.NpcType)) controls["npc-mentor"].SetEnabled(!TravelBusy && session.Snapshot.Guide is >= 1 and <= 5);
                foreach (var warp in warps) controls["npc-warp-" + warp.Id].SetEnabled(!TravelBusy && availability[warp] &&
                    session.Snapshot.Level >= warp.Level && session.Snapshot.Taros >= warp.Cost);
                if (definition.IsGroupNpc)
                {
                    var button=controls["npc-group-action"];
                    button.text=social.Npcs.Any(n=>n.Id==npc.Id) ? T("ui.travel.remove") : T("ui.travel.invite");
                    button.SetEnabled(!TravelBusy && !socialSending);
                }
            }
            root.userData = (Action)UpdateActions;
            UpdateActions();
            return root;
        }
        void RefreshTravel()
        {
            if (Windows.Current == GameplayWindow.NpcServices)
            {
                (Windows.View?.userData as Action)?.Invoke();
                return;
            }
            if (Windows.Current != GameplayWindow.Travel || Windows.View == null) return;
            if (crocView) RefreshCroc(Windows.View);
            else if (transportHub != null) FillTransport(Windows.View);
            else (Windows.View.userData as Action)?.Invoke();
        }
        internal static bool NpcWarpNeedsConfirmation(NpcWarp warp, int groupSize) =>
            warp.Cost > 0 || warp.ConsumedItem > 0 || warp.Group && groupSize > 1;

        internal static string NpcWarpMessage(NpcWarp warp, string name, int groupSize, string language, bool race)
        {
            string destination = race && warp.Map == 0 ? "" : name;
            if (warp.Cost > 0)
                destination += (LocalizationCatalog.Lookup("ui.travel.cost_cost_taros", language).Substitute("{cost}", warp.Cost.ToString()));
            if (warp.ConsumedItem > 0)
                destination += LocalizationCatalog.Lookup("ui.travel.an_item_will_be_consumed", language);
            destination = destination.TrimStart();
            if (!warp.Group || groupSize < 2) return destination;
            string warning = LocalizationCatalog.Lookup("ui.travel.nearby_group_members_travel_together", language);
            if (string.IsNullOrEmpty(destination)) return warning;
            return destination + (race ? " " : " — ") + warning;
        }

        void ConfirmNpcWarp(NpcWarp warp, string name)
        {
            if (racePending != 0 || RaceExitPending || prompt != null) return;
            if (!raceRunning && !NpcWarpNeedsConfirmation(warp, social.Members.Count))
            {
                _ = SendNpcWarp(warp);
                return;
            }
            string text = NpcWarpMessage(warp, name, social.Members.Count, language, raceRunning);
            if (raceRunning)
            {
                ConfirmRaceExit(text, () => SendNpcWarp(warp));
                return;
            }
            ShowPrompt(T("ui.travel.confirm"), text, null, _ => SendNpcWarp(warp), null);
        }

        Task SendNpcWarp(NpcWarp w)
        {
            var required = (w.RequiredType == 8 ? session.Snapshot.QuestInventory : session.Snapshot.Inventory).FirstOrDefault(i => i.ItemType == w.RequiredType && i.ItemId == w.RequiredItem);
            var consumed = session.Snapshot.Inventory.FirstOrDefault(i => i.ItemType == w.ConsumedType && i.ItemId == w.ConsumedItem);
            if (w.RequiredItem > 0 && required.IsEmpty || w.ConsumedItem > 0 && consumed.IsEmpty) { travelStatus = T("ui.travel.required_item_is_missing"); RefreshTravel(); return Task.CompletedTask; }
            var npc = travelNpc;
            return BeginTravel(ProtocolTravel.WarpOk, async () =>
            {
                if (SyncWarpPosition != null && !await SyncWarpPosition(npc, travelToken))
                {
                    EndTravelRequest();
                    travelStatus = T("ui.travel.move_closer_to_the_portal");
                    RefreshTravel();
                    return;
                }
                await travelClient.WarpNpcAsync(npc.Id, w.Id, w.RequiredItem > 0 ? (w.RequiredType == 8 ? 2 : 1) : 4,
                    w.RequiredItem > 0 ? required.Slot : 0, w.ConsumedItem > 0 ? consumed.Slot : -1, travelToken);
            });
        }
    }
}
