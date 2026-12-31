using System;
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
        Func<int, int, Task> useInventoryItem;
        Func<int, int[], Task> summonPreset;
        uint pendingItemReply;
        bool itemUsePending => pendingItemReply != 0;
        float itemUseDeadline;
        public void SetItemUser(Func<int, int, Task> use, Func<int, int[], Task> summon = null)
        {
            useInventoryItem = use;
            summonPreset = summon;
        }

        static bool IsSummoner(GameplayItemState item) =>
            item.ItemType == 7 && item.ItemId == ProtocolItemUse.NanoSummonerId;

        bool CanUseSummoner => PersonalInventoryOpen && summonPreset != null && CanEditInventory &&
            !InventoryDeleteMode && prompt == null && gameGuide == null && dragOwner == null && session.Snapshot.Hp > 0;

        internal void QuickUsePadItem(VisualElement slot)
        {
            bool vendor = Windows.Current == GameplayWindow.Service && !serviceBank && vendorView?.Opening == false;
            if ((!PersonalInventoryOpen && !vendor) || InventoryDeleteMode || !CanEditInventory || ActiveInventoryDetail != null || prompt != null ||
                gameGuide != null || dragOwner != null || slot == null || !slot.enabledInHierarchy ||
                !itemSlots.TryGetValue(slot, out var source) || !Windows.View.Contains(slot) ||
                slot.panel?.GetCapturingElement(PointerId.mousePointerId) != null) return;
            if (vendor)
            {
                if (source.container == ItemContainer.Inventory) ServiceInventoryClick(source.slot, quickSale: true);
                return;
            }
            var item = ItemAt(source.container, source.slot);
            if (item.IsEmpty || QuickEquip(source.container, source.slot, item)) return;
            if (source.container == ItemContainer.Inventory && IsSummoner(item) && slot is Button opener)
            {
                PickSummonerPreset(opener, item);
                return;
            }
            if (item.ItemType == 9 && serviceClient != null)
            {
                _ = OpenInventoryChest(source.slot);
                return;
            }
            // Let the same contextual menu choose consumable targets. A simulated
            // mouse press would release gamepad focus and close the free cursor.
            using var menu = KeyUpEvent.GetPooled(new Event { type = EventType.KeyUp, keyCode = KeyCode.Menu });
            menu.target = slot;
            slot.SendEvent(menu);
        }

        bool QuickEquip(ItemContainer container, int index, GameplayItemState item)
        {
            if (item.IsEmpty || item.ItemType > 6 && item.ItemType != 10) return false;
            var target = container == ItemContainer.Inventory ? ItemContainer.Equipment : ItemContainer.Inventory;
            int position = target == ItemContainer.Inventory ? FreeSlot() : item.ItemType == 10 ? 8 : item.ItemType;
            if (position >= 0) _ = RequestItemMove(container, index, target, position);
            return true;
        }

        void BindItemUse(Button slot, ItemContainer container, int index)
        {
            GameplayItemState? pendingSale = null;
            if (container == ItemContainer.Inventory || container == ItemContainer.Equipment)
                slot.RegisterCallback<PointerDownEvent>(evt => {
                    if (InventoryDeleteMode && evt.button == 1) { evt.StopImmediatePropagation(); return; }
                    if (evt.button != 1 || evt.shiftKey) return;
                    if (container == ItemContainer.Inventory && Windows.Current == GameplayWindow.Service)
                    {
                        evt.StopImmediatePropagation();
                        var selected = ItemAt(container, index);
                        if (dragOwner != null || prompt != null || selected.IsEmpty || !ServiceCanAct) return;
                        if (serviceBank) ServiceInventoryClick(index);
                        else if (vendorView?.Opening == false && CanEditInventory)
                        {
                            pendingSale = selected;
                            slot.CapturePointer(evt.pointerId);
                        }
                        return;
                    }
                    if (!PersonalInventoryOpen) return;
                    var item = ItemAt(container, index);
                    if (container == ItemContainer.Inventory && item.ItemType == 9 && serviceClient != null)
                    {
                        if (CanOpenChest && dragOwner == null) slot.CapturePointer(evt.pointerId);
                        evt.StopImmediatePropagation();
                        return;
                    }
                    if (QuickEquip(container, index, item)) evt.StopImmediatePropagation();
                }, TrickleDown.TrickleDown);
            if (container != ItemContainer.Inventory) return;
            slot.RegisterCallback<PointerCaptureOutEvent>(_ => pendingSale = null);
            slot.RegisterCallback<PointerCancelEvent>(_ => pendingSale = null);
            // InventoryManagerScript.DragButton dispatches OneClickItem on right-button release.
            slot.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (evt.button != 1 || !slot.HasPointerCapture(evt.pointerId) || dragOwner != null) return;
                var sale = pendingSale;
                pendingSale = null;
                slot.ReleasePointer(evt.pointerId);
                evt.StopImmediatePropagation();
                if (InventoryDeleteMode || evt.shiftKey || !slot.worldBound.Contains(evt.position)) return;
                if (sale.HasValue)
                {
                    if (Windows.Current == GameplayWindow.Service && !serviceBank && CanEditInventory &&
                        sale.Value.Equals(ItemAt(container, index)))
                        ServiceInventoryClick(index, quickSale: true);
                }
                else _ = OpenInventoryChest(index);
            }, TrickleDown.TrickleDown);
            slot.AddManipulator(new ContextualMenuManipulator(evt => {
                if (InventoryDeleteMode || Windows.Current == GameplayWindow.Service && !evt.shiftKey) return;
                var item = ItemAt(container, index);
                if (item.IsEmpty) return;
                if (item.ItemType == 9 && !evt.shiftKey && PersonalInventoryOpen && serviceClient != null) return;
                if (DeleteItem != null && item.MetadataComplete && Windows.Current != GameplayWindow.Trade && Windows.Current != GameplayWindow.Mail)
                    evt.menu.AppendAction(T("ui.item_use.delete"), action =>
                        {
                            if (Windows.View?.Contains(slot) == true && item.Equals(ItemAt(container, index)))
                                ConfirmInventoryDelete(index);
                        },
                        CanDeleteItem && prompt == null ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
                if (IsSummoner(item) && PersonalInventoryOpen)
                {
                    evt.menu.AppendAction(T("ui.item_use.use_2"), _ => PickSummonerPreset(slot, item),
                        CanUseSummoner ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
                    return;
                }
                if (item.ItemType != 7 || useInventoryItem == null) return;
                var row = GameplayUiCatalog.Load().Item(7, item.ItemId, language);
                var skill = row != null ? WorldSkillCatalog.Load().Find(row.LinkedSkillId) : null;
                if (skill == null || row.GeneralKind != 3 && row.GeneralKind != 4 || skill.Type == 36) return;
                var status = interactionSuspended || prompt != null || itemUsePending || inventoryPending || servicePending != 0 || TradeWindowActive || session.Snapshot.Hp <= 0
                    ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal;
                if (row.GeneralKind == 3)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        int nanoSlot = i;
                        if (session.Snapshot.NanoSlots.Count <= i || session.Snapshot.NanoSlots[i] <= 0) continue;
                        string name = GameplayUiCatalog.Load().Nano(session.Snapshot.NanoSlots[i], language)?.Name ?? "Nano " + (i + 1);
                        evt.menu.AppendAction((LocalizationCatalog.Lookup("ui.item_use.use", language)) + name, action => _ = UseInventoryItem(index, nanoSlot), status);
                    }
                }
                else evt.menu.AppendAction(LocalizationCatalog.Lookup("ui.item_use.use_2", language), action => _ = UseInventoryItem(index, 0), status);
            }));
        }
        async Task UseInventoryItem(int slot, int nanoSlot, int[] preset = null)
        {
            if (itemUsePending || (preset == null ? useInventoryItem == null : summonPreset == null)) return;
            pendingItemReply = preset == null ? ProtocolItemUse.Success : ProtocolItemUse.PresetApplied;
            itemUseDeadline = Time.unscaledTime + 10;
            try
            {
                if (preset == null) await useInventoryItem(slot, nanoSlot);
                else await summonPreset(slot, preset);
            }
            catch (Exception error) { pendingItemReply = 0; if (!disposed) Error?.Invoke(error.Message); }
        }
        public void TickItemUse()
        {
            if (!itemUsePending || Time.unscaledTime < itemUseDeadline) return;
            // Preset replies have no request ID. Keep the pending operation until the
            // shard answers so a late reply cannot confirm a second use.
            if (pendingItemReply == ProtocolItemUse.PresetApplied) itemUseDeadline = float.PositiveInfinity;
            else pendingItemReply = 0;
            Error?.Invoke(LocalizationCatalog.Lookup("ui.item_use.the_server_did_not_confirm_item_use", language));
        }
        int openingChest = -1;
        VisualElement chestDetail;
        bool CanOpenChest => CanEditInventory && serviceClient != null && openingChest < 0 &&
            PersonalInventoryOpen && prompt == null;

        internal async Task OpenInventoryChest(int slot, VisualElement detail = null)
        {
            if (!CanOpenChest) return;
            var item = ItemAt(ItemContainer.Inventory, slot);
            if (item.ItemType != 9 || item.IsEmpty || !item.MetadataComplete) return;
            openingChest = slot;
            chestDetail = detail;
            inventoryPending = true; inventoryDeadline = Time.unscaledTime + 10;
            try
            {
                await serviceClient.OpenChestAsync(slot, new EquipmentItem {
                    ItemType = item.ItemType, ItemId = item.ItemId, Option = item.Option, TimeLimit = item.TimeLimit
                }, serviceToken);
            }
            catch (Exception error)
            {
                openingChest = -1; chestDetail = null; inventoryPending = false;
                if (!disposed) Error?.Invoke(error.Message);
            }
        }

        public void ReceiveItemUse(ProtocolFrame frame)
        {
            if (frame.PacketType == ProtocolItemUse.ChestOpened || frame.PacketType == ProtocolItemUse.ChestFailed)
            {
                bool success = frame.PacketType == ProtocolItemUse.ChestOpened;
                Protocol0104.RequireSize(frame.Payload, success ? 4 : 8);
                if (openingChest < 0 || openingChest != Protocol0104.Read32(frame.Payload, 0)) return;
                bool sameDetail = chestDetail != null && ReferenceEquals(ActiveInventoryDetail, chestDetail);
                openingChest = -1; chestDetail = null; inventoryPending = false;
                if (success)
                {
                    if (sameDetail) CloseInventoryDetail(cancelled: false);
                    playSound?.Invoke("treasure_chest_open");
                }
                else Error?.Invoke(T("ui.item_use.unable_to_open_this_crate"));
                return;
            }
            if (frame.PacketType is ProtocolItemUse.PresetApplied or ProtocolItemUse.PresetFailed)
            {
                if (pendingItemReply != ProtocolItemUse.PresetApplied) return;
                pendingItemReply = 0;
                if (frame.PacketType == ProtocolItemUse.PresetApplied) playSound?.Invoke("nano_equipped");
                else Error?.Invoke(T("ui.item_use.this_item_cannot_be_used_now"));
                return;
            }
            if (!ProtocolItemUse.TryDecode(frame, out var value) || (!value.Own && !value.Failed)) return;
            if (pendingItemReply == ProtocolItemUse.Success) pendingItemReply = 0;
            if (value.Failed) Error?.Invoke(LocalizationCatalog.Lookup("ui.item_use.this_item_cannot_be_used_now", language));
        }
    }
}
