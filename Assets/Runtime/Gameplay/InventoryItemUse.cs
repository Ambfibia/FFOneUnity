using System;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using UnityEngine;

namespace FFOne.Gameplay
{
    internal enum ItemTarget { None, Player, Nano }

    internal sealed partial class InventoryActions
    {
        sealed class ItemUse
        {
            public uint Reply;
            public int Slot;
            public float Deadline;
        }

        Func<int, int, Task> useInventoryItem;
        Func<int, int[], Task> summonPreset;
        Func<int, int, int, Task> convertNano;
        ItemUse use, chest;

        internal bool UsePending => use != null;
        Func<int, EquipmentItem, Task> openChest;
        internal bool SupportsChests => openChest != null;

        internal void SetItemUser(Func<int, int, Task> use, Func<int, int[], Task> summon = null,
            Func<int, int, int, Task> convert = null)
        {
            useInventoryItem = use;
            summonPreset = summon;
            convertNano = convert;
        }

        internal static bool IsNanoTool(GameplayItemState item) =>
            item.ItemType == 7 && item.ItemId is ProtocolItemUse.NanoSummonerId or ProtocolItemUse.NanoConverterId;

        internal static bool IsVoucher(GameplayItemState item) =>
            item.ItemType == 7 && ProtocolItemUse.VoucherBit(item.ItemId) != 0;

        internal bool CanUseNanoTool(GameplayItemState item) => IsNanoTool(item) && !UsePending && !Pending &&
            session.Snapshot.Hp > 0 && (item.ItemId == ProtocolItemUse.NanoConverterId ? convertNano != null : summonPreset != null);

        internal ItemTarget Target(GameplayItemState item)
        {
            if (item.ItemType != 7 || useInventoryItem == null || IsNanoTool(item)) return ItemTarget.None;
            if (IsVoucher(item)) return ItemTarget.Player;
            var row = GameplayUiCatalog.Load().Item(item);
            if (row == null || row.GeneralKind is not (3 or 4)) return ItemTarget.None;
            var skill = WorldSkillCatalog.Load().Find(row.LinkedSkillId);
            if (skill == null || skill.Type == 36) return ItemTarget.None;
            return row.GeneralKind == 3 ? ItemTarget.Nano : ItemTarget.Player;
        }

        bool InBag(GameplayItemState item) => session.Snapshot.IsActive && !item.IsEmpty &&
            item.Slot >= 0 && item.Slot < session.Snapshot.Inventory.Count && item.Equals(session.Snapshot.Inventory[item.Slot]);

        internal bool VoucherActive(GameplayItemState item) =>
            item.ItemType == 7 && (session.Snapshot.ActiveTravelVouchers & ProtocolItemUse.VoucherBit(item.ItemId)) != 0;

        internal Task UseAsync(GameplayItemState item, int nanoSlot)
        {
            if (!InBag(item) || UsePending || Pending || session.Snapshot.Hp <= 0 || VoucherActive(item)) return Task.CompletedTask;
            var target = Target(item);
            var nanos = session.Snapshot.NanoSlots;
            if (target == ItemTarget.None || target == ItemTarget.Player && nanoSlot != 0 ||
                target == ItemTarget.Nano && (nanoSlot < 0 || nanoSlot >= nanos.Count || nanos[nanoSlot] <= 0))
                return Task.CompletedTask;
            return SendUse(item.Slot, ProtocolItemUse.Success, () => useInventoryItem(item.Slot, nanoSlot));
        }

        internal Task SummonAsync(GameplayItemState item, int[] ids)
        {
            if (!CanUseNanoTool(item) || item.ItemId != ProtocolItemUse.NanoSummonerId) return Task.CompletedTask;
            if (!InBag(item) || !NanoPresets.CanLoad(session.Snapshot, ids) || ids.SequenceEqual(session.Snapshot.NanoSlots))
            {
                Resolved?.Invoke(InventoryResult.InvalidPreset);
                return Task.CompletedTask;
            }
            return SendUse(item.Slot, ProtocolItemUse.PresetApplied, () => summonPreset(item.Slot, ids));
        }

        internal int ActiveNanoId
        {
            get
            {
                var state = session.Snapshot;
                int slot = state.ActiveNanoSlot;
                return slot >= 0 && slot < state.NanoSlots.Count ? state.NanoSlots[slot] : 0;
            }
        }

        internal Task ConvertAsync(GameplayItemState item, int id, int? previousStyle, int style)
        {
            if (!CanUseNanoTool(item) || item.ItemId != ProtocolItemUse.NanoConverterId) return Task.CompletedTask;
            if (id <= 0 || ActiveNanoId != id || !InBag(item) || session.Snapshot.NanoStyle(id) != previousStyle ||
                style is < 0 or > 2 || style == previousStyle)
            {
                Resolved?.Invoke(ActiveNanoId == 0 ? InventoryResult.MissingNano : InventoryResult.UseFailed);
                return Task.CompletedTask;
            }
            return SendUse(item.Slot, ProtocolItemUse.NanoConverted, () => convertNano(item.Slot, id, style));
        }

        async Task SendUse(int slot, uint reply, Func<Task> send)
        {
            var request = new ItemUse { Slot = slot, Reply = reply, Deadline = Time.unscaledTime + ReplyTimeout };
            use = request;
            try { await send(); }
            catch
            {
                if (use != request) return;
                use = null;
                throw;
            }
        }

        internal void FinishUse(uint reply, bool failed, int? slot = null)
        {
            if (use == null || use.Reply != reply || slot.HasValue && slot.Value != use.Slot) return;
            use = null;
            if (failed) Resolved?.Invoke(InventoryResult.UseFailed);
            else if (reply != ProtocolItemUse.Success) Resolved?.Invoke(InventoryResult.NanoChanged);
        }

        internal async Task OpenChestAsync(GameplayItemState item)
        {
            if (!SupportsChests || Pending || UsePending || item.ItemType != 9 || !item.MetadataComplete || !InBag(item)) return;
            var request = new ItemUse { Slot = item.Slot };
            chest = request;
            deadline = Time.unscaledTime + ReplyTimeout;
            try
            {
                await openChest(item.Slot, new EquipmentItem
                {
                    ItemType = item.ItemType, ItemId = item.ItemId, Option = item.Option, TimeLimit = item.TimeLimit
                });
            }
            catch
            {
                if (chest != request) return;
                chest = null;
                throw;
            }
        }

        internal void FinishChest(ProtocolFrame frame)
        {
            bool success = frame.PacketType == ProtocolItemUse.ChestOpened;
            Protocol0104.RequireSize(frame.Payload, success ? 4 : 8);
            if (chest == null || chest.Slot != Protocol0104.Read32(frame.Payload, 0)) return;
            chest = null;
            Resolved?.Invoke(success ? InventoryResult.ChestOpened : InventoryResult.ChestFailed);
        }
    }
}
