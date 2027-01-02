using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FFOne.Gameplay;
using FFOne.Network;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        readonly Dictionary<VisualElement, (ItemContainer container, int slot)> itemSlots = new();
        int deletePromptFrame = -1;
        (ItemContainer container, GameplayItemState item, long owner, VisualElement frame)? padMove;
        (ItemContainer container, int slot)? dragSource;
        Button dragOwner;
        int dragPointer;
        Vector2 dragStart;
        Image dragImage;
        bool inventoryPending => session.Inventory.Pending;
        internal bool WeaponChangePending => session.Inventory.WeaponChangePending;

        internal bool BankInventoryOpen => Windows.Current == GameplayWindow.Service && serviceBank &&
            ServiceCanAct && session.Snapshot.BankNumber >= 0;

        internal bool PadInventoryOpen => (PersonalInventoryOpen || BankInventoryOpen) &&
            !Windows.View.ClassListContains("inventory-show-nanos");

        internal void MovePadItem(VisualElement slot)
        {
            if (!PadInventoryOpen || InventoryDeleteMode || !CanEditInventory || !session.Inventory.CanMove ||
                ActiveInventoryDetail != null || prompt != null || gameGuide != null || dragOwner != null ||
                slot == null || !slot.enabledInHierarchy || !itemSlots.TryGetValue(slot, out var target) ||
                !Windows.View.Contains(slot) || slot.panel?.GetCapturingElement(PointerId.mousePointerId) != null) return;

            if (padMove is not { } source)
            {
                var item = ItemAt(target.container, target.slot);
                if (item.IsEmpty) return;
                var frame = ((InventorySlots)Windows.View.userData).MoveFrame;
                padMove = (target.container, item, session.Snapshot.CharacterUid, frame);
                AttachPadMoveFrame(slot, frame);
                playSound?.Invoke("button");
                return;
            }

            if (source.frame.parent == slot || !PadMoveValid())
            {
                CancelPadItemMove();
                return;
            }
            if (!session.Inventory.CanMoveTo(source.container, source.item.Slot, target.container, target.slot)) return;
            CancelPadItemMove();
            _ = RequestItemMove(source.container, source.item.Slot, target.container, target.slot);
        }

        static void AttachPadMoveFrame(VisualElement slot, VisualElement frame)
        {
            frame.parent?.RemoveFromClassList("inventory-move-source");
            slot.AddToClassList("inventory-move-source");
            slot.Add(frame);
        }

        bool PadMoveValid()
        {
            if (padMove is not { } source || source.owner != session.Snapshot.CharacterUid || !PadInventoryOpen) return false;
            var items = session.Items(source.container);
            return source.item.Slot < items.Count && source.item.Equals(items[source.item.Slot]) &&
                Windows.View.Contains(source.frame.parent);
        }

        internal void CancelPadItemMove()
        {
            if (padMove is not { } source) return;
            padMove = null;
            source.frame.parent?.RemoveFromClassList("inventory-move-source");
            source.frame.RemoveFromHierarchy();
        }

        bool CanStartDrag(ItemContainer container, int index)
        {
            if (InventoryDeleteMode) return container == ItemContainer.Inventory && CanDeleteInMode(index);
            if (dragOwner != null || disposed || interactionSuspended || prompt != null || MailBusy || TravelBusy ||
                VehicleBusy || itemUsePending || inventoryPending || servicePending != 0 || serviceClosing || ItemAt(container, index).IsEmpty) return false;
            return session.Inventory.CanMove;
        }

        void BindItemDrag(Button slot, ItemContainer container, int index, Image icon = null)
        {
            itemSlots[slot] = (container, index);
            icon ??= slot.Q<Image>();
            GameplayItemState pressedItem = default;
            long pressedOwner = 0;
            BindItemUse(slot, container, index);
            slot.RegisterCallback<NavigationSubmitEvent>(evt => {
                if (InventoryDeleteMode)
                {
                    evt.StopImmediatePropagation();
                    if (container == ItemContainer.Inventory && Windows.View.Contains(slot) && CanDeleteInMode(index))
                        _ = RequestInventoryDelete(ItemAt(container, index));
                    return;
                }
                if (ShowInventoryItem(slot, container, index)) evt.StopPropagation();
            }, TrickleDown.TrickleDown);
            slot.RegisterCallback<PointerDownEvent>(evt => {
                if (evt.button != 0 || !CanStartDrag(container, index)) return;
                if (container != ItemContainer.Bank && !PersonalInventoryOpen) playSound?.Invoke("button");
                pressedItem = ItemAt(container, index);
                pressedOwner = session.Snapshot.CharacterUid;
                dragSource = (container, index);
                dragOwner = slot; dragPointer = evt.pointerId; dragStart = evt.position;
                slot.CapturePointer(evt.pointerId);
            }, TrickleDown.TrickleDown);
            slot.RegisterCallback<PointerMoveEvent>(evt => {
                if (dragOwner != slot || evt.pointerId != dragPointer || !dragSource.HasValue) return;
                if (dragImage == null && Vector2.Distance(dragStart, evt.position) < 4) return;
                if (InventoryDeleteMode) { CancelItemDrag(); return; }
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
                if (pressedOwner != session.Snapshot.CharacterUid || !pressedItem.Equals(ItemAt(container, index))) return;
                if (InventoryDeleteMode)
                {
                    if (!dragged && slot.worldBound.Contains(evt.position) && CanDeleteInMode(index))
                        _ = RequestInventoryDelete(pressedItem);
                    return;
                }
                if (!dragged) { ShowInventoryItem(slot, container, index); return; }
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

        bool InventoryReady => !disposed && !interactionSuspended && !itemUsePending &&
            !MailBusy && !TravelBusy && !VehicleBusy && !TradeWindowActive && servicePending == 0 && !serviceClosing && !serviceFaulted;

        bool CanEditInventory => InventoryReady && !inventoryPending;

        bool CanDeleteItem => session.Inventory.CanDelete && CanEditInventory &&
            (PersonalInventoryOpen || Windows.Current == GameplayWindow.Service);

        bool InventoryDeleteMode => PersonalInventoryOpen && Windows.View.userData is InventorySlots { DeleteOwner: not null };

        bool CanDeleteInMode(int index)
        {
            return InventoryReady && !WindowChangedThisFrame && dragOwner == null &&
                prompt == null && gameGuide == null && ActiveInventoryDetail == null &&
                ((InventorySlots)Windows.View.userData).DeleteOwner == session.Snapshot.CharacterUid &&
                session.Inventory.CanDeleteSlot(index);
        }

        void SetInventoryDeleteMode(VisualElement root, InventorySlots slots, long? owner)
        {
            CancelItemDrag();
            slots.DeleteOwner = owner;
            root.EnableInClassList("inventory-delete-mode", owner.HasValue);
        }

        void ToggleInventoryDeleteMode(VisualElement root, InventorySlots slots, Button trash)
        {
            if (!PersonalInventoryOpen || Windows.View != root || root.ClassListContains("inventory-show-nanos") ||
                prompt != null || gameGuide != null || slots.ActiveDetail != null || dragOwner != null) return;
            if (slots.DeleteOwner.HasValue)
            {
                SetInventoryDeleteMode(root, slots, null);
                return;
            }
            if (!CanDeleteItem) return;
            long owner = session.Snapshot.CharacterUid;
            ShowPrompt(InventoryText("popup.delete_mode_title"), InventoryText("popup.delete_mode_body"), null, _ =>
            {
                if (CanDeleteItem && Windows.View == root && session.Snapshot.CharacterUid == owner &&
                    !root.ClassListContains("inventory-show-nanos"))
                {
                    SetInventoryDeleteMode(root, slots, owner);
                    // Return pad focus to the toggle, never to an arbitrary item.
                    slots.DetailOpener = trash;
                }
                return Task.CompletedTask;
            }, null, confirmOnSubmit: true);
            prompt.View.AddToClassList("gameplay-prompt--destructive");
            TrackDeletePrompt();
        }

        void TrackDeletePrompt()
        {
            deletePromptFrame = Time.frameCount;
            prompt.View.RegisterCallback<NavigationSubmitEvent>(evt =>
            {
                if (deletePromptFrame == Time.frameCount) evt.StopImmediatePropagation();
            }, TrickleDown.TrickleDown);
            prompt.Closed += () =>
            {
                deletePromptFrame = -1;
                // The same Enter/Start must not toggle NanoCom or select a bag slot.
                lastWindowChangeFrame = Time.frameCount;
            };
        }

        internal void ConfirmInventoryDelete(int index)
        {
            if (!CanDeleteItem || InventoryDeleteMode || prompt != null || index < 0 || index >= session.Snapshot.Inventory.Count) return;
            var expected = ItemAt(ItemContainer.Inventory, index);
            if (expected.IsEmpty || !expected.MetadataComplete) return;
            var window = Windows.View; long owner = session.Snapshot.CharacterUid;
            var item = GameplayUiCatalog.Load().Item(expected, language);
            ShowPrompt(InventoryText("popup.confirm_delete"), "", null, _ =>
                CanDeleteItem && Windows.View == window && session.Snapshot.CharacterUid == owner &&
                    expected.Equals(ItemAt(ItemContainer.Inventory, index)) ? RequestInventoryDelete(expected) : Task.CompletedTask,
                null, item?.IconAddress, deleteItem: true, quantity: expected.ItemType == 7 ? expected.Quantity : 0,
                confirmOnSubmit: true);
            TrackDeletePrompt();
        }

        Task RequestInventoryDelete(GameplayItemState item)
        {
            var command = session.Inventory.DeleteAsync(item);
            FindInventorySlots(Windows.View)?.Bag[item.Slot].Button.EnableInClassList(
                "inventory-delete-pending", session.Inventory.Deleting(item.Slot));
            return RunInventoryAction(command);
        }

        internal bool CanRequestItemMove => !disposed && !interactionSuspended && prompt == null &&
            !MailBusy && !TravelBusy && !VehicleBusy && servicePending == 0 &&
            !serviceClosing && !serviceFaulted && !TradeWindowActive;

        public Task RequestItemMove(ItemContainer from, int fromSlot, ItemContainer to, int toSlot)
        {
            if (!CanRequestItemMove || !serviceBank && (from == ItemContainer.Bank || to == ItemContainer.Bank))
                return Task.CompletedTask;
            return RunInventoryAction(session.Inventory.MoveAsync(from, fromSlot, to, toSlot));
        }

        internal async Task RunInventoryAction(Task command)
        {
            try { await command; }
            catch (Exception error)
            {
                if (disposed) return;
                RefreshInventoryItems();
                Error?.Invoke(error.Message);
            }
        }

        void OnInventoryResult(InventoryResult result)
        {
            switch (result)
            {
                case InventoryResult.WeaponEquipped: playSound?.Invoke("weapon_equipped"); break;
                case InventoryResult.WeaponUnequipped: playSound?.Invoke("weapon_unequipped"); break;
                case InventoryResult.ClothingEquipped: playSound?.Invoke("clothing_equipped"); break;
                case InventoryResult.ClothingUnequipped: playSound?.Invoke("clothing_unequipped"); break;
                case InventoryResult.NanoChanged: playSound?.Invoke("nano_equipped"); break;
                case InventoryResult.ChestOpened:
                    if (chestDetail != null && ReferenceEquals(ActiveInventoryDetail, chestDetail))
                        CloseInventoryDetail(cancelled: false);
                    chestDetail = null;
                    playSound?.Invoke("treasure_chest_open");
                    break;
                case InventoryResult.ChestFailed:
                    chestDetail = null;
                    Error?.Invoke(T("ui.item_use.unable_to_open_this_crate"));
                    break;
                case InventoryResult.InvalidPreset: Error?.Invoke(T("ui.preset.invalid")); break;
                case InventoryResult.MissingNano: Error?.Invoke(T("ui.nano_converter.summon")); break;
                case InventoryResult.UseFailed: Error?.Invoke(T("ui.item_use.this_item_cannot_be_used_now")); break;
                case InventoryResult.UseTimeout: Error?.Invoke(T("ui.item_use.the_server_did_not_confirm_item_use")); break;
                case InventoryResult.DeleteTimeout: Error?.Invoke(T("ui.inventory_drag.item_deletion_is_awaiting_the_server_re")); break;
                case InventoryResult.ChestTimeout: Error?.Invoke(T("ui.inventory_drag.crate_opening_is_awaiting_the_server_re")); break;
                case InventoryResult.CombinationTimeout: FaultTravel(T("ui.travel.no_acknowledgement")); break;
                case InventoryResult.MoveTimeout: Error?.Invoke(T("ui.inventory_drag.the_server_did_not_confirm_the_item")); break;
            }
        }

        void TickInventory()
        {
            if (deletePromptFrame >= 0 && deletePromptFrame != Time.frameCount && prompt?.View.enabledInHierarchy == true &&
                UnityEngine.InputSystem.Gamepad.current?.startButton.wasPressedThisFrame == true)
            {
                using var submit = NavigationSubmitEvent.GetPooled();
                submit.target = prompt.View;
                prompt.View.SendEvent(submit);
            }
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
            CancelPadItemMove();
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
            if (padMove.HasValue && !PadMoveValid()) CancelPadItemMove();
            var root = Windows.View;
            if (Windows.Current != GameplayWindow.Inventory && Windows.Current != GameplayWindow.Nanos && Windows.Current != GameplayWindow.Trade && Windows.Current != GameplayWindow.Service) return;
            var slots = FindInventorySlots(root);
            if (slots == null) return;
            var catalog = GameplayUiCatalog.Load();
            foreach (var item in session.Snapshot.Inventory)
                BindItem(slots.Bag[item.Slot], item, catalog, ItemContainer.Inventory, Windows.Current != GameplayWindow.Trade);
            if (slots.Equipment.Length > 0)
                foreach (var item in session.Snapshot.Equipment)
                    BindItem(slots.Equipment[item.Slot], item, catalog, ItemContainer.Equipment, true);
            RefreshService();
        }
    }
}
