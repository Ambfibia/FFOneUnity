using System;
using System.Collections.Generic;
using FFOne.Content;
using FFOne.Gameplay;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        static readonly int[] EquipmentKinds = { 4, 5, 6, 1, 2, 3, 0, 7, 10 };

        sealed class InventorySlotView
        {
            public readonly Button Button;
            public readonly Image Icon;
            public readonly Label Count, Caption;

            public InventorySlotView(VisualTreeAsset template, string id, string mode)
            {
                Button = FFView.InstantiateRoot<Button>(template);
                Button.name = id;
                Button.AddToClassList(mode);
                Icon = FFView.RequireClass<Image>(Button, "inventory-item-image");
                Count = FFView.RequireClass<Label>(Button, "inventory-item-count");
                Caption = FFView.RequireClass<Label>(Button, "inventory-item-caption");
                Icon.name = id + "-image";
                Count.name = id + "-count";
            }
        }

        sealed class InventorySlots
        {
            public readonly InventorySlotView[] Bag = new InventorySlotView[50];
            public readonly InventorySlotView[] Equipment;
            public readonly List<InventoryNanoSlot> Nanos = new();
            public readonly VisualElement Cabinet, NanoContainer, MoveFrame;
            public System.Action RebuildNanoGroups;
            public readonly VisualElement ItemDetail;
            public VisualElement PrimaryCard, ComparisonCard;
            public VisualElement ActiveDetail;
            public Button DetailOpener;
            public Action RefreshUseAction;
            public long? DeleteOwner;

            public InventorySlots(VisualElement root, bool hasEquipment)
            {
                Equipment = hasEquipment ? new InventorySlotView[EquipmentKinds.Length] : Array.Empty<InventorySlotView>();
                Cabinet = FFView.RequireClass<VisualElement>(root, "inventory-stuff");
                MoveFrame = FFView.RequireClass<VisualElement>(Cabinet, "inventory-move-frame");
                MoveFrame.RemoveFromHierarchy();
                NanoContainer = FFView.RequireClass<VisualElement>(Cabinet, "nano-inventory-slots");
                ItemDetail = root.Q(className: "inventory-item-detail");
            }
        }

        static InventorySlots FindInventorySlots(VisualElement root) =>
            (root?.ClassListContains("inventory-screen") == true ? root : root?.Q(className: "inventory-screen"))?.userData as InventorySlots;

        Button InventoryBagSlot(VisualElement root, int index) => FindInventorySlots(root).Bag[index].Button;

        internal static Button EmbeddedBagTarget(VisualElement root, out VisualElement cabinet)
        {
            cabinet = null;
            if (!root.ClassListContains("inventory-embedded") || root.userData is not InventorySlots slots) return null;
            cabinet = slots.Cabinet;
            Button first = null;
            foreach (var slot in slots.Bag)
            {
                if (!slot.Button.enabledInHierarchy || !slot.Button.focusable) continue;
                if (slot.Button.ClassListContains("inventory-item-occupied")) return slot.Button;
                first ??= slot.Button;
            }
            return first;
        }

        // The Nano Book shortcut opens the same cabinet on a different initial page.
        bool PersonalInventoryOpen => (Windows.Current is GameplayWindow.Inventory or GameplayWindow.Nanos) &&
            StationRoot == null;

        void BindInventory(VisualElement root) => BindInventory(root, false);

        void BindInventory(VisualElement root, bool showNanos, Action close = null, bool readOnly = false)
        {
            var slotTemplate = FFView.LoadTemplate("ui/views/Retrobution/InventoryItemSlot");
            var equipment = root.Q(className: "equipment-panel");
            var slots = new InventorySlots(root, equipment != null);
            root.userData = slots;
            // Service windows own the close action and expose only the equipment page.
            root.EnableInClassList("inventory-embedded", close != null);
            var bag = FFView.RequireClass<VisualElement>(root, "inventory-slots");
            var catalog = GameplayUiCatalog.Load();
            for (int i = 0; i < slots.Bag.Length; i++)
            {
                var slot = slots.Bag[i] = new InventorySlotView(slotTemplate, "inventory-slot-" + i, "inventory-bag-slot");
                bag.Add(slot.Button);
                if (i < session.Snapshot.Inventory.Count)
                    BindItem(slot, session.Snapshot.Inventory[i], catalog, FFOne.Network.ItemContainer.Inventory, !readOnly);
            }

            for (int i = 0; i < slots.Equipment.Length; i++)
            {
                int kind = EquipmentKinds[i];
                int index = kind == 10 ? 8 : kind;
                var id = "equipment-type-" + kind;
                var slot = slots.Equipment[index] = new InventorySlotView(slotTemplate, id, "inventory-equipment-slot");
                slot.Button.AddToClassList(id);
                slot.Caption.text = InventoryText("slot." + i);
                // Match the original draw order: the battery panels sit over equipment.
                equipment.Insert(i + 1, slot.Button);
                if (index < session.Snapshot.Equipment.Count)
                    BindItem(slot, session.Snapshot.Equipment[index], catalog, FFOne.Network.ItemContainer.Equipment, !readOnly);
            }

            var closeButton = FFView.RequireClass<Button>(root, "inventory-close");
            closeButton.clicked += close ?? (() => Windows.Close());
            var trash = FFView.RequireClass<Button>(root, "inventory-trash");
            if (close == null && !readOnly)
            {
                var caption = FFView.RequireClass<Label>(root, "inventory-delete-caption");
                caption.text = InventoryText("delete_mode");
                FFWidgets.AutoFit(caption);
                trash.tooltip = caption.text;
                trash.clicked += () => ToggleInventoryDeleteMode(root, slots, trash);
            }
            var equipmentTab = FFView.RequireClass<Button>(root, "inventory-equipment-tab");
            var nanoTab = FFView.RequireClass<Button>(root, "inventory-nanos-tab");
            BindTabArtwork(equipmentTab, FFView.RequireClass<VisualElement>(root, "inventory-inactive-equipment"));
            BindTabArtwork(nanoTab, FFView.RequireClass<VisualElement>(root, "inventory-inactive-nanos"));
            FFView.RequireClass<Label>(equipmentTab, "inventory-equipment-caption").SetCopy(T("ui.inventory.caption.equipment"));
            FFView.RequireClass<Label>(nanoTab, "inventory-nanos-caption").SetCopy(T("ui.inventory.caption.nanos"));
            if (equipment != null)
            {
                FFView.RequireClass<Label>(equipment, "equipment-title-caption").SetCopy(T("ui.inventory.caption.equipped"));
                FFView.RequireClass<Label>(equipment, "boost-caption").text = T("ui.inventory_presentation.boosts");
                FFView.RequireClass<Label>(equipment, "potion-caption").text = T("ui.inventory_presentation.potions");
            }

            bool nanoSelected = showNanos;
            void Tab(bool nano)
            {
                if (nano != nanoSelected)
                {
                    SetInventoryDeleteMode(root, slots, null);
                    slots.DetailOpener = null;
                    playSound?.Invoke("tab_click01");
                    if (nano) CheckFirstUse(40);
                }
                nanoSelected = nano;
                trash.SetEnabled(!nano && !readOnly && session.Inventory.CanDelete);
                root.EnableInClassList("inventory-show-nanos", nano);
                equipmentTab.EnableInClassList("inventory-tab-selected", !nano);
                nanoTab.EnableInClassList("inventory-tab-selected", nano);
                if (nano) RefreshNanoCollection(root);
            }

            FFView.RequireClass<Button>(root, "inventory-help").clicked += () =>
            {
                playSound?.Invoke("button");
                OpenGuide(Windows.Current switch
                {
                    GameplayWindow.Trade => 34,
                    GameplayWindow.Mail => 11,
                    GameplayWindow.Service => serviceBank ? 3 : 24,
                    GameplayWindow.Travel when crocView => 67,
                    _ => nanoSelected ? 3 : 1
                });
            };
            equipmentTab.clicked += () => Tab(false);
            nanoTab.clicked += () => Tab(true);
            BuildInventoryPresentation(root, readOnly);
            RefreshInventoryPresentation(root);
            Tab(showNanos);
        }

        // The inactive texture is drawn before the frame, outside its button's subtree.
        static void BindTabArtwork(Button tab, VisualElement artwork)
        {
            tab.RegisterCallback<PointerEnterEvent>(_ => artwork.AddToClassList("inventory-tab-over"));
            tab.RegisterCallback<PointerLeaveEvent>(_ => artwork.RemoveFromClassList("inventory-tab-over"));
        }

        string InventoryText(string key) => LocalizationCatalog.Lookup("ui.inventory." + key, language);

        internal VisualElement ActiveInventoryDetail => (Windows.View?.userData as InventorySlots)?.ActiveDetail;

        internal VisualElement TakeDetailFocus(VisualElement scope)
        {
            // A prompt or first-use guide can take focus before the inventory becomes interactive again.
            if (scope != Windows.View || scope?.userData is not InventorySlots slots || slots.ActiveDetail != null ||
                slots.DetailOpener == null || !scope.enabledInHierarchy) return null;
            var opener = slots.DetailOpener;
            slots.DetailOpener = null;
            return opener.enabledInHierarchy && scope.Contains(opener) ? opener : null;
        }

        bool CloseInventoryDetail(bool cancelled = true)
        {
            if (Windows.View?.userData is not InventorySlots slots || slots.ActiveDetail == null) return false;
            var detail = slots.ActiveDetail;
            bool restoreFocus = detail.focusController?.focusedElement is Button focused && detail.Contains(focused);
            slots.ActiveDetail = null;
            if (detail == slots.ItemDetail)
            {
                if (cancelled) playSound?.Invoke("button");
                // The next item reuses this card. A late reply must not dismiss its new contents.
                chestDetail = null;
                slots.RefreshUseAction = null;
                detail.RemoveFromClassList("inventory-item-detail--open");
                detail.userData = null;
            }
            else { detail.RemoveFromHierarchy(); selectedStationNano = 0; }
            if (restoreFocus) slots.DetailOpener?.Focus();
            return true;
        }

        VisualElement CreateItemCard(InventorySlots slots, bool comparison)
        {
            var detail = slots.ItemDetail;
            var host = FFView.RequireClass<VisualElement>(detail, comparison ? "inventory-detail-comparison" : "inventory-detail-primary");
            var card = FFView.InstantiateRoot("ui/views/Retrobution/InventoryItemDetail");
            host.Add(card);
            FFView.RequireClass<Label>(card, "inventory-detail-equipped").text =
                LocalizedText.Transform(InventoryText("equipped"), value => value.Trim());
            var close = FFView.RequireClass<Button>(card, "inventory-detail-close");
            if (comparison)
            {
                var closePrimary = FFView.RequireClass<Button>(slots.PrimaryCard, "inventory-detail-close");
                close.clicked += () =>
                {
                    playSound?.Invoke("button");
                    bool transferFocus = close.focusController?.focusedElement == close;
                    detail.RemoveFromClassList("inventory-item-detail--compare");
                    if (transferFocus) closePrimary.Focus();
                };
                return host;
            }

            close.clicked += () => CloseInventoryDetail();
            foreach (string role in new[] { "inventory-detail-action", "inventory-detail-secondary", "inventory-detail-trash" })
            {
                var button = FFView.RequireClass<Button>(card, role);
                button.clicked += () => (detail.userData as Action<Button>)?.Invoke(button);
                FFWidgets.AutoFit(button);
            }
            return host;
        }

        void BindItemCard(VisualElement card, GameplayItemPresentation content, Texture icon,
            GameplayItemPresentation baseline, bool wearable)
        {
            var title = FFView.RequireClass<Label>(card, "inventory-detail-title");
            title.text = content.Name;
            FFWidgets.AutoFit(title);
            FFView.RequireClass<Image>(card, "inventory-detail-icon").image = icon;
            FFView.RequireClass<VisualElement>(card, "inventory-detail-slot")
                .EnableInClassList("inventory-item-restricted", content.UnavailableTo(session.Snapshot));
            FFView.RequireClass<Label>(card, "inventory-detail-level").text =
                InventoryText("popup.level").Substitute("{level}", content.RequiredLevel.ToString());
            var description = FFView.RequireClass<ScrollView>(card, "inventory-detail-description-box");
            FFView.RequireClass<Label>(description, "inventory-detail-description").text = content.Description;
            description.scrollOffset = Vector2.zero;
            if (!wearable) return;

            // EquipPopup and the C.R.O.C. result use the same three ratings and four info rows.
            var ratings = FFView.RequireClass<VisualElement>(card, "inventory-detail-ratings");
            if (ratings.userData is not CrocDetails info)
                ratings.userData = info = new CrocDetails(ratings, language, inventoryPopup: true);
            info.Bind(content, baseline);
        }

        internal bool ShowInventoryItem(Button opener, FFOne.Network.ItemContainer container, int index)
        {
            if (!PersonalInventoryOpen || container == FFOne.Network.ItemContainer.Bank || prompt != null) return false;
            var item = ItemAt(container, index);
            if (item.IsEmpty) return false;
            var slots = (InventorySlots)Windows.View.userData;
            if (slots.ActiveDetail != null) return false;
            var detail = slots.ItemDetail;
            var catalog = GameplayUiCatalog.Load();
            var content = catalog.Item(item, language);
            if (detail == null || content == null) return false;
            bool equipped = container == FFOne.Network.ItemContainer.Equipment;
            int slot = InventoryActions.EquipmentSlot(item.ItemType);
            bool wearable = slot >= 0;
            bool weapon = !equipped && item.ItemType == 0;
            bool chest = !equipped && item.ItemType == 9;
            bool nanoTool = !equipped && InventoryActions.IsNanoTool(item);
            bool voucher = !equipped && InventoryActions.IsVoucher(item);
            slots.DetailOpener = opener;
            slots.ActiveDetail = detail;
            detail.AddToClassList("inventory-item-detail--open");
            var primary = slots.PrimaryCard ??= CreateItemCard(slots, comparison: false);
            primary.EnableInClassList("inventory-item-detail--equipped", equipped);
            primary.EnableInClassList("inventory-item-detail--compact", !wearable);
            primary.EnableInClassList("inventory-item-detail--weapon", weapon);

            // EquipPopup.ShowPopup opens a read-only SecondPopup for the occupied destination.
            var old = wearable && !equipped ? session.Snapshot.Equipment[slot] : default;
            var baseline = catalog.Item(old, language);
            BindItemCard(primary, content, FFView.RequireClass<Image>(opener, "inventory-item-image").image, baseline, wearable);
            detail.EnableInClassList("inventory-item-detail--compare", baseline != null);
            if (baseline != null)
            {
                var comparison = slots.ComparisonCard ??= CreateItemCard(slots, comparison: true);
                BindItemCard(comparison, baseline, slots.Equipment[slot].Icon.image, null, true);
            }
            var action = FFView.RequireClass<Button>(primary, "inventory-detail-action");
            var secondary = FFView.RequireClass<Button>(primary, "inventory-detail-secondary");
            var trash = FFView.RequireClass<Button>(primary, "inventory-detail-trash");
            action.style.display = wearable || chest || nanoTool || voucher ? DisplayStyle.Flex : DisplayStyle.None;
            action.text = nanoTool || voucher ? T("ui.item_use.use_2") :
                InventoryText("action." + (chest ? "open" : equipped ? "unequip" : weapon ? "equip_primary" : "equip"));
            secondary.text = InventoryText("action.equip_secondary");
            trash.tooltip = InventoryText("action.delete");
            var destination = session.Inventory.EquipmentDestination(container, item);
            bool canMove = wearable && session.Inventory.CanMoveTo(container, index, destination.container, destination.slot) &&
                (equipped || !content.UnavailableTo(session.Snapshot));
            if (nanoTool || voucher)
            {
                slots.RefreshUseAction = () => action.SetEnabled(item.Equals(ItemAt(container, index)) &&
                    (nanoTool ? CanUseNanoTool(item) : CanUseVoucher(item)));
                slots.RefreshUseAction();
            }
            else action.SetEnabled(chest ? CanOpenChest && item.MetadataComplete : canMove);
            secondary.SetEnabled(weapon && canMove);
            trash.SetEnabled(!equipped && CanDeleteItem && item.MetadataComplete);
            detail.userData = (Action<Button>)(button =>
            {
                if (!item.Equals(ItemAt(container, index))) { CloseInventoryDetail(cancelled: false); return; }
                if (button == trash)
                {
                    CloseInventoryDetail(cancelled: false);
                    ConfirmInventoryDelete(index);
                    return;
                }
                if (chest) { _ = OpenInventoryChest(index, detail); return; }
                CloseInventoryDetail(cancelled: false);
                if (nanoTool) { PickNanoToolTarget(opener, item); return; }
                if (voucher) { _ = RunInventoryAction(session.Inventory.UseAsync(item, 0)); return; }
                var target = session.Inventory.EquipmentDestination(container, item, button == secondary);
                _ = RequestItemMove(container, index, target.container, target.slot);
            });
            playSound?.Invoke("button");
            return true;
        }

        static void SetRating(VisualElement ratings, string kind, string caption, int value, int baseline)
        {
            FFView.RequireClass<Label>(ratings, "inventory-rating-" + kind + "-caption").text = caption;
            var label = FFView.RequireClass<Label>(ratings, "inventory-rating-" + kind);
            label.text = value.ToString();
            label.EnableInClassList("inventory-rating--better", value > baseline);
            label.EnableInClassList("inventory-rating--worse", value < baseline);
        }

        void BindInventoryBagItem(VisualElement root, GameplayItemState item, GameplayUiCatalog catalog, bool draggable = true) =>
            BindItem(FindInventorySlots(root).Bag[item.Slot], item, catalog, FFOne.Network.ItemContainer.Inventory, draggable);

        void BindItem(InventorySlotView view, GameplayItemState item, GameplayUiCatalog catalog, FFOne.Network.ItemContainer container, bool draggable)
        {
            var slot = view.Button;
            slot.userData = item;
            if (draggable && !itemSlots.ContainsKey(slot)) BindItemDrag(slot, container, item.Slot, view.Icon);
            slot.SetEnabled(session.Inventory.CanMove || !item.IsEmpty);
            view.Count.text = "";
            view.Icon.image = null;
            slot.tooltip = "";
            var content = catalog.Item(item, language);
            slot.EnableInClassList("inventory-item-occupied", !item.IsEmpty);
            slot.EnableInClassList("inventory-delete-pending", container == FFOne.Network.ItemContainer.Inventory &&
                session.Inventory.Deleting(item.Slot));
            slot.EnableInClassList("inventory-item-combined", item.AppearanceId != 0);
            slot.EnableInClassList("inventory-item-restricted", container == FFOne.Network.ItemContainer.Inventory &&
                InventoryActions.EquipmentSlot(item.ItemType) >= 0 && content?.UnavailableTo(session.Snapshot) == true);
            if (item.IsEmpty) return;
            if (content == null) { slot.tooltip = $"{item.ItemType}:{item.ItemId}"; return; }
            slot.tooltip = content.Name + "\n" + content.Description;
            view.Icon.image = FFWidgets.Texture(content.IconAddress);
            if (content.MaxStack > 1 && item.Quantity > 1) view.Count.text = item.Quantity.ToString();
        }
    }
}
