using System;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Gameplay;
using FFOne.Network;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        internal string PresetServer { get; set; }
        string PresetKey(int index) => $"FFOne.NanoPreset.{PresetServer}.{session.Snapshot.CharacterUid}.{index}";

        int[] SavedPreset(int index) => NanoPresets.Read(PlayerPrefs.GetString(PresetKey(index), ""));

        string PresetSummary(int index, int[] ids) => (index + 1) + "  ·  " + (ids == null ? T("ui.preset.empty") :
            string.Join("  /  ", ids.Select(id => id == 0 ? "—" : GameplayUiCatalog.Load().Nano(id, language)?.Name ?? "?")));

        VisualElement ShowNanoPicker(Button opener, string caption, int itemId)
        {
            var root = Windows.View;
            var inventory = (InventorySlots)root.userData;
            var modal = FFView.InstantiateRoot("ui/views/Retrobution/NanoPresetPicker");
            inventory.ActiveDetail = modal;
            inventory.DetailOpener = opener;
            FFView.RequireClass<VisualElement>(root, "inventory-window").Add(modal);
            var title = FFView.RequireClass<Label>(modal, "nano-preset-choose");
            title.text = caption;
            FFWidgets.AutoFit(title);
            if (itemId != 0)
            {
                modal.AddToClassList("nano-preset-consuming");
                var item = GameplayUiCatalog.Load().Item(7, itemId, language);
                FFView.RequireClass<Image>(modal, "nano-preset-item").image = FFWidgets.Texture(item.IconAddress);
                FFView.RequireClass<Label>(modal, "nano-preset-price").text =
                    T(itemId == ProtocolItemUse.NanoConverterId ? "ui.nano_converter.cost" : "ui.preset.cost");
            }
            var cancel = FFView.RequireClass<Button>(modal, "nano-preset-cancel");
            cancel.text = T("ui.prompt.cancel");
            cancel.clicked += () => CloseInventoryDetail();
            return modal;
        }

        void ShowPresetPicker(Button opener, bool consuming, Action<int, Button, VisualElement, int[]> bind)
        {
            var modal = ShowNanoPicker(opener, T(consuming ? "ui.preset.apply" : "ui.preset.choose"),
                consuming ? ProtocolItemUse.NanoSummonerId : 0);
            var cancel = FFView.RequireClass<Button>(modal, "nano-preset-cancel");
            var slots = modal.Query<Button>(className: "nano-preset-slot").ToList();
            for (int i = 0; i < slots.Count; i++)
            {
                var ids = SavedPreset(i);
                BindPresetSlot(slots[i], i, ids, consuming);
                bind(i, slots[i], modal, ids);
            }
            (slots.FirstOrDefault(b => b.enabledSelf) ?? cancel).Focus();
        }

        void BindPresetSlot(Button button, int index, int[] ids, bool consuming)
        {
            bool current = ids != null && ids.SequenceEqual(session.Snapshot.NanoSlots);
            bool available = NanoPresets.CanLoad(session.Snapshot, ids);
            button.EnableInClassList("nano-preset-current", current);
            button.SetEnabled(!consuming || available && !current);
            FFView.RequireClass<Label>(button, "nano-preset-number").text = (index + 1).ToString();
            var status = FFView.RequireClass<Label>(button, "nano-preset-status");
            status.text = ids == null ? T("ui.preset.empty") : current ? T("ui.preset.current") :
                !available ? T("ui.preset.unavailable") : "";
            FFWidgets.AutoFit(status);
            var catalog = GameplayUiCatalog.Load();
            var members = button.Query<VisualElement>(className: "nano-preset-member").ToList();
            for (int i = 0; i < members.Count; i++)
            {
                int id = ids?[i] ?? 0;
                var nano = id > 0 ? catalog.Nano(id, language) : null;
                var portrait = FFView.RequireClass<Image>(members[i], "nano-preset-portrait");
                portrait.image = nano == null ? null : FFWidgets.Texture(nano.IconAddress);
                var name = FFView.RequireClass<Label>(members[i], "nano-preset-name");
                name.text = nano?.Name ?? (id == 0 ? "—" : "?");
                FFWidgets.AutoFit(name);
            }
        }

        void PickNanoToolTarget(Button opener, GameplayItemState item)
        {
            if (!CanUseNanoTool(item) || ActiveInventoryDetail != null || !Windows.View.Contains(opener) ||
                !item.Equals(ItemAt(ItemContainer.Inventory, item.Slot))) return;
            if (item.ItemId == ProtocolItemUse.NanoConverterId)
            {
                PickNanoStyle(opener, item);
                return;
            }
            ShowPresetPicker(opener, true, (index, button, modal, ids) =>
            {
                button.clicked += () =>
                {
                    if (!CanUseNanoTool(item) || ActiveInventoryDetail != modal) return;
                    CloseInventoryDetail(false);
                    _ = RunInventoryAction(session.Inventory.SummonAsync(item, ids));
                };
            });
        }

        void PickNanoStyle(Button opener, GameplayItemState item)
        {
            int id = session.Inventory.ActiveNanoId;
            if (id == 0)
            {
                Error?.Invoke(T("ui.nano_converter.summon"));
                return;
            }
            int? current = session.Snapshot.NanoStyle(id);
            var name = GameplayUiCatalog.Load().Nano(id, language)?.Name;
            var modal = ShowNanoPicker(opener, T("ui.nano_converter.choose").Substitute("{nano}", name), item.ItemId);
            modal.AddToClassList("nano-converting");
            var options = modal.Query<Button>(className: "nano-converter-option").ToList();
            for (int i = 0; i < options.Count; i++)
            {
                int style = i;
                var option = options[i];
                FFView.RequireClass<Label>(option, "nano-style-name").text = T("ui.nano_style." + style);
                option.SetEnabled(style != current);
                option.clicked += () =>
                {
                    if (!CanUseNanoTool(item) || ActiveInventoryDetail != modal) return;
                    CloseInventoryDetail(false);
                    _ = RunInventoryAction(session.Inventory.ConvertAsync(item, id, current, style));
                };
            }
            options.First(option => option.enabledSelf).Focus();
        }

        void BindNanoPresets(VisualElement root)
        {
            var save = FFView.RequireClass<Button>(root, "nano-preset-save");
            var buttons = root.Query<Button>(className: "nano-preset-load").ToList();
            var inventory = (InventorySlots)root.userData;
            save.text = T("ui.preset.save");
            save.clicked += PickSlot;
            for (int i = 0; i < buttons.Count; i++)
            {
                int index = i;
                buttons[i].clicked += () => Load(index);
            }
            Refresh();

            void Refresh()
            {
                for (int i = 0; i < buttons.Count; i++)
                {
                    var ids = SavedPreset(i);
                    buttons[i].SetEnabled(ids != null);
                    buttons[i].tooltip = PresetSummary(i, ids);
                }
            }

            void PickSlot()
            {
                if (stationRequest != null || inventory.ActiveDetail != null || StationRoot != root) return;
                ShowPresetPicker(save, false, (index, button, modal, ids) =>
                {
                    button.clicked += () =>
                    {
                        if (!PlayerPrefs.HasKey(PresetKey(index)))
                        {
                            Save(index);
                            return;
                        }
                        modal.AddToClassList("nano-preset-confirming");
                        ShowPrompt(T("ui.preset.save"), T("ui.preset.overwrite"), null, _ =>
                        {
                            Save(index);
                            return Task.CompletedTask;
                        }, null);
                        prompt.Closed += () =>
                        {
                            if (inventory.ActiveDetail != modal || modal.panel == null) return;
                            modal.RemoveFromClassList("nano-preset-confirming");
                            button.Focus();
                        };
                    };
                });
            }

            void Save(int index)
            {
                if (disposed || Windows.View != root || session.Snapshot.NanoSlots.Count != 3) return;
                PlayerPrefs.SetString(PresetKey(index), string.Join(",", session.Snapshot.NanoSlots));
                PlayerPrefs.Save();
                playSound?.Invoke("button");
                Refresh();
                CloseInventoryDetail(false);
            }

            void Load(int index)
            {
                if (!CanStartStationRequest || inventory.ActiveDetail != null || StationRoot != root) return;
                var ids = SavedPreset(index);
                ApplyNextPresetSlot(ids);
                if (ApplyingNanoPreset) RefreshWindowInput();
            }
        }

        void ApplyNextPresetSlot(int[] target)
        {
            if (disposed || travelToken.IsCancellationRequested || !session.Snapshot.IsActive) return;
            if (!NanoPresets.CanLoad(session.Snapshot, target) || session.Snapshot.Hp <= 0)
            {
                Error?.Invoke(T("ui.preset.invalid"));
                return;
            }
            var (slot, id) = NanoPresets.NextChange(session.Snapshot.NanoSlots, target);
            if (slot < 0) return;
            _ = StationSend(id, slot, id == 0 ? ProtocolGameplay.NanoUnequipSuccess : ProtocolGameplay.NanoEquipSuccess,
                () => RequestNanoSlot(slot, id), target);
        }
    }
}
