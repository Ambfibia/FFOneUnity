using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Network;
using FFOne.UI;
using UnityEngine;

namespace FFOne.Gameplay
{
    internal enum InventoryResult
    {
        WeaponEquipped, WeaponUnequipped, ClothingEquipped, ClothingUnequipped,
        ChestOpened, ChestFailed, NanoChanged, UseFailed, InvalidPreset, MissingNano,
        MoveTimeout, DeleteTimeout, ChestTimeout, UseTimeout, CombinationTimeout
    }

    /// <summary>One set of outstanding requests per world session, shared by all input paths.</summary>
    internal sealed partial class InventoryActions
    {
        const float ReplyTimeout = 10;

        sealed class Move
        {
            public ItemContainer From, To;
            public int FromSlot, ToSlot;
        }

        sealed class Deletion
        {
            public long Owner;
            public GameplayItemState Item;
        }

        readonly GameplayUiSession session;
        readonly Dictionary<int, Deletion> deletions = new();
        Func<ItemContainer, int, ItemContainer, int, Task> moveItem;
        Move move;
        float deadline;

        internal InventoryActions(GameplayUiSession session) => this.session = session;
        internal event Action<InventoryResult> Resolved;
        internal Func<int, Task> DeleteItem { private get; set; }
        internal bool CanMove => moveItem != null;
        internal bool CanDelete => DeleteItem != null;
        internal bool Pending => move != null || chest != null || Combining || deletions.Count != 0;
        internal bool WeaponChangePending => move != null &&
            (move.From == ItemContainer.Equipment && move.FromSlot == 0 ||
             move.To == ItemContainer.Equipment && move.ToSlot == 0);

        internal void SetItemMover(Func<ItemContainer, int, ItemContainer, int, Task> mover) => moveItem = mover;

        internal void Connect(FusionClient client, CancellationToken token)
        {
            SetItemMover((from, slot, to, target) => client.SendItemMoveAsync(from, slot, to, target, token));
            DeleteItem = slot => client.DeleteInventoryItemAsync(slot, token);
            CombineItems = (looks, stats) => client.CombineItemsAsync(looks, stats, token);
            openChest = (slot, item) => client.OpenChestAsync(slot, item, token);
            SetItemUser(
                (slot, nano) => client.UseItemAsync(slot, nano, token),
                (slot, ids) => client.SummonPresetAsync(slot, ids, token),
                (slot, id, style) => client.ConvertNanoAsync(slot, id, style, token));
        }

        internal void Disconnect()
        {
            Reset();
            moveItem = null;
            DeleteItem = null;
            openChest = null;
            CombineItems = null;
            SetItemUser(null);
        }

        internal void Reset()
        {
            move = null;
            chest = null;
            use = null;
            combination = null;
            combinationFaulted = false;
            deletions.Clear();
        }

        internal int FreeSlot(ItemContainer container = ItemContainer.Inventory)
        {
            var items = session.Items(container);
            for (int i = 0; i < items.Count; i++)
                if (items[i].IsEmpty) return items[i].Slot;
            return -1;
        }

        internal static bool VendorAcceptsSale(GameplayItemState item, bool? sellable, bool quickSale) =>
            !item.IsEmpty && sellable == true && (item.Option & unchecked((int)0xffff0000)) == 0 &&
            (!quickSale || item.MetadataComplete && item.Quantity > 0 && item.ItemType is not (8 or 9));

        internal static int EquipmentSlot(int itemType) => itemType switch
        {
            >= 0 and <= 6 => itemType,
            10 => 8,
            _ => -1
        };

        internal (ItemContainer container, int slot) EquipmentDestination(
            ItemContainer source, GameplayItemState item, bool reserve = false)
        {
            if (source == ItemContainer.Equipment) return (ItemContainer.Inventory, FreeSlot());
            return (ItemContainer.Equipment, reserve && item.ItemType == 0 ? 7 : EquipmentSlot(item.ItemType));
        }

        internal bool CanMoveTo(ItemContainer from, int fromSlot, ItemContainer to, int toSlot) =>
            CanMove && !Pending && session.CanMoveItem(from, fromSlot, to, toSlot) &&
            !Blocked(to, session.Items(from)[fromSlot]) && !Blocked(from, session.Items(to)[toSlot]);

        internal async Task MoveAsync(ItemContainer from, int fromSlot, ItemContainer to, int toSlot)
        {
            if (!CanMoveTo(from, fromSlot, to, toSlot)) return;

            var request = new Move { From = from, FromSlot = fromSlot, To = to, ToSlot = toSlot };
            move = request;
            deadline = Time.unscaledTime + ReplyTimeout;
            try { await moveItem(from, fromSlot, to, toSlot); }
            catch
            {
                if (move != request) return;
                move = null;
                throw;
            }
        }

