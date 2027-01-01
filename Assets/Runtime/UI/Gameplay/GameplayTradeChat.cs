using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FFOne.Network;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        readonly List<TradeChatMessage> tradeChatHistory = new();
        ScrollView tradeChatList;
        bool tradeChatSending;

        bool ReceiveTradeChat(ProtocolFrame frame)
        {
            if (!ProtocolTradeChat.TryDecode(frame, out var message)) return false;
            var state = trade?.Snapshot;
            if (disposed || state == null || !state.IsTrading || state.FromId != message.FromId || state.ToId != message.ToId) return true;
            if (message.Rejected)
            {
                if (message.SenderId == state.LocalPlayerId)
                {
                    playSound?.Invoke("action_failure01");
                    Error?.Invoke(T("ui.trade_chat.error").Substitute("{code}", message.ErrorCode.ToString()));
                }
                return true;
            }
            tradeChatHistory.Add(message);
            if (tradeChatHistory.Count > GameplayChatPresentation.HistoryLimit) tradeChatHistory.RemoveAt(0);
            playSound?.Invoke(message.SenderId == state.LocalPlayerId ? "outgoing_chat" : "incoming_tell");
            if (tradeChatList != null)
            {
                AppendTradeLine(message);
                GameplayChatPresentation.ScrollToLatest(tradeChatList);
            }
            return true;
        }

        void BindTradeChat(VisualElement root)
        {
            var input = FFView.Require<TextField>(root, "trade-chat-input");
            var send = FFView.Require<Button>(root, "trade-chat-send");
            input.maxLength = ProtocolTradeChat.MaximumTextUnits;
            FFView.Require<Label>(root, "trade-chat-send-label").SetCopy(T("ui.trade_chat.send"));
            void Enabled() => send.SetEnabled(tradeActions?.Chat != null && !tradeChatSending && !string.IsNullOrWhiteSpace(input.value));
            input.SetEnabled(tradeActions?.Chat != null);
            input.RegisterValueChangedCallback(_ => Enabled());
            send.clicked += () => { playSound?.Invoke("button"); _ = SubmitTradeChat(input, send); };
            input.RegisterCallback<KeyDownEvent>(evt => {
                if (evt.keyCode != KeyCode.Return && evt.keyCode != KeyCode.KeypadEnter) return;
                evt.StopPropagation();
                if (send.enabledInHierarchy) _ = SubmitTradeChat(input, send);
            });
            Enabled();
            tradeChatList = FFView.Require<ScrollView>(root, "trade-chat-history");
            foreach (var message in tradeChatHistory) AppendTradeLine(message);
            GameplayChatPresentation.ScrollToLatest(tradeChatList);
        }

        async Task SubmitTradeChat(TextField input, Button send)
        {
            var state = trade?.Snapshot;
            if (disposed || interactionSuspended || tradeChatSending || state?.IsTrading != true || tradeActions?.Chat == null || Windows.Current != GameplayWindow.Trade) return;
            string submitted = input.value;
            tradeChatSending = true; send.SetEnabled(false);
            try
            {
                await tradeActions.Chat(state.FromId, state.ToId, submitted);
                // History is populated only by server echo. Keep any newer draft entered meanwhile.
                if (!disposed && input.value == submitted) input.SetValueWithoutNotify("");
            }
            catch (Exception error) { if (!disposed) Error?.Invoke(error.Message); }
            finally
            {
                tradeChatSending = false;
                if (!disposed) send.SetEnabled(tradeActions?.Chat != null && !string.IsNullOrWhiteSpace(input.value));
            }
        }

        void AppendTradeLine(TradeChatMessage message)
        {
            GameplayChatPresentation.AddLine(tradeChatList, new ChatLine(TradePlayerName(message.SenderId) + ": " + message.Text));
        }
    }
}
