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
                if (!int.TryParse(parts[i], out ids[i]) || ids[i] < 0 ||
                    ids[i] != 0 && Array.IndexOf(ids, ids[i]) != i) return null;
            return ids;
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

            int[] Read(int index) => ReadNanoPreset(PlayerPrefs.GetString(PresetKey(index), ""));
            string Summary(int index)
            {
                var ids = Read(index);
                return (index + 1) + "  ·  " + (ids == null ? T("ui.preset.empty") :
                    string.Join("  /  ", ids.Select(id => id == 0 ? "—" : GameplayUiCatalog.Load().Nano(id, language)?.Name ?? "?")));
            }

            void Refresh()
            {
                for (int i = 0; i < buttons.Count; i++)
                {
                    buttons[i].SetEnabled(Read(i) != null);
                    buttons[i].tooltip = Summary(i);
                }
            }

            void PickSlot()
            {
                if (stationReply != 0 || inventory.ActiveDetail != null || Windows.View != root) return;
                var template = FFView.RequireClass<TemplateContainer>(root, "nano-station-template").templateSource;
                var modal = FFView.RequireClass<VisualElement>(template.Instantiate(), "nano-preset-modal");
                inventory.ActiveDetail = modal;
                inventory.DetailOpener = save;
                FFView.RequireClass<VisualElement>(root, "inventory-window").Add(modal);
                FFView.RequireClass<Label>(modal, "nano-preset-choose").text = T("ui.preset.choose");
                var cancel = FFView.RequireClass<Button>(modal, "nano-preset-cancel");
                cancel.text = T("ui.prompt.cancel");
                cancel.clicked += () => CloseInventoryDetail();
                var slots = modal.Query<Button>(className: "nano-preset-slot").ToList();
                for (int i = 0; i < slots.Count; i++)
                {
                    int index = i;
                    slots[i].text = Summary(i);
                    FFWidgets.AutoFit(slots[i]);
                    slots[i].clicked += () =>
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
                            slots[index].Focus();
                        };
                    };
                }
                slots[0].Focus();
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
                var ids = Read(index);
                var state = session.Snapshot;
                if (ids == null || state.NanoSlots.Count != 3 ||
                    ids.Any(id => id != 0 && !state.Nanos.Any(n => n.Id == id && n.IsOwned && n.SkillId > 0)))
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
