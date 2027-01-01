using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed class GameplayTradeActions
    {
        public Func<int, Task> Offer;
        public Func<int, int, Task> Accept, Refuse, CancelOffer, Confirm, Cancel;
        public Func<int, int, int, Task> Cash;
        public Func<int, int, TradeItem, Task> AddItem, RemoveItem;
        public Func<int, int, string, Task> Chat;
    }

    public sealed partial class GameplayUiController
    {
        GameplayTradeSession trade;
        GameplayTradeActions tradeActions;
        GameplayPrompt prompt;
        internal PadQuantity PromptQuantity => prompt?.Quantity;
        GameplayPrompt tradeOfferPrompt;
        bool allowTradeInvites = true;
        bool tradeSending;
        bool CanOfferTrade => trade?.CanOffer == true && tradeActions?.Offer != null && tradeActions.CancelOffer != null &&
            !disposed && !interactionSuspended && !ServiceActive && !serviceFaulted && !MailBusy && !TravelBusy &&
            !tradeSending && !inventoryPending && prompt == null;
        bool TradeWindowActive => trade?.Snapshot.Phase == GameplayTradePhase.Active || trade?.Snapshot.Phase == GameplayTradePhase.AwaitingSettlement;
        string TradePlayerName(int playerId) => playerId == session.Snapshot.PlayerId ? session.Snapshot.DisplayName :
            socialPeers?.Invoke()?.FirstOrDefault(peer => peer.Id == playerId && peer.Kind == WorldEntityKind.Player)?.Character?.DisplayName
            ?? playerId.ToString(CultureInfo.InvariantCulture);

        public void ConfigureTrade(GameplayTradeSession value, GameplayTradeActions actions)
        {
            if (trade != null) { trade.Changed -= TradeChanged; trade.Completed -= TradeCompleted; }
            trade = value; tradeActions = actions;
            tradeChatHistory.Clear();
            if (trade != null) { trade.Changed += TradeChanged; trade.Completed += TradeCompleted; }
        }

        public async Task OfferTrade(int peerId)
        {
            if (!CanOfferTrade || peerId <= 0 || peerId == trade.Snapshot.LocalPlayerId) return;
            trade.BeginOutgoingOffer(peerId);
            var offer = trade.Snapshot;
            try { await tradeActions.Offer(peerId); }
            catch (Exception error)
            {
                if (trade?.Snapshot == offer) trade.Clear();
                if (!disposed) Error?.Invoke(error.Message);
            }
        }

        public void ReceiveTrade(ProtocolFrame frame)
        {
            if (ReceiveTradeChat(frame)) return;
            if (trade != null && frame.PacketType == ProtocolTrade.Offer && ProtocolTrade.TryDecode(frame, out var offer) &&
                offer.ToId == trade.Snapshot.LocalPlayerId)
            {
                if (trade.Snapshot.Phase == GameplayTradePhase.IncomingOffer && trade.Snapshot.FromId == offer.FromId) return;
                if (!trade.CanOffer || !allowTradeInvites || interactionSuspended || ServiceActive || serviceFaulted ||
                    MailBusy || TravelBusy || prompt != null || inventoryPending || expandedInvitation || gameGuide != null)
                {
                    if (tradeActions?.Refuse != null)
                        _ = SendInvitationAnswer(_ => tradeActions.Refuse(offer.FromId, offer.ToId), false);
                    return;
                }
            }
            if (trade?.ApplyFrame(frame) != true || disposed) return;
            switch (frame.PacketType)
            {
                case ProtocolTrade.Accepted:
                    tradeChatHistory.Clear();
                    tradeChatList?.Clear();
                    break;
                // cnTrade.ReceivePacket uses the same cue for both participants.
                // The registered clip address retains the original "Sucess" spelling.
                case ProtocolTrade.ItemRegistered:
                case ProtocolTrade.CashRegistered:
                    if (trade.Snapshot.IsTrading) playSound?.Invoke("action_sucess");
                    break;
                case ProtocolTrade.ItemRegistrationFailed:
                case ProtocolTrade.ItemUnregistrationFailed:
                case ProtocolTrade.CashRegistrationFailed:
                case ProtocolTrade.OfferAborted:
                case ProtocolTrade.Aborted:
                case ProtocolTrade.CompletionFailed:
                    playSound?.Invoke("action_failure01");
                    break;
            }
        }

        void TradeChanged(GameplayTradeState state)
        {
            if (disposed) return;
            if (state.Phase == GameplayTradePhase.OutgoingOffer)
            {
                ShowPrompt(T("ui.trade_controller.trade"), T("ui.trade_controller.waiting_for_a_response_from").WithSuffix(
                    TradePlayerName(state.PeerId)), null, null, async () =>
                    {
                        await tradeActions.CancelOffer(state.FromId, state.ToId);
                        if (trade?.Snapshot == state) trade.MarkCancellationSent();
                    }, "ui/en/gameplay/system/messicon_trade");
                tradeOfferPrompt = prompt;
                playSound?.Invoke("affirmation_screen_popup");
                return;
            }
            if (state.Phase == GameplayTradePhase.IncomingOffer)
            {
                ShowPrompt(LocalizationCatalog.Lookup("ui.trade_controller.trade", language),
                    T("ui.trade_controller.trade_request_from").WithSuffix(TradePlayerName(state.PeerId)), null,
                    _ => tradeActions.Accept(state.FromId, state.ToId),
                    async () =>
                    {
                        await tradeActions.Refuse(state.FromId, state.ToId);
                        if (trade?.Snapshot == state) trade.MarkRefusalSent();
                    }, "ui/en/gameplay/system/messicon_trade");
                tradeOfferPrompt = prompt;
                playSound?.Invoke("affirmation_screen_popup");
                return;
            }
            tradeOfferPrompt?.Dispose();
            tradeOfferPrompt = null;
            if (state.IsTrading)
            {
                if (Windows.Current != GameplayWindow.Trade) Windows.Open(GameplayWindow.Trade);
                RefreshTrade();
            }
            else if (Windows.Current == GameplayWindow.Trade)
            {
                prompt?.Dispose();
                Windows.Close();
            }
            if (state.Phase == GameplayTradePhase.Refused)
                ShowSystemChat(ChatLine.Localized("ui.hud.chat.trade.declined"));
            if (state.LastFailure.HasValue) Error?.Invoke(T("ui.trade_controller.trade_error") + state.LastErrorCode);
        }

        void TradeCompleted(GameplayTradeState state)
        {
            if (!session.ApplyTradeReceipt(state.Receipt, state.OwnItems) || disposed) return;
            playSound?.Invoke("action_sucess");
            const string key = "content.tabledata.message.message.160.sz_string";
            // A late settlement must not dismiss a newer offer.
            if (prompt != null || TradeWindowActive)
            {
                ShowSystemChat(ChatLine.Localized(key));
                return;
            }
            string message = T(key);
            ShowPrompt(message.MessagePart(0), message.MessagePart(1), null, _ => Task.CompletedTask,
                null, "ui/en/gameplay/system/messicon_trade", acknowledgementOnly: true);
            playSound?.Invoke("affirmation_screen_popup");
        }

        void ShowPrompt(string title, string body, string value, Func<string, Task> yes, Func<Task> no,
            string icon = "ui/en/gameplay/journal/messicon_warning", bool deleteMission = false, bool deleteItem = false, int quantity = 0,
            bool acknowledgementOnly = false, bool confirmOnSubmit = false)
        {
            prompt?.Dispose();
            var next = new GameplayPrompt(layers.Host(UiLayer.Dialog), title, body, language == "ru", value, yes, no,
                message => Error?.Invoke(message), playSound, icon, deleteMission, deleteItem, quantity, acknowledgementOnly, confirmOnSubmit);
            TrackPrompt(next);
        }

        void TrackPrompt(GameplayPrompt next)
        {
            prompt = next;
            next.View.SetEnabled(!interactionSuspended);
            next.Closed += () => { if (prompt == next) prompt = null; InputGateChanged?.Invoke(); };
            InputGateChanged?.Invoke();
        }

        async Task CancelTrade()
        {
            if (trade?.Snapshot.IsTrading != true || tradeSending) return;
            var state = trade.Snapshot;
            await RunTrade(async () => {
                await tradeActions.Cancel(state.FromId, state.ToId);
                if (trade?.Snapshot.IsTrading == true && state.FromId == trade.Snapshot.FromId && state.ToId == trade.Snapshot.ToId)
                    trade.MarkCancellationSent();
            });
        }

        async Task RunTrade(Func<Task> operation)
        {
            if (disposed || interactionSuspended || tradeSending || operation == null) return;
            tradeSending = true; RefreshTrade();
            try { await operation(); }
            catch (Exception error) { if (!disposed) Error?.Invoke(error.Message); }
            finally { tradeSending = false; if (!disposed) RefreshTrade(); }
        }

        void BindTrade(VisualElement root)
        {
            int peerId = trade.Snapshot.PeerId;
            var portrait = FFView.RequireClass<Image>(root, "trade-other-portrait");
            GameplayNpcPortrait.ForPlayer(portrait, () => worldAnnotations?.FindActor(WorldEntityKind.Player, peerId));
            var bag = FFView.InstantiateRoot("ui/views/Retrobution/InventoryBag");
            // The shard keeps items in their original bag slots until both players confirm.
            BindInventory(bag, false, () => _ = CancelTrade(), readOnly: true);
            FFView.RequireClass<Button>(bag, "inventory-nanos-tab").SetEnabled(false);
            FFView.RequireClass<Button>(bag, "inventory-redeem").SetEnabled(false);
            FFView.RequireClass<Button>(bag, "inventory-trash").SetEnabled(false);
            var own = FFView.RequireClass<VisualElement>(root, "ff-trade-offer--own");
            var destinations = own.Query<Button>(className: "ff-trade-slot").ToList();
            var inventory = FindInventorySlots(bag);
            var bagPanel = FFView.RequireClass<VisualElement>(bag, "inventory-window");
            for (int i = 0; i < session.Snapshot.Inventory.Count; i++)
            {
                int slot = i;
                var cell = inventory.Bag[slot];
                BindTradeTransfer(cell.Button, cell.Icon, () => ItemAt(ItemContainer.Inventory, slot),
                    own, target => OfferTradeItem(slot, destinations.IndexOf(target)));
            }
            for (int i = 0; i < ProtocolTrade.OfferSlots; i++)
            {
                int slot = i;
                var cell = destinations[i];
                BindTradeTransfer(cell, FFView.RequireClass<Image>(cell, "ff-trade-item"),
                    () => trade.Snapshot.OwnItems[slot], bagPanel, _ => RemoveTradeItem(slot));
                FFView.Require<Button>(root, "trade-other-slot-" + i).SetEnabled(false);
            }
            FFView.Require<Button>(root, "trade-submit").clicked += () => {
                var state = trade?.Snapshot;
                if (state?.Phase == GameplayTradePhase.Active && !state.OwnConfirmed)
                {
                    playSound?.Invoke("yes_button");
                    _ = RunTrade(() => tradeActions.Confirm(state.FromId, state.ToId));
                }
            };
            FFView.Require<Button>(root, "trade-add-taros").clicked += () => {
                var state = trade?.Snapshot;
                if (state?.Phase != GameplayTradePhase.Active) return;
                playSound?.Invoke("button");
                ShowPrompt(T("ui.trade_controller.taros"), T("ui.trade_controller.amount_to_offer"), state.OwnTaros.ToString(), async text => {
                    if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int amount) || amount < 0 || amount > session.Snapshot.Taros)
                        throw new ArgumentException(T("ui.trade_controller.invalid_amount_or_insufficient_taros"));
                    await tradeActions.Cash(state.FromId, state.ToId, amount);
                }, () => Task.CompletedTask);
                prompt.EnableTradeTaros(session.Snapshot.Taros, language);
            };
            BindTradeChat(root);
            FFView.Require<Label>(root, "trade-add-taros-label").SetCopy(T("ui.trade_controller.add_taros"));
            root.Query<TextElement>().ForEach(text => FFWidgets.Font(text, false, 12));
            root.Insert(0, bag);
        }

        void RefreshTrade()
        {
            if (Windows.Current != GameplayWindow.Trade || trade == null) return;
            var root = Windows.View; var state = trade.Snapshot;
            FFView.Require<Label>(root, "trade-own-name-label").text = session.Snapshot.DisplayName;
            FFView.Require<Image>(root, "trade-own-portrait").image = Hud.Portrait.image;
            FFView.Require<Label>(root, "trade-other-name-label").text = TradePlayerName(state.PeerId);
            FFView.Require<Label>(root, "trade-own-taros-label").text = state.OwnTaros.ToString();
            FFView.Require<Label>(root, "trade-other-taros-label").text = state.OtherTaros.ToString();
            FFView.Require<Label>(root, "trade-status-name-label").text = state.OtherConfirmed ? T("ui.trade_controller.partner_confirmed") : "";
            FFView.Require<Label>(root, "trade-status-detail-label").text = state.OwnConfirmed ? T("ui.trade_controller.waiting_for_trade") : "";
            FFView.Require<Label>(root, "trade-submit-label").SetCopy(state.OtherConfirmed ? T("ui.trade_controller.accept") : T("ui.trade_controller.submit"));
            bool active = state.Phase == GameplayTradePhase.Active && !tradeSending;
            var inventory = FindInventorySlots(root);
            foreach (var cell in inventory.Bag) cell.Button.RemoveFromClassList("inventory-trade-offered");
            foreach (var item in state.OwnItems)
                if (!item.IsEmpty) inventory.Bag[item.InventorySlot].Button.AddToClassList("inventory-trade-offered");
            FFView.Require<Button>(root, "trade-submit").SetEnabled(active && !state.OwnConfirmed && tradeActions?.Confirm != null);
            FFView.Require<Button>(root, "trade-add-taros").SetEnabled(active && tradeActions?.Cash != null);
            var catalog = GameplayUiCatalog.Load();
            foreach (string side in new[] { "own", "other" })
                for (int i = 0; i < ProtocolTrade.OfferSlots; i++)
                {
                    var item = (side == "own" ? state.OwnItems : state.OtherItems)[i];
                    string name = "trade-" + side + "-slot-" + i;
                    var button = FFView.Require<Button>(root, name);
                    var info = item.IsEmpty ? null : catalog.Item(item.ItemType, item.ItemId, language);
                    button.tooltip = info?.Name ?? "";
                    FFView.Require<Image>(button, name + "-image").image = info?.IconAddress == null ? null : ContentAssets.Load<Texture2D>(info.IconAddress);
                    FFView.Require<Label>(button, name + "-count").text = info?.MaxStack > 1 && item.Quantity > 1 ? item.Quantity.ToString() : "";
                    if (side == "own") button.SetEnabled(active &&
                        (item.IsEmpty ? tradeActions?.AddItem != null : tradeActions?.RemoveItem != null));
                }
        }

        // Croc Pot equipment carries the appearance ID in iOpt, never a transferable stack.
        bool RejectCombinedTransfer(GameplayItemState item, bool mail)
        {
            if (item.AppearanceId == 0) return false;
            int id = mail ? 177 : 176;
            string message = T($"content.tabledata.message.message.{id}.sz_string");
            var content = GameplayUiCatalog.Load().Item(item, language);
            ShowPrompt(message.MessagePart(0), message.MessagePart(1, content?.Name ?? ""), null, _ => Task.CompletedTask,
                null, content?.IconAddress, acknowledgementOnly: true);
            return true;
        }

        void BindTradeTransfer<T>(Button cell, Image icon, Func<T> current, VisualElement destination, Action<Button> transfer)
            where T : struct
        {
            T pressed = default;
            int button = -1;
            bool Ready() => Windows.Current == GameplayWindow.Trade && Windows.View.Contains(cell) &&
                trade?.Snapshot.Phase == GameplayTradePhase.Active && !tradeSending && !inventoryPending &&
                !interactionSuspended && !disposed && prompt == null && !cell.ClassListContains("inventory-trade-offered");
            cell.RegisterCallback<NavigationSubmitEvent>(evt =>
            {
                evt.StopImmediatePropagation();
                if (dragOwner == null && Ready()) transfer(null);
            }, TrickleDown.TrickleDown);
            cell.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button is not (0 or 1) || dragOwner != null || !Ready()) return;
                evt.StopImmediatePropagation();
                pressed = current();
                button = evt.button;
                dragOwner = cell;
                dragPointer = evt.pointerId;
                dragStart = evt.position;
                cell.CapturePointer(evt.pointerId);
            }, TrickleDown.TrickleDown);
            cell.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (dragOwner != cell || evt.pointerId != dragPointer || icon.image == null ||
                    dragImage == null && Vector2.Distance(dragStart, evt.position) < 4) return;
                cell.AddToClassList("inventory-drag-source");
                UpdateItemDragPreview(cell, icon, evt.position);
            }, TrickleDown.TrickleDown);
            cell.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (dragOwner != cell || evt.pointerId != dragPointer || evt.button != button) return;
                evt.StopImmediatePropagation();
                bool dragged = dragImage != null || Vector2.Distance(dragStart, evt.position) >= 4;
                CancelItemDrag();
                if (!Ready() || !pressed.Equals(current())) return;
                if (!dragged)
                {
                    if (cell.worldBound.Contains(evt.position)) transfer(null);
                    return;
                }
                var target = parent.panel?.Pick(evt.position);
                if (target == null || target != destination && !destination.Contains(target)) return;
                var targetButton = target as Button ?? target.GetFirstAncestorOfType<Button>();
                if (targetButton == null || targetButton.ClassListContains("ff-trade-slot") ||
                    targetButton.ClassListContains("inventory-bag-slot")) transfer(targetButton);
            }, TrickleDown.TrickleDown);
            cell.RegisterCallback<PointerCancelEvent>(evt =>
            {
                if (dragOwner == cell && evt.pointerId == dragPointer) CancelItemDrag();
            });
            cell.RegisterCallback<PointerCaptureOutEvent>(evt =>
            {
                if (dragOwner == cell && evt.pointerId == dragPointer) CancelItemDrag();
            });
        }

        void RemoveTradeItem(int slot)
        {
            var state = trade.Snapshot;
            if (tradeActions?.RemoveItem == null || state.OwnItems[slot].IsEmpty) return;
            playSound?.Invoke("button");
            _ = RunTrade(() => tradeActions.RemoveItem(state.FromId, state.ToId, state.OwnItems[slot]));
        }

        void OfferTradeItem(int sourceSlot, int slot)
        {
            var state = trade.Snapshot;
            var item = session.Snapshot.Inventory[sourceSlot];
            if (tradeActions?.AddItem == null || item.IsEmpty) return;
            if (slot < 0)
            {
                slot = 0;
                while (slot < state.OwnItems.Count && !state.OwnItems[slot].IsEmpty) slot++;
            }
            if (slot >= state.OwnItems.Count || !state.OwnItems[slot].IsEmpty ||
                state.OwnItems.Any(offered => !offered.IsEmpty && offered.InventorySlot == sourceSlot) ||
                RejectCombinedTransfer(item, false)) return;
            var offer = new TradeItem(item.ItemType, item.ItemId, item.Quantity, sourceSlot, slot);
            playSound?.Invoke("button");
            _ = RunTrade(() => tradeActions.AddItem(state.FromId, state.ToId, offer));
        }

        void DisposeTrade()
        {
            if (trade != null) { trade.Changed -= TradeChanged; trade.Completed -= TradeCompleted; }
            prompt?.Dispose(); prompt = null;
        }
    }
}
