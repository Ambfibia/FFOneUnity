using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using UnityEngine;
using UnityEngine.UIElements;
using static FFOne.UI.FFWidgets;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        // The station lives for one window. Its acknowledged slot changes belong to the world
        // session and must survive the view being closed or rebuilt in another language.
        int? stationNpcId;
        int selectedStationNano;
        VisualElement StationRoot => stationNpcId.HasValue && Windows.Current == GameplayWindow.Nanos ? Windows.View : null;
        bool StationCardOpen => StationRoot != null && ActiveInventoryDetail?.ClassListContains("nano-card-modal-live") == true;
        internal Func<int, int, Task> RequestNanoSlot { private get; set; }
        NanoStationRequest stationRequest;
        bool ApplyingNanoPreset => stationRequest is { Preset: not null, TimedOut: false };

        sealed class NanoStationRequest
        {
            public readonly int Id, Slot;
            public readonly uint Reply;
            public readonly int[] Preset;
            public readonly float Deadline = Time.unscaledTime + 12;
            public bool TimedOut;

            public NanoStationRequest(int id, int slot, uint reply, int[] preset)
            {
                Id = id;
                Slot = slot;
                Reply = reply;
                Preset = preset;
            }

            public bool Matches(ProtocolFrame frame)
            {
                if (frame.PacketType != Reply) return false;
                if (Reply == ProtocolGameplay.NanoUnequipSuccess) return Protocol0104.Read16(frame.Payload, 0) == Slot;
                return Protocol0104.Read16(frame.Payload, 0) == Id && Protocol0104.Read16(frame.Payload, 2) == Slot;
            }
        }

        void OpenNanoStation()
        {
            stationNpcId = serviceMenuNpc?.Id ?? 0;
            if (!Windows.Open(GameplayWindow.Nanos)) stationNpcId = null;
        }

        void BindNanoWindow(VisualElement root)
        {
            BindInventory(root, true);
            if (stationNpcId is not int npcId) return;
            root.AddToClassList("inventory-at-nano-station");
            BindNanoPresets(root);
#if UNITY_EDITOR
            EnableInventoryNanoPreviewInEditor(root);
#endif
            var projection = FFView.RequireClass<Image>(root, "nano-station-projection");
            (projection.userData as GameplayNpcPortrait)?.Dispose();
            projection.userData = npcId > 0
                ? new GameplayNpcPortrait(projection, () => ResolveServiceNpc?.Invoke(npcId),
                    500, 300, 2.5f, 3.6f, 0, worldOrbit: new Vector3(23, -110, 0), includeEffects: true)
                : null;
        }

        void ShowNanoCard(VisualElement root, int id)
        {
            var inventory = (InventorySlots)root.userData;
            if (inventory.ActiveDetail != null && inventory.ActiveDetail == inventory.ItemDetail) return;
            var catalog = GameplayUiCatalog.Load();
            var entry = catalog.Nano(id, language);
            if (entry == null) return;
            selectedStationNano = id;
            inventory.ActiveDetail?.RemoveFromHierarchy();
            inventory.DetailOpener = inventory.Nanos.Find(slot => slot.Id == id)?.Button;

            var shell = FFView.RequireClass<VisualElement>(root, "inventory-window");
            var modal = FFView.InstantiateRoot("ui/views/Retrobution/NanoStation");
            var controls = FFView.LoadTemplate("ui/views/Retrobution/NanoStationControls");
            inventory.ActiveDetail = modal;
            modal.name = "nano-card-modal";
            modal.AddToClassList("nano-card-modal-live");

            var state = session.Snapshot;
            var nano = state.Nanos.FirstOrDefault(n => n.Id == id);
            int equipped = Array.IndexOf(state.NanoSlots.ToArray(), id);
            bool station = root == StationRoot && nano.IsOwned;
            var panel = FFView.RequireClass<VisualElement>(modal, "nano-station-card");
            panel.EnableInClassList("nano-station-card--equipped", equipped >= 0);
            panel.EnableInClassList("nano-station-card--locked", !nano.IsOwned);
            var summary = catalog.JournalNanoCopy(id, entry.Name, language);
            SetLabel(panel, "nano-station-equipped", Localized("ui.inventory.equipped"));
            SetLabel(panel, "nano-station-name", summary.name);
            SetLabel(panel, "nano-station-affinity", nano.StyleOverride is int style ? T("ui.nano_style." + style) : summary.attribute);
            SetLabel(panel, "nano-station-description", summary.requirement);
            SetLabel(panel, "nano-station-current-caption", nano.IsOwned && nano.SkillId > 0
                ? Localized("ui.inventory.nano.current_power") : "");
            FFView.RequireClass<Image>(panel, "nano-station-portrait").image =
                Texture(nano.IsOwned ? entry.IconAddress : entry.NanoReadyIconAddress);

            var close = AttachControl(panel, "nano-station-close-host", "nano-station-close", "close-nano-card", "",
                () => { playSound?.Invoke("button"); CloseInventoryDetail(); });
            close.tooltip = T("ui.nano_station.close");
            shell.Add(modal);

            var tunes = catalog.Tunes(id).OrderByDescending(tune => tune.Skill == nano.SkillId).ToArray();
            var rows = panel.Query<TemplateContainer>(className: "nano-station-power-row").ToList();
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                row.EnableInClassList("nano-station-hidden", i >= tunes.Length);
                if (i >= tunes.Length) continue;

                var tune = tunes[i];
                var text = catalog.JournalNanoPower(id, tune, language);
                FFView.RequireClass<Image>(row, "nano-station-power-icon").image = Texture(catalog.SkillIcon(tune.Skill));
                SetLabel(row, "nano-station-power-name", text.name);
                SetLabel(row, "nano-station-power-kind", text.kind);
                SetLabel(row, "nano-station-power-description", text.description);
                bool alternative = nano.IsOwned && tune.Skill != nano.SkillId;
                bool showCost = alternative && nano.SkillId > 0 && !ChatCommandCatalog.HasAdminAccess(chatUserLevel);
                FFView.RequireClass<VisualElement>(row, "nano-station-power-requirements")
                    .EnableInClassList("nano-station-hidden", !showCost);

                int cost = showCost ? catalog.TuningPrice(state.Level) : 0;
                int available = 0, usable = 0;
                var slots = new List<int>();
                if (showCost)
                {
                    foreach (var item in state.Inventory.Where(item => item.ItemType == 7 && item.ItemId == tune.Item))
                    {
                        available += item.Quantity;
                        if (usable >= tune.Count || slots.Count == 10) continue;
                        slots.Add(item.Slot);
                        usable += item.Quantity;
                    }
                    SetLabel(row, "nano-station-requirements-caption", Localized("ui.inventory.nano.requirements_prompt"));
                    BindRequirement(row, "matter", Localized("ui.inventory.nano.fusion_matter"), state.FusionMatter, cost);
                    BindRequirement(row, "item", catalog.Item(7, tune.Item, language)?.Name ?? "", available, tune.Count);
                }

                if (!station || !alternative) continue;
                row.AddToClassList("nano-station-power--action");
                var activate = AttachControl(row, "nano-station-power-action-host", "nano-station-power-activate",
                    "tune-" + tune.Id, T("ui.nano_station.activate"),
                    () => _ = StationSend(id, tune.Skill, 0x31000029,
                        () => travelClient.TuneNanoAsync(id, tune.Id, slots.ToArray(), travelToken)));
                activate.SetEnabled(stationRequest == null && (!showCost || state.FusionMatter >= cost && usable >= tune.Count));
            }

            FFView.RequireClass<VisualElement>(panel, "nano-station-notice")
                .EnableInClassList("nano-station-hidden", station || !nano.IsOwned);
            SetLabel(panel, "nano-station-notice", Localized("ui.inventory.nano.station_notice"));
            FFView.RequireClass<VisualElement>(panel, "nano-station-equip")
                .EnableInClassList("nano-station-hidden", !station || nano.SkillId <= 0);
            if (!station || nano.SkillId <= 0) return;

            SetLabel(panel, "nano-station-equip-caption", equipped < 0 ? Localized("ui.nano_station.equip") : "");
            for (int i = 0; i < 3; i++)
            {
                int index = i;
                if (equipped >= 0 && equipped != i) continue;
                string caption = Localized(equipped >= 0 ? "ui.nano_station.unequip" : "ui.nano_station.slot")
                    .Substitute("{slot}", (i + 1).ToString());
                var slot = AttachControl(panel, "nano-station-slots", equipped >= 0 ? "nano-station-unequip" : "nano-station-slot",
                    "station-slot-" + i, caption,
                    () => _ = StationSend(id, index, equipped >= 0 ? ProtocolGameplay.NanoUnequipSuccess : ProtocolGameplay.NanoEquipSuccess,
                        () => equipped >= 0 ? travelClient.UnequipNanoAsync(index, travelToken) : travelClient.EquipNanoAsync(id, index, travelToken)));
                slot.SetEnabled(stationRequest == null && (equipped >= 0 || state.ActiveNanoSlot != i));
            }

            Button AttachControl(VisualElement owner, string host, string role, string diagnosticName, string caption, Action click)
            {
                var control = FFView.InstantiateRoot<Button>(controls);
                control.AddToClassList(role);
                control.name = diagnosticName;
                SetLabel(control, "retro-text", caption);
                control.clicked += click;
                FFView.RequireClass<VisualElement>(owner, host).Add(control);
                return control;
            }

            void BindRequirement(VisualElement row, string role, string caption, int current, int required)
            {
                string prefix = "nano-station-" + role;
                SetLabel(row, prefix + "-name", caption);
                SetLabel(row, prefix + "-value", Localized("ui.inventory.nano.requirement_ratio")
                    .Substitute("{current}", current.ToString()).Substitute("{required}", required.ToString()));
                var fill = FFView.RequireClass<VisualElement>(row, prefix + "-fill");
                fill.style.width = Length.Percent(required <= 0 ? 100 : Mathf.Clamp01((float)current / required) * 100);
            }

            string Localized(string key) => LocalizationCatalog.Lookup(key, language);
            static void SetLabel(VisualElement owner, string role, string value)
            {
                var label = FFView.RequireClass<Label>(owner, role);
                label.text = value;
                label.tooltip = value;
                if (!string.IsNullOrEmpty(value)) AutoFit(label, buttonLabel: owner is Button);
            }
        }

        bool CanStartStationRequest => stationRequest == null && StationRoot != null && TravelAvailable &&
            !itemUsePending && pendingChatReply == null && !travelToken.IsCancellationRequested;

        async Task StationSend(int id, int slot, uint reply, Func<Task> send, int[] preset = null)
        {
            if (preset == null && !CanStartStationRequest) return;
            var request = new NanoStationRequest(id, slot, reply, preset);
            stationRequest = request;
            playSound?.Invoke("button");
            if (preset == null) ShowNanoCard(StationRoot, id);
            try { await send(); }
            catch (Exception error)
            {
                if (disposed || stationRequest != request) return;
                stationRequest = null;
                RefreshStationControls();
                if (!travelToken.IsCancellationRequested) Error?.Invoke(error.Message);
            }
        }

        void RefreshStationControls()
        {
            if (StationRoot != null)
            {
                RefreshWindowInput();
                if (StationCardOpen) ShowNanoCard(StationRoot, selectedStationNano);
            }
            else if (Windows.View?.userData is InventorySlots slots)
                slots.RefreshSummonerAction?.Invoke();
            InputGateChanged?.Invoke();
        }

        internal void TickNanoStation(float now)
        {
            if (stationRequest == null || stationRequest.TimedOut || now < stationRequest.Deadline) return;
            // 0104 has no request ID. Drain a late reply before allowing another identical
            // command, but never continue an expired preset with further changes.
            stationRequest.TimedOut = true;
            RefreshStationControls();
            Error?.Invoke(T("ui.travel.no_nano_station_acknowledgement") + T("ui.travel.re_enter_the_world_to_synchronize"));
        }

        internal void ReceiveNanoStation(ProtocolFrame frame)
        {
            if (disposed) return;
            if (frame.PacketType == 0x31000029) session.ApplyNanoTune(frame.Payload);
            ReceiveNanoReward(frame);
            if (frame.PacketType == ProtocolGameplay.NanoEquipSuccess)
            {
                playSound?.Invoke("nano_equipped");
                // First tuning can be followed by a server-selected free slot.
                if (stationRequest == null && StationCardOpen) ShowNanoCard(StationRoot, selectedStationNano);
            }
            if (frame.PacketType == ProtocolGameplay.NanoUnequipSuccess) playSound?.Invoke("nano_unequipped");
            var request = stationRequest;
            if (request == null) return;
            bool failed = frame.PacketType == 0x31000055 && request.Reply == 0x31000029;
            if (!failed && !request.Matches(frame)) return;
            // Network dispatch runs before the UI tick, including on the first frame after a stall.
            TickNanoStation(Time.unscaledTime);
            stationRequest = null;
            if (failed) Error?.Invoke(T("ui.nano_station.tuning_failed"));
            else if (!request.TimedOut && request.Preset != null)
            {
                // GameplayUiSession has already published the server's post-state.
                ApplyNextPresetSlot(request.Preset);
                if (stationRequest != null) return;
            }
            RefreshStationControls();
        }
    }

    public sealed partial class GameplayUiState
    {
        internal GameplayUiState WithReportedMatter(int amount)
        { var copy=(GameplayUiState)MemberwiseClone();copy.FusionMatter=Math.Max(0,amount);return copy; }
    }

    public sealed partial class GameplayUiSession
    {
        internal void ApplyNanoTune(byte[] p)
        {
            Protocol0104.RequireSize(p,168);
            int id=Protocol0104.Read16(p,0), skill=Protocol0104.Read16(p,2);
            var nano=Snapshot.Nanos.FirstOrDefault(n=>n.Id==id);
            if(id<=0 || skill<=0 || !nano.IsOwned) throw new ProtocolException("Unknown Nano in tuning acknowledgement.");
            var next=Snapshot.WithNanos(new[]{new GameplayNanoState(nano.BankIndex,id,skill,nano.Stamina)}).WithReportedMatter(Protocol0104.Read32(p,4));
            var seen=new HashSet<int>();
            for(int i=0;i<10;i++)
            {
                int slot=Protocol0104.Read32(p,8+4*i);
                if(slot==-1)continue;
                if(slot<0 || slot>=next.Inventory.Count || !seen.Add(slot))throw new ProtocolException("Invalid tuning item slot.");
                var item=ProtocolTravel.Words(1,slot,0,0,0);
                Array.Copy(p,48+i*12,item,8,12); next=next.WithGivenItem(item);
            }
            Publish(next);
        }
    }
}
