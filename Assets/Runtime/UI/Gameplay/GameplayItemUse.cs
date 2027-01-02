using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Gameplay;
using FFOne.Network;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        bool itemUsePending => session.Inventory.UsePending;

        bool CanUseNanoTool(GameplayItemState item) => PersonalInventoryOpen && stationRequest == null && CanEditInventory &&
            !InventoryDeleteMode && prompt == null && gameGuide == null && dragOwner == null && session.Inventory.CanUseNanoTool(item);

        bool CanUseVoucher(GameplayItemState item) => PersonalInventoryOpen && CanEditInventory && !InventoryDeleteMode &&
            prompt == null && gameGuide == null && dragOwner == null && session.Snapshot.Hp > 0 &&
            session.Inventory.Target(item) == ItemTarget.Player && !session.Inventory.VoucherActive(item);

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
            if (source.container == ItemContainer.Inventory && InventoryActions.IsVoucher(item))
            {
                if (CanUseVoucher(item)) _ = RunInventoryAction(session.Inventory.UseAsync(item, 0));
                return;
            }
            if (source.container == ItemContainer.Inventory && InventoryActions.IsNanoTool(item) && slot is Button opener)
            {
                PickNanoToolTarget(opener, item);
                return;
            }
            if (item.ItemType == 9 && session.Inventory.SupportsChests)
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
            if (item.IsEmpty || InventoryActions.EquipmentSlot(item.ItemType) < 0) return false;
            var target = session.Inventory.EquipmentDestination(container, item);
            if (target.slot >= 0) _ = RequestItemMove(container, index, target.container, target.slot);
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
                    if (container == ItemContainer.Inventory && item.ItemType == 9 && session.Inventory.SupportsChests)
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
                if (item.ItemType == 9 && !evt.shiftKey && PersonalInventoryOpen && session.Inventory.SupportsChests) return;
                if (session.Inventory.CanDelete && item.MetadataComplete && Windows.Current != GameplayWindow.Trade && Windows.Current != GameplayWindow.Mail)
                    evt.menu.AppendAction(T("ui.item_use.delete"), action =>
                        {
                            if (Windows.View?.Contains(slot) == true && item.Equals(ItemAt(container, index)))
                                ConfirmInventoryDelete(index);
                        },
                        CanDeleteItem && prompt == null ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
                if (InventoryActions.IsNanoTool(item) && PersonalInventoryOpen)
                {
                    evt.menu.AppendAction(T("ui.item_use.use_2"), _ => PickNanoToolTarget(slot, item),
                        CanUseNanoTool(item) ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
                    return;
                }
                var target = session.Inventory.Target(item);
                if (target == ItemTarget.None) return;
                var status = interactionSuspended || prompt != null || itemUsePending || inventoryPending || servicePending != 0 ||
                    TradeWindowActive || session.Snapshot.Hp <= 0 || session.Inventory.VoucherActive(item)
                    ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal;
                if (target == ItemTarget.Nano)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        int nanoSlot = i;
                        if (session.Snapshot.NanoSlots.Count <= i || session.Snapshot.NanoSlots[i] <= 0) continue;
                        string name = GameplayUiCatalog.Load().Nano(session.Snapshot.NanoSlots[i], language)?.Name ?? "Nano " + (i + 1);
                        evt.menu.AppendAction((LocalizationCatalog.Lookup("ui.item_use.use", language)) + name, action => _ = RunInventoryAction(session.Inventory.UseAsync(item, nanoSlot)), status);
                    }
                }
                else evt.menu.AppendAction(LocalizationCatalog.Lookup("ui.item_use.use_2", language), action => _ = RunInventoryAction(session.Inventory.UseAsync(item, 0)), status);
            }));
        }

        VisualElement chestDetail;
        bool CanOpenChest => CanEditInventory && session.Inventory.SupportsChests && PersonalInventoryOpen && prompt == null;

        internal Task OpenInventoryChest(int slot, VisualElement detail = null)
        {
            if (!CanOpenChest) return Task.CompletedTask;
            chestDetail = detail;
            return RunInventoryAction(session.Inventory.OpenChestAsync(ItemAt(ItemContainer.Inventory, slot)));
        }
    }
}