        bool Blocked(ItemContainer destination, GameplayItemState item) =>
            destination == ItemContainer.Equipment && item.AppearanceId != 0 &&
            GameplayUiCatalog.Load().Item(item)?.UnavailableTo(session.Snapshot) != false;

        internal bool Deleting(int slot) => deletions.ContainsKey(slot);

        internal bool CanDeleteSlot(int slot)
        {
            if (!CanDelete || !session.Snapshot.IsActive || move != null || chest != null || Combining || UsePending ||
                Deleting(slot) || deletions.Count != 0 && float.IsPositiveInfinity(deadline)) return false;
            var bag = session.Snapshot.Inventory;
            return slot >= 0 && slot < bag.Count && !bag[slot].IsEmpty && bag[slot].MetadataComplete;
        }

        internal async Task DeleteAsync(GameplayItemState item)
        {
            if (!CanDeleteSlot(item.Slot) || !item.Equals(session.Snapshot.Inventory[item.Slot])) return;
            // 0104 echoes only the slot. Keep an independent snapshot for each outstanding click.
            var request = new Deletion { Owner = session.Snapshot.CharacterUid, Item = item };
            deletions.Add(item.Slot, request);
            deadline = Time.unscaledTime + ReplyTimeout;
            try { await DeleteItem(item.Slot); }
            catch
            {
                if (!deletions.TryGetValue(item.Slot, out var current) || current != request) return;
                deletions.Remove(item.Slot);
                throw;
            }
        }

        // Resolve before publication so a subscriber sees the new inventory and request state together.
        internal void Accept(InventoryUpdate update)
        {
            if (update.Kind == InventoryUpdateKind.Delete)
            {
                // TASK_STOP can clear several quest counters with the same reply ID.
                if (update.FromContainer == ItemContainer.Quest) return;
                if (!deletions.TryGetValue(update.FromSlot, out var request) ||
                    request.Owner != session.Snapshot.CharacterUid ||
                    !request.Item.Equals(session.Snapshot.Inventory[update.FromSlot]))
                    throw new ProtocolException("Item deletion reply does not match the requested item.");
                deletions.Remove(update.FromSlot);
            }
            else if (update.Kind == InventoryUpdateKind.Move && move != null &&
                update.FromContainer == move.From && update.FromSlot == move.FromSlot &&
                update.ToContainer == move.To && update.ToSlot == move.ToSlot)
                move = null;
        }

        internal void ReportEquipmentChange(InventoryUpdate update, GameplayUiState before, GameplayUiState after)
        {
            if (update.Kind != InventoryUpdateKind.Move) return;
            bool equip = update.FromContainer == ItemContainer.Inventory && update.ToContainer == ItemContainer.Equipment;
            bool unequip = update.FromContainer == ItemContainer.Equipment && update.ToContainer == ItemContainer.Inventory;
            if (!equip && !unequip) return;
            // A rejected equip can echo both unchanged slots in the normal move reply.
            int slot = equip ? update.ToSlot : update.FromSlot;
            if (before.Equipment[slot].Equals(after.Equipment[slot])) return;
            bool weapon = slot is 0 or 7;
            Resolved?.Invoke(equip
                ? (weapon ? InventoryResult.WeaponEquipped : InventoryResult.ClothingEquipped)
                : (weapon ? InventoryResult.WeaponUnequipped : InventoryResult.ClothingUnequipped));
        }

        internal void Tick(float now)
        {
            // A late 0104 reply has no request ID. Keep non-retryable operations locked after warning once.
            if (use != null && now >= use.Deadline)
            {
                if (use.Reply == ProtocolItemUse.Success) use = null;
                else use.Deadline = float.PositiveInfinity;
                Resolved?.Invoke(InventoryResult.UseTimeout);
            }
            if (!Pending || now < deadline) return;
            deadline = float.PositiveInfinity;
            if (Combining)
            {
                FailCombination();
                Resolved?.Invoke(InventoryResult.CombinationTimeout);
            }
            else if (chest != null) Resolved?.Invoke(InventoryResult.ChestTimeout);
            else if (deletions.Count != 0) Resolved?.Invoke(InventoryResult.DeleteTimeout);
            else
            {
                move = null;
                Resolved?.Invoke(InventoryResult.MoveTimeout);
            }
        }
    }
}
