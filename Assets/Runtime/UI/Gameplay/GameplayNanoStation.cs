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
        VisualElement stationRoot;
        int selectedStationNano, stationRequest, stationSlot;
        uint stationReply;
        float stationDeadline;

        void OpenNanoStation()
        {
            if (!Windows.Open(GameplayWindow.Nanos)) return;
            stationRoot = Windows.View;
            stationRoot.AddToClassList("inventory-at-nano-station");
            BindNanoPresets(stationRoot);
#if UNITY_EDITOR
            EnableInventoryNanoPreviewInEditor(stationRoot);
#endif
            int npcId = serviceMenuNpc?.Id ?? 0;
            var projection = FFView.RequireClass<Image>(stationRoot, "nano-station-projection");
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
            var template = FFView.RequireClass<TemplateContainer>(root, "nano-station-template").templateSource;
            var modal = FFView.RequireClass<VisualElement>(template.Instantiate(), "nano-card-modal");
            inventory.ActiveDetail = modal;
            modal.name = "nano-card-modal";
            modal.AddToClassList("nano-card-modal-live");
            var controlsInstance = FFView.RequireClass<TemplateContainer>(modal, "nano-station-controls-template");
            var controls = controlsInstance.templateSource;
            controlsInstance.RemoveFromHierarchy();

            var state = session.Snapshot;
            var nano = state.Nanos.FirstOrDefault(n => n.Id == id);
            int equipped = Array.IndexOf(state.NanoSlots.ToArray(), id);
            bool station = root == stationRoot && nano.IsOwned;
            var panel = FFView.RequireClass<VisualElement>(modal, "nano-station-card");
            panel.EnableInClassList("nano-station-card--equipped", equipped >= 0);
            panel.EnableInClassList("nano-station-card--locked", !nano.IsOwned);
            var summary = catalog.JournalNanoCopy(id, entry.Name, language);
            SetLabel(panel, "nano-station-equipped", Localized("ui.inventory.equipped"));
            SetLabel(panel, "nano-station-name", summary.name);
            SetLabel(panel, "nano-station-affinity", summary.attribute);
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
                bool showCost = alternative && nano.SkillId > 0;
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
                activate.SetEnabled(stationReply == 0 && (!showCost || state.FusionMatter >= cost && usable >= tune.Count));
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
                slot.SetEnabled(stationReply == 0 && (equipped >= 0 || state.ActiveNanoSlot != i));
            }

            Button AttachControl(VisualElement owner, string host, string role, string diagnosticName, string caption, Action click)
            {
                var control = FFView.RequireClass<Button>(controls.Instantiate(), role);
                control.RemoveFromHierarchy();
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

        async Task StationSend(int id,int slot,uint reply,Func<Task> send)
        {
            if(stationReply!=0 || Windows.View!=stationRoot || disposed || !TravelAvailable)return;
            stationReply=reply;stationRequest=id;stationSlot=slot;playSound?.Invoke("button");
            stationDeadline=Time.unscaledTime+12;
            if (pendingPreset == null) ShowNanoCard(stationRoot,id);
            try { await send(); }
            catch(Exception error){if(!disposed)StationFailure(error.Message);}
        }

        void StationFailure(string message)
        {
            stationReply=0;
            FinishPreset();
            if(Windows.View==stationRoot && stationRoot?.Q("nano-card-modal")!=null)ShowNanoCard(stationRoot,selectedStationNano);
            Error?.Invoke(message);
        }

        internal void ReceiveNanoStation(ProtocolFrame frame)
        {
            var p=frame.Payload;
            if(frame.PacketType==0x31000029) session.ApplyNanoTune(p);
            ReceiveNanoReward(frame);
            if (frame.PacketType == ProtocolGameplay.NanoEquipSuccess)
            {
                playSound?.Invoke("nano_equipped");
                // First tuning can be followed by a server-selected free slot.
                if (stationReply == 0 && Windows.View == stationRoot && stationRoot?.Q("nano-card-modal") != null)
                    ShowNanoCard(stationRoot, selectedStationNano);
            }
            if (frame.PacketType == ProtocolGameplay.NanoUnequipSuccess) playSound?.Invoke("nano_unequipped");
            if(stationReply==0)return;
            bool failed=frame.PacketType==0x31000055 && stationReply==0x31000029;
            if(!failed && frame.PacketType!=stationReply)return;
            if(!failed && stationReply==ProtocolGameplay.NanoEquipSuccess && (Protocol0104.Read16(p,0)!=stationRequest || Protocol0104.Read16(p,2)!=stationSlot))return;
            if(!failed && stationReply==ProtocolGameplay.NanoUnequipSuccess && Protocol0104.Read16(p,0)!=stationSlot)return;
            if(!failed && stationReply==0x31000029 && (Protocol0104.Read16(p,0)!=stationRequest || Protocol0104.Read16(p,2)!=stationSlot))return;
            stationReply=0;
            if (pendingPreset != null) ApplyNextPresetSlot();
            if(Windows.View==stationRoot && stationRoot!=null && stationRoot.Q("nano-card-modal")!=null) ShowNanoCard(stationRoot,selectedStationNano);
            if(failed) Error?.Invoke(T("ui.nano_station.tuning_failed"));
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
