using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        FusionClient serviceClient;
        CancellationToken serviceToken;
        WorldEntity serviceNpc;
        WorldNpcDefinition serviceDefinition;
        bool serviceBank, serviceClosing, serviceFaulted, serviceBuyback;
        uint servicePending;
        float serviceDeadline;
        EquipmentItem servicePendingItem;
        int servicePendingSlot;
        readonly List<EquipmentItem> buyback = new();
        IReadOnlyList<VendorListing> vendorListings = Array.Empty<VendorListing>();
        string serviceMessage = "";
        Button nearbyServiceButton;
        WorldEntity nearbyServiceNpc;
        WorldNpcDefinition nearbyServiceDefinition;
        bool ServiceActive => serviceNpc != null;
        public void ConfigureServices(FusionClient client, CancellationToken token)
        { serviceClient = client; serviceToken = token; }
        public void SetNearbyService(WorldEntity npc, WorldNpcDefinition definition)
        {
            nearbyServiceNpc = npc; nearbyServiceDefinition = definition;
            if (nearbyServiceButton == null && npc != null)
            {
                nearbyServiceButton = ServiceButton(layers.Host(UiLayer.Hud), "nearby-bank", "", 0, 0, 260,
                    () => OpenNpcService(nearbyServiceNpc, nearbyServiceDefinition));
                nearbyServiceButton.style.left = new Length(50, LengthUnit.Percent); nearbyServiceButton.style.marginLeft = -130;
                nearbyServiceButton.style.top = StyleKeyword.Auto; nearbyServiceButton.style.bottom = 140;
            }
            if (nearbyServiceButton == null) return;
            nearbyServiceButton.text = language == "ru" ? "ОТКРЫТЬ БАНК" : "OPEN BANK";
            nearbyServiceButton.style.display = npc != null && session.Snapshot.Hp > 0 && !Windows.IsOpen && !interactionSuspended && prompt == null
                ? DisplayStyle.Flex : DisplayStyle.None;
        }
        public void OpenNpcService(WorldEntity npc, WorldNpcDefinition definition)
        {
            if (serviceClient == null || ServiceActive || serviceFaulted || MailBusy || TravelBusy || inventoryPending || TradeWindowActive ||
                trade?.Snapshot.Phase == GameplayTradePhase.OutgoingOffer || trade?.Snapshot.Phase == GameplayTradePhase.IncomingOffer || disposed || interactionSuspended || session.Snapshot.Hp <= 0) return;
            if (npc == null || definition == null || npc.Hidden || !npc.Interactable || (!definition.IsBank && !definition.IsVendor)) return;
            serviceNpc = npc; serviceDefinition = definition; serviceBank = definition.IsBank; serviceClosing = serviceBuyback = false;
            vendorListings = Array.Empty<VendorListing>(); serviceMessage = language == "ru" ? "Ожидание сервера…" : "Waiting for server…";
            Windows.Open(GameplayWindow.Service);
            _ = BeginService(serviceBank ? ProtocolServices.BankOpened : ProtocolServices.Started,
                () => serviceBank ? serviceClient.OpenBankAsync(npc.Id, serviceToken) : serviceClient.StartVendorAsync(npc.Id, npc.NpcType, serviceToken));
        }
        async Task BeginService(uint expected, Func<Task> send)
        {
            if (servicePending != 0 || serviceFaulted || disposed || inventoryPending) return;
            servicePending = expected; serviceDeadline = Time.unscaledTime + 12; RefreshService();
            try { await send(); }
            catch (OperationCanceledException) { if (!disposed) FaultService("Service connection closed."); }
            catch (Exception error) { if (!disposed) FaultService(error.Message); }
        }
        void FaultService(string message)
        {
            // These replies have no transaction IDs. After an unknown outcome, prevent a late
            // reply from being correlated with a new financial operation until a new world session.
            serviceFaulted = true; servicePending = 0; serviceMessage = message;
            RefreshService(); Error?.Invoke(message);
        }
        void TickServices()
        {
            if (servicePending != 0 && Time.unscaledTime >= serviceDeadline)
                FaultService(language == "ru" ? "Нет подтверждения операции. Для синхронизации войдите в мир заново." : "Operation not acknowledged. Re-enter the world to synchronize.");
            if (ServiceActive && session.Snapshot.Hp <= 0 && !serviceClosing) _ = CloseService();
            if (serviceClosing && servicePending == 0 && !inventoryPending) _ = CloseService();
        }
        public void ReceiveServices(ProtocolFrame frame)
        {
            if (!ProtocolServices.TryDecode(frame, out var u) || servicePending == 0 || serviceFaulted) return;
            if (u.Type != servicePending && u.Type != servicePending + 1) return;
            uint expected = servicePending;
            if (!u.Failed && expected == ProtocolServices.Started && (u.NpcId != serviceNpc?.Id || u.VendorId != serviceNpc?.NpcType))
                throw new ProtocolException("Vendor start does not match the requested NPC.");
            if (!u.Failed && expected == ProtocolServices.Listed && u.Listings.Any(row => row.VendorId != serviceNpc?.NpcType))
                throw new ProtocolException("Vendor table belongs to another NPC type.");
            if (!u.Failed && (expected == ProtocolServices.Bought || expected == ProtocolServices.Restored) &&
                (u.Slot != servicePendingSlot || u.Item.ItemType != servicePendingItem.ItemType || u.Item.ItemId != servicePendingItem.ItemId))
                throw new ProtocolException("Purchase does not match the pending item/destination.");
            servicePending = 0;
            if (u.Failed)
            {
                serviceMessage = expected == ProtocolServices.BankOpened && u.Error == 2
                    ? language == "ru" ? "Для этого банка нужна карта доступа." : "A membership card is required for this bank."
                    : language == "ru" ? "Сервер отклонил операцию." : "The server rejected the operation.";
                if (expected == ProtocolServices.BankClosed) serviceClosing = false;
            }
            else
            {
                serviceMessage = "";
                if (expected == ProtocolServices.Started && !serviceClosing)
                { _ = BeginService(ProtocolServices.Listed, () => serviceClient.RequestVendorTableAsync(serviceNpc.Id, serviceNpc.NpcType, serviceToken)); return; }
                if (expected == ProtocolServices.Listed) vendorListings = u.Listings;
                if (expected == ProtocolServices.Sold) { buyback.Add(u.Item); if (buyback.Count > 5) buyback.RemoveAt(0); }
                if (expected == ProtocolServices.Restored)
                { int index = buyback.FindIndex(item => item.Equals(servicePendingItem)); if (index >= 0) buyback.RemoveAt(index); }
                if (expected == ProtocolServices.BankClosed) { FinishService(); return; }
                if (expected == ProtocolServices.Listed || (serviceBuyback && (expected == ProtocolServices.Sold || expected == ProtocolServices.Restored)))
                    PopulateVendorRows();
            }
            RefreshService();
            if (serviceClosing) _ = CloseService();
        }
        void ServiceWindowChanged()
        {
            if (ServiceActive && Windows.Current != GameplayWindow.Service && !disposed) _ = CloseService();
        }
        async Task CloseService()
        {
            if (!ServiceActive) return;
            serviceClosing = true;
            if (servicePending != 0 || inventoryPending) return;
            if (serviceBank && session.Snapshot.BankNumber >= 0 && !serviceFaulted)
            { await BeginService(ProtocolServices.BankClosed, () => serviceClient.CloseBankAsync(serviceToken)); return; }
            FinishService();
        }
        void FinishService()
        {
            vendorView = null; serviceNpc = null; serviceDefinition = null; serviceClosing = false; servicePending = 0;
            if (Windows.Current == GameplayWindow.Service) Windows.Close();
        }
        void DisposeServices()
        { vendorView = null; serviceNpc = null; serviceClient = null; servicePending = 0; buyback.Clear(); nearbyServiceButton?.RemoveFromHierarchy(); nearbyServiceButton = null; }

        VisualElement BuildServiceView()
        {
            TemplateContainer vendor = null;
            var root = FFView.Instantiate("ui/views/Retrobution/Inventory", tree =>
            {
                if (!serviceBank) vendor = FFView.RequireClass<TemplateContainer>(tree, "vendor-template");
                return FFView.RequireClass<VisualElement>(tree, "inventory-screen");
            });
            BindInventory(root, false, () => _ = CloseService());
            FFView.RequireClass<VisualElement>(root, "inventory-character").RemoveFromHierarchy();
            FFView.RequireClass<Button>(root, "inventory-nanos-tab").SetEnabled(false);
            var shell = FFView.RequireClass<VisualElement>(root, "inventory-window");
            if (serviceBank)
            {
                var panel = new VisualElement { name = "service-panel" };
                panel.AddToClassList("ff-bank-panel");
                var info = new VisualElement { pickingMode = PickingMode.Ignore };
                info.AddToClassList("ff-bank-info"); panel.Add(info);
                var frame = new VisualElement { pickingMode = PickingMode.Ignore };
                frame.AddToClassList("ff-bank-dialog"); panel.Add(frame);
                var search = FFView.OptionalClass("ui/views/Retrobution/Inventory", "ff-bank-search");
                if (search != null)
                {
                    panel.Add(search);
                    var tab = search.Q<Label>(className: "ff-bank-tab");
                    if (tab != null) tab.text = LocalizationCatalog.Lookup("ui.bank.tab.vault", language);
                    var query = FFView.RequireClass<TextField>(search, "ff-bank-query");
                    query.textEdition.placeholder = LocalizationCatalog.Lookup("ui.bank.search.placeholder", language);
                    query.RegisterValueChangedCallback(_ => {
                        RefreshService();
                        var viewport = panel.Q<ScrollView>(className: "ff-bank-viewport");
                        if (viewport != null) viewport.scrollOffset = Vector2.zero;
                    });
                }
                shell.Add(panel);
                FFWidgets.Label(panel, "service-title", LocalizationCatalog.Lookup("ui.bank.title", language), 17, 19, 420, 24, true, 16, false);
                FFWidgets.Label(panel, "service-status", "", 18, 42, 450, 44, true, 12, false);
                var list = new ScrollView { name = "service-list", horizontalScrollerVisibility = ScrollerVisibility.Hidden };
                list.AddToClassList("ff-bank-viewport");
                panel.Add(list);
            }
            else BindVendor(root, shell, vendor);
            for (int i = 0; i < 50; i++)
            {
                int slot = i; InventoryBagSlot(root, slot).clicked += () => ServiceInventoryClick(slot);
            }
            root.RegisterCallback<AttachToPanelEvent>(_ => RefreshService());
            root.RegisterCallback<GeometryChangedEvent>(_ => PlaceWindow());
            return root;
        }
        Button ServiceButton(VisualElement parentView, string name, string text, float x, float y, float width, Action action) =>
            FFWidgets.Button(parentView, name, text, x, y, width, 25,
                "ui/en/character/selection/controls/blue_button_normal", "ui/en/character/selection/controls/blue_button_over", action);
        void RefreshService()
        {
            if (Windows.Current != GameplayWindow.Service || Windows.View == null) return;
            bool ready = servicePending == 0 && !serviceClosing && !serviceFaulted && !inventoryPending && session.Snapshot.Hp > 0;
            if (!serviceBank)
            {
                RefreshVendor(ready);
                return;
            }
            var root = Windows.View;
            var list = root.Q<ScrollView>(className: "ff-bank-viewport");
            var status = root.Q<Label>("service-status");
            status.text = serviceMessage.Length > 0 ? serviceMessage
                : servicePending != 0 ? T("Waiting for server…", "Ожидание сервера…")
                : T("Click an item to transfer it, or drag between slots.", "Щелчок переносит предмет. Можно перетаскивать.");
            // Remove previous bank button bindings as their visual lifetime ends on refresh.
            foreach (var old in itemSlots.Keys.Where(slot => list.Contains(slot)).ToArray()) itemSlots.Remove(old);
            list.Clear();
            if (session.Snapshot.BankNumber >= 0)
            {
                var grid = new VisualElement { name = "bank-slots" }; grid.AddToClassList("ff-bank-grid"); list.Add(grid);
                string query = root.Q<TextField>(className: "ff-bank-query")?.value ?? "";
                grid.EnableInClassList("ff-bank-grid--filtered", query.Length > 0);
                foreach (var item in session.Snapshot.Bank)
                {
                    if (query.Length > 0)
                    {
                        if (item.IsEmpty) continue;
                        int variant = item.ItemType is >= 0 and <= 3 ? item.Option >> 16 : 0;
                        string itemName = GameplayUiCatalog.Load().Item(item.ItemType, variant > 0 ? variant : item.ItemId, language)?.Name;
                        if (itemName == null || itemName.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                    }
                    int slot = item.Slot; var button = new Button(() => _ = WithdrawBank(slot)) { name = "bank-slot-" + slot };
                    button.AddToClassList("ff-bank-slot");
                    PaintServiceItem(button, item); BindItemDrag(button, ItemContainer.Bank, slot); button.SetEnabled(ready); grid.Add(button);
                }
                if (ready && serviceMessage.Length == 0 && query.Length > 0 && grid.childCount == 0)
                    status.text = T("No bank items match your search.", "В банке нет предметов по этому запросу.");
            }
        }
        void PaintServiceItem(Button button, GameplayItemState item)
        {
            if (item.IsEmpty) return;
            var content = GameplayUiCatalog.Load().Item(item.ItemType, item.ItemId, language);
            button.tooltip = content?.Name ?? $"{item.ItemType}:{item.ItemId}";
            var image = new Image { image = ContentAssets.Load<Texture2D>(content?.IconAddress), pickingMode = PickingMode.Ignore };
            FFWidgets.Rect(image, 8, 2, 48, 48); button.Add(image);
            if (item.Quantity > 1) FFWidgets.Label(button, "count", item.Quantity.ToString(), 32, 32, 40, 20, false, 12);
        }
        int FreeSlot() => session.Snapshot.Inventory.Where(item => item.IsEmpty).Select(item => item.Slot).DefaultIfEmpty(-1).First();
        bool ServiceCanAct => ServiceActive && !disposed && !interactionSuspended && !serviceFaulted && !serviceClosing && servicePending == 0 && !inventoryPending && session.Snapshot.Hp > 0;
        void PromptBuy(VendorListing row, GameplayItemPresentation content)
        {
            if (!ServiceCanAct) return;
            if (content == null)
            {
                serviceMessage = T("Item details are unavailable.", "Сведения о товаре недоступны.");
                RefreshService();
                return;
            }
            ShowVendorItem(content, VendorAction.Buy, row.Price, Math.Max(1, content.MaxStack), async quantity =>
            {
                int slot = FreeSlot(); if (slot < 0) throw new InvalidOperationException(T("Inventory is full.", "Инвентарь заполнен."));
                var item = row.Item; item.Option = quantity; item.TimeLimit = 0; servicePendingItem = item; servicePendingSlot = slot;
                await BeginService(ProtocolServices.Bought, () => serviceClient.BuyVendorItemAsync(serviceNpc.Id, serviceNpc.NpcType, row.SourceSlot, item, slot, token: serviceToken));
            });
        }
        void ServiceInventoryClick(int slot)
        {
            if (!ServiceCanAct) return;
            if (serviceBank)
            {
                int destination = session.Snapshot.Bank.Where(item => item.IsEmpty).Select(item => item.Slot).DefaultIfEmpty(-1).First();
                if (destination >= 0) _ = RequestItemMove(ItemContainer.Inventory, slot, ItemContainer.Bank, destination);
                return;
            }
            var item = session.Snapshot.Inventory[slot]; if (item.IsEmpty) return;
            var content = GameplayUiCatalog.Load().Item(item.ItemType, item.ItemId, language);
            if (content?.Sellable != true || (item.Option & unchecked((int)0xffff0000)) != 0) return;
            ShowVendorItem(content, VendorAction.Sell, content.SellPrice, item.Quantity,
                quantity => BeginService(ProtocolServices.Sold, () => serviceClient.SellVendorItemAsync(slot, quantity, serviceToken)));
        }
        async Task WithdrawBank(int slot)
        { if (!ServiceCanAct) return; int destination = FreeSlot(); if (destination >= 0) await RequestItemMove(ItemContainer.Bank, slot, ItemContainer.Inventory, destination); }
        void PromptRestore(int index)
        {
            if (!ServiceCanAct) return; var item = buyback[index];
            var content = GameplayUiCatalog.Load().Item(item.ItemType, item.ItemId, language);
            if (content == null) return;
            int count = item.ItemType == 7 ? Math.Max(1, item.Option & 0xffff) : 1;
            ShowVendorItem(content, VendorAction.Buyback, content.SellPrice * count, 1, async _ =>
            {
                int slot = FreeSlot(); if (slot < 0) throw new InvalidOperationException(T("Inventory is full.", "Инвентарь заполнен."));
                servicePendingItem = item; servicePendingSlot = slot;
                await BeginService(ProtocolServices.Restored, () => serviceClient.BuyVendorItemAsync(serviceNpc.Id, serviceNpc.NpcType, index + 1, item, slot, true, serviceToken));
            });
        }
        void PromptBattery(bool nano)
        {
            if (!ServiceCanAct) return;
            string title = nano ? T("NANO BATTERY", "НАНО-БАТАРЕЯ") : T("WEAPON BATTERY", "БОЕВАЯ БАТАРЕЯ");
            ShowPrompt(title, T("100 Taros per pack of 100", "100 таро за 100 единиц заряда"), "1", text =>
            {
                int packs = Quantity(text, 100);
                return BeginService(ProtocolServices.BatteryBought,
                    () => serviceClient.BuyBatteryAsync(serviceNpc.Id, serviceNpc.NpcType, nano, packs, serviceToken));
            }, null, icon: EquipArt + (nano ? "potion-icon" : "boost-icon"));
            prompt?.EnableQuantityInput(100);
        }
        static int Quantity(string text, int maximum)
        { if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n < 1 || n > maximum) throw new ArgumentException("Quantity must be between 1 and " + maximum); return n; }
    }
}
