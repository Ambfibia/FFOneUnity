using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Network;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        int[] pendingPreset;
        VisualElement presetOwner;
        internal string PresetServer { get; set; }
        string PresetKey(int index) => $"FFOne.NanoPreset.{PresetServer}.{session.Snapshot.CharacterUid}.{index}";

        internal static int[] ReadNanoPreset(string value)
        {
            string[] parts = value.Split(',');
            if (parts.Length != 3) return null;
            var ids = new int[3];
            for (int i = 0; i < ids.Length; i++)
                if (!int.TryParse(parts[i], out ids[i])) return null;
            return ProtocolItemUse.ValidPreset(ids) ? ids : null;
        }

        int[] SavedPreset(int index) => ReadNanoPreset(PlayerPrefs.GetString(PresetKey(index), ""));

        string PresetSummary(int index, int[] ids) => (index + 1) + "  ·  " + (ids == null ? T("ui.preset.empty") :
            string.Join("  /  ", ids.Select(id => id == 0 ? "—" : GameplayUiCatalog.Load().Nano(id, language)?.Name ?? "?")));

        bool CanLoadPreset(int[] ids)
        {
            var state = session.Snapshot;
            return ids != null && state.NanoSlots.Count == 3 &&
                ids.All(id => id == 0 || state.Nanos.Any(n => n.Id == id && n.IsOwned && n.SkillId > 0));
        }

        void ShowPresetPicker(Button opener, bool consuming, Action<int, Button, VisualElement, int[]> bind)
        {
            var root = Windows.View;
            var inventory = (InventorySlots)root.userData;
            var template = FFView.RequireClass<TemplateContainer>(root, "nano-station-template").templateSource;
            var modal = FFView.RequireClass<VisualElement>(template.Instantiate(), "nano-preset-modal");
            inventory.ActiveDetail = modal;
            inventory.DetailOpener = opener;
            FFView.RequireClass<VisualElement>(root, "inventory-window").Add(modal);
            var title = FFView.RequireClass<Label>(modal, "nano-preset-choose");
            title.text = T(consuming ? "ui.preset.apply" : "ui.preset.choose");
            FFWidgets.AutoFit(title);
            if (consuming)
            {
                modal.AddToClassList("nano-preset-consuming");
                var item = GameplayUiCatalog.Load().Item(7, ProtocolItemUse.NanoSummonerId, language);
                FFView.RequireClass<Image>(modal, "nano-preset-item").image = FFWidgets.Texture(item.IconAddress);
                FFView.RequireClass<Label>(modal, "nano-preset-price").text = T("ui.preset.cost");
            }
            var cancel = FFView.RequireClass<Button>(modal, "nano-preset-cancel");
            cancel.text = T("ui.prompt.cancel");
            cancel.clicked += () => CloseInventoryDetail();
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
            bool available = CanLoadPreset(ids);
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

        void PickSummonerPreset(Button opener, GameplayItemState item)
        {
            if (!CanUseSummoner || ActiveInventoryDetail != null || !Windows.View.Contains(opener) ||
                !item.Equals(ItemAt(ItemContainer.Inventory, item.Slot))) return;
            ShowPresetPicker(opener, true, (index, button, modal, ids) =>
            {
                button.clicked += () =>
                {
                    if (!CanUseSummoner || ActiveInventoryDetail != modal) return;
                    CloseInventoryDetail(false);
                    if (!item.Equals(ItemAt(ItemContainer.Inventory, item.Slot)) || !CanLoadPreset(ids) ||
                        ids.SequenceEqual(session.Snapshot.NanoSlots))
                    {
                        Error?.Invoke(T("ui.preset.invalid"));
                        return;
                    }
                    _ = UseInventoryItem(item.Slot, 0, ids);
                };
            });
        }

        // Clear displaced Nanos before equipping them elsewhere, including cyclic swaps.
        internal static (int slot, int id) NextNanoChange(IReadOnlyList<int> current, IReadOnlyList<int> desired)
        {
            for (int i = 0; i < 3; i++)
                if (current[i] > 0 && current[i] != desired[i] && (desired[i] == 0 || desired.Contains(current[i])))
                    return (i, 0);
            for (int i = 0; i < 3; i++)
                if (current[i] != desired[i]) return (i, desired[i]);
            return (-1, 0);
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
            root.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                if (root == presetOwner) FinishPreset();
                if (root == stationRoot) stationRoot = null;
            });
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
                if (stationReply != 0 || inventory.ActiveDetail != null || Windows.View != root) return;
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
                if (stationReply != 0 || !TravelAvailable || inventory.ActiveDetail != null || Windows.View != root) return;
                var ids = SavedPreset(index);
                if (!CanLoadPreset(ids))
                {
                    Error?.Invoke(T("ui.preset.invalid"));
                    return;
                }
                pendingPreset = ids;
                presetOwner = root;
                root.SetEnabled(false);
                ApplyNextPresetSlot();
            }
        }

        void ApplyNextPresetSlot()
        {
            if (disposed || !TravelAvailable || presetOwner != stationRoot || Windows.View != presetOwner)
            {
                FinishPreset();
                return;
            }
            var (slot, id) = NextNanoChange(session.Snapshot.NanoSlots, pendingPreset);
            if (slot < 0) FinishPreset();
            else _ = StationSend(id, slot, id == 0 ? ProtocolGameplay.NanoUnequipSuccess : ProtocolGameplay.NanoEquipSuccess,
                () => id == 0 ? travelClient.UnequipNanoAsync(slot, travelToken) : travelClient.EquipNanoAsync(id, slot, travelToken));
        }

        void FinishPreset()
        {
            pendingPreset = null;
            presetOwner?.SetEnabled(true);
            presetOwner = null;
        }
    }
}
