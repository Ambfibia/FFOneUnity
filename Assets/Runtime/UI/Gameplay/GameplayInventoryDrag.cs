using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        readonly Dictionary<VisualElement, (ItemContainer container, int slot)> itemSlots = new();
        Func<ItemContainer, int, ItemContainer, int, Task> moveItem;
        public Func<int, Task> DeleteItem { private get; set; }
        int deletingSlot = -1;
        (ItemContainer container, int slot)? dragSource;
        Button dragOwner;
        int dragPointer;
        Vector2 dragStart;
        Image dragImage;
        bool inventoryPending;
        float inventoryDeadline;
        (ItemContainer from, int fromSlot, ItemContainer to, int toSlot)? pendingMove;
        internal bool WeaponChangePending => pendingMove is { } move &&
            (move.from == ItemContainer.Equipment && move.fromSlot == 0 || move.to == ItemContainer.Equipment && move.toSlot == 0);

        public void SetItemMover(Func<ItemContainer, int, ItemContainer, int, Task> mover) => moveItem = mover;

        bool CanStartDrag(ItemContainer container, int index)
        {
            if (dragOwner != null || disposed || interactionSuspended || prompt != null || MailBusy || TravelBusy ||
                VehicleBusy || inventoryPending || servicePending != 0 || serviceClosing || ItemAt(container, index).IsEmpty) return false;
            // Trade sends an offer and leaves the inventory untouched until settlement.
            if (Windows.Current == GameplayWindow.Trade) return CanOfferItem(container, index);
            return moveItem != null;
        }

        void BindItemDrag(Button slot, ItemContainer container, int index, Image icon = null)
        {
            itemSlots[slot] = (container, index);
            icon ??= slot.Q<Image>();
            BindItemUse(slot, container, index);
            slot.RegisterCallback<NavigationSubmitEvent>(evt => {
                if (ShowInventoryItem(slot, container, index)) evt.StopPropagation();
            }, TrickleDown.TrickleDown);
            slot.RegisterCallback<PointerDownEvent>(evt => {
                if (evt.button != 0 || !CanStartDrag(container, index)) return;
                if (container != ItemContainer.Bank && !PersonalInventoryOpen) playSound?.Invoke("button");
                dragSource = (container, index); dragOwner = slot; dragPointer = evt.pointerId; dragStart = evt.position;
                slot.CapturePointer(evt.pointerId);
            }, TrickleDown.TrickleDown);
            slot.RegisterCallback<PointerMoveEvent>(evt => {
                if (dragOwner != slot || evt.pointerId != dragPointer || !dragSource.HasValue) return;
                if (dragImage == null && Vector2.Distance(dragStart, evt.position) < 4) return;
                if (dragImage == null)
                {
                    if (PersonalInventoryOpen) playSound?.Invoke("button");
                    SetItemDragFeedback(slot, ItemAt(container, index));
                }
                UpdateItemDragPreview(slot, icon, evt.position);
            }, TrickleDown.TrickleDown);
            slot.RegisterCallback<PointerUpEvent>(evt => {
                if (dragOwner != slot || evt.pointerId != dragPointer || evt.button != 0 || !dragSource.HasValue) return;
                var from = dragSource.Value;
                bool dragged = dragImage != null || Vector2.Distance(dragStart, evt.position) >= 4;
                VisualElement target = parent.panel?.Pick(evt.position);
                CancelItemDrag();
                if (!dragged) { ShowInventoryItem(slot, container, index); return; }
                if (TryTradeDrop(target, from.container, from.slot)) return;
                var trash = Windows.View?.Q<Button>(className: "inventory-trash");
                if (from.container == ItemContainer.Inventory && trash?.enabledInHierarchy == true && (target == trash || (target != null && trash.Contains(target))))
                { ConfirmInventoryDelete(from.slot); return; }
                while (target != null && !itemSlots.ContainsKey(target)) target = target.parent;
                if (target != null)
                {
                    var to = itemSlots[target];
                    _ = RequestItemMove(from.container, from.slot, to.container, to.slot);
                }
            }, TrickleDown.TrickleDown);
            slot.RegisterCallback<PointerCancelEvent>(evt => {
                if (dragOwner == slot && evt.pointerId == dragPointer) CancelItemDrag();
            }, TrickleDown.TrickleDown);
            slot.RegisterCallback<PointerCaptureOutEvent>(evt => {
                if (dragOwner == slot && evt.pointerId == dragPointer) CancelItemDrag();
            });
        }

        GameplayItemState ItemAt(ItemContainer container, int index) => session.Items(container)[index];

        bool CanEditInventory => !disposed && !interactionSuspended && !inventoryPending && !itemUsePending &&
            !MailBusy && !TravelBusy && !VehicleBusy && !TradeWindowActive && servicePending == 0 && !serviceClosing && !serviceFaulted;

        bool CanDeleteItem => DeleteItem != null && CanEditInventory &&
            (PersonalInventoryOpen || Windows.Current == GameplayWindow.Service);

        internal void ConfirmInventoryDelete(int index)
        {
            if (!CanDeleteItem || prompt != null || index < 0 || index >= session.Snapshot.Inventory.Count) return;
            var expected = ItemAt(ItemContainer.Inventory, index);
            if (expected.IsEmpty || !expected.MetadataComplete) return;
            var window = Windows.View; long owner = session.Snapshot.CharacterUid;
            var item = GameplayUiCatalog.Load().Item(expected, language);
            ShowPrompt(LocalizationCatalog.Lookup("ui.inventory.popup.confirm_delete", language), "", null, async _ => {
                if (!CanDeleteItem || Windows.View != window || session.Snapshot.CharacterUid != owner || !expected.Equals(ItemAt(ItemContainer.Inventory, index))) return;
                deletingSlot = index; inventoryPending = true; inventoryDeadline = Time.unscaledTime + 10;
                try { await DeleteItem(index); }
                catch { deletingSlot = -1; inventoryPending = false; throw; }
            }, null, item?.IconAddress, deleteItem: true, quantity: expected.ItemType == 7 ? expected.Quantity : 0);
        }

        public async Task RequestItemMove(ItemContainer from, int fromSlot, ItemContainer to, int toSlot)
        {
            if (disposed || interactionSuspended || prompt != null || MailBusy || TravelBusy || VehicleBusy || moveItem == null || inventoryPending || servicePending != 0 || serviceClosing || serviceFaulted || TradeWindowActive || from == to && fromSlot == toSlot) return;
            if ((from == ItemContainer.Bank || to == ItemContainer.Bank) && (!serviceBank || session.Snapshot.BankNumber < 0)) return;
            ProtocolInventory.ValidateSlot(from, fromSlot); ProtocolInventory.ValidateSlot(to, toSlot);
            var first = ItemAt(from, fromSlot); var second = ItemAt(to, toSlot);
            if (first.IsEmpty || !ProtocolInventory.Fits(to, toSlot, first.ItemType, first.ItemId) ||
                !ProtocolInventory.Fits(from, fromSlot, second.ItemType, second.ItemId)) return;
            bool Blocked(ItemContainer destination, GameplayItemState item) => destination == ItemContainer.Equipment &&
                item.AppearanceId != 0 && GameplayUiCatalog.Load().Item(item, language)?.UnavailableTo(session.Snapshot) != false;
            if (Blocked(to, first) || Blocked(from, second)) return;
            inventoryPending = true;
            pendingMove = (from, fromSlot, to, toSlot);
            inventoryDeadline = Time.unscaledTime + 10;
            try { await moveItem(from, fromSlot, to, toSlot); }
            catch (Exception error)
            {
                inventoryPending = false; pendingMove = null;
                if (!disposed) Error?.Invoke(error.Message);
            }
        }

        public void ReceiveInventory(ProtocolFrame frame)
        {
            if (!ProtocolInventory.TryDecode(frame, out var update)) return;
            // TASK_STOP can clear several quest counters with the same reply ID.
            // These packets never settle a player's pending inventory deletion.
            if (update.Kind == InventoryUpdateKind.Delete && update.FromContainer == ItemContainer.Quest)
            {
                session.ApplyFrame(frame);
                return;
            }
            if (update.Kind == InventoryUpdateKind.Delete && update.FromSlot != deletingSlot) throw new ProtocolException("Item deletion reply does not match the requested slot.");
            var before = session.Snapshot;
            if (!session.ApplyFrame(frame)) return;
            if (update.Kind == InventoryUpdateKind.Delete) { deletingSlot = -1; inventoryPending = false; RefreshService(); }
            if (update.Kind != InventoryUpdateKind.Move) return;
            if (pendingMove.HasValue)
            {
                var pending = pendingMove.Value;
                if (update.FromContainer == pending.from && update.FromSlot == pending.fromSlot &&
                    update.ToContainer == pending.to && update.ToSlot == pending.toSlot)
                { pendingMove = null; inventoryPending = false; RefreshService(); }
            }

            // A rejected equip can echo both unchanged slots in the normal move reply.
            if (update.FromContainer == ItemContainer.Equipment || update.ToContainer == ItemContainer.Equipment)
            {
                int equipped = update.FromContainer == ItemContainer.Equipment ? update.FromSlot : update.ToSlot;
                if (before.Equipment[equipped].Equals(session.Snapshot.Equipment[equipped])) return;
            }

            // GameFrame.ReceivePacket uses the equipment slot on the move reply, including
            // the reserve weapon. Equipping a vehicle has no cue until mounting it.
            if (update.FromContainer == ItemContainer.Inventory && update.ToContainer == ItemContainer.Equipment && update.ToSlot != 8)
                playSound?.Invoke(update.ToSlot is 0 or 7 ? "weapon_equipped" : "clothing_equipped");
            else if (update.FromContainer == ItemContainer.Equipment && update.ToContainer == ItemContainer.Inventory)
                playSound?.Invoke(update.FromSlot is 0 or 7 ? "weapon_unequipped" : "clothing_unequipped");
        }

        void TickInventory()
        {
            if (!inventoryPending || Time.unscaledTime < inventoryDeadline) return;
            if (openingChest >= 0)
            {
                inventoryDeadline = float.PositiveInfinity;
                Error?.Invoke(T("Crate opening is awaiting the server. Re-enter the world to synchronize.", "Открытие ящика ожидает сервера. Войдите в мир заново для синхронизации."));
                return;
            }
            if (deletingSlot >= 0)
            {
                inventoryDeadline = float.PositiveInfinity;
                Error?.Invoke(T("Item deletion is awaiting the server. Re-enter the world to synchronize.", "Удаление ожидает ответа сервера. Войдите в мир заново для синхронизации."));
                return;
            }
            inventoryPending = false; pendingMove = null;
            Error?.Invoke(language == "ru" ? "Сервер не подтвердил перемещение предмета." : "The server did not confirm the item move.");
        }

        void UpdateItemDragPreview(Button slot, Image icon, Vector2 position)
        {
            var host = layers.Host(UiLayer.Notification);
            var point = host.WorldToLocal(position);
            if (dragImage == null)
            {
                dragImage = new Image { name = "inventory-drag-preview", pickingMode = PickingMode.Ignore, image = icon?.image };
                dragImage.AddToClassList("inventory-drag-preview");
                host.Add(dragImage);
                AnimateItemDrag(dragImage, host.WorldToLocal(slot.worldBound).width / slot.layout.width);
            }
            dragImage.style.translate = new Translate(point.x, point.y);
        }

        static void AnimateItemDrag(Image preview, float scale)
        {
            // InventoryManagerScript.DragZoom uses Mathfx.Berp for size. Keep the cursor
            // synchronized with the drop target even during the initial overshoot.
            float started = Time.unscaledTime;
            float progress = 0;
            void UpdatePreview()
            {
                progress = Mathf.Clamp01((Time.unscaledTime - started) / .3f);
                float remaining = 1 - progress;
                float phase = Mathf.PI * progress * (.2f + 2.5f * progress * progress * progress);
                float bounce = (Mathf.Sin(phase) * Mathf.Pow(remaining, 2.2f) + progress) * (1 + 1.2f * remaining);
                float zoom = scale * (1 + .25f * bounce);
                preview.style.scale = new Scale(new Vector3(zoom, zoom, 1));
                preview.style.unityBackgroundImageTintColor = new Color(1, 1, 1, Mathf.Lerp(.1f, .4f, progress));
            }
            UpdatePreview();
            preview.schedule.Execute(UpdatePreview).Every(16).Until(() => progress >= 1);
        }

        void SetItemDragFeedback(Button source, GameplayItemState item)
        {
            source.AddToClassList("inventory-drag-source");
            if (Windows.Current == GameplayWindow.Trade) return;
            foreach (var pair in itemSlots)
            {
                var (container, index) = pair.Value;
                // The bag dims empty cells and the equipment panel overlays both weapon slots.
                bool target = container == ItemContainer.Inventory && ItemAt(container, index).IsEmpty ||
                    container == ItemContainer.Equipment && ProtocolInventory.Fits(container, index, item.ItemType, item.ItemId);
                pair.Key.EnableInClassList("inventory-drop-target", target);
            }
        }

        void CancelItemDrag()
        {
            var owner = dragOwner;
            dragOwner = null; dragSource = null;
            if (dragImage != null)
            {
                owner?.RemoveFromClassList("inventory-drag-source");
                foreach (var slot in itemSlots.Keys) slot.RemoveFromClassList("inventory-drop-target");
            }
            if (owner != null && owner.HasPointerCapture(dragPointer)) owner.ReleasePointer(dragPointer);
            dragImage?.RemoveFromHierarchy(); dragImage = null;
        }

        void RefreshInventoryItems()
        {
            var root = Windows.View;
            if (Windows.Current != GameplayWindow.Inventory && Windows.Current != GameplayWindow.Nanos && Windows.Current != GameplayWindow.Trade && Windows.Current != GameplayWindow.Service) return;
            var slots = FindInventorySlots(root);
            if (slots == null) return;
            var catalog = GameplayUiCatalog.Load();
            foreach (var item in session.Snapshot.Inventory) BindItem(slots.Bag[item.Slot], item, catalog, ItemContainer.Inventory, true);
            foreach (var item in session.Snapshot.Equipment) BindItem(slots.Equipment[item.Slot], item, catalog, ItemContainer.Equipment, true);
            RefreshService();
        }
    }
}
