using System;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Network;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        const string RedeemSuccessMessage = "You have redeemed code items";
        TaskCompletionSource<string> redeemReply;

        string RedeemUnavailable()
        {
            if (session.Snapshot.IsTutorial)
                return T("ui.redeem_code.finish_the_tutorial_before_redeeming_a_code");
            if (sendChat == null || !session.Snapshot.IsActive)
                return T("ui.redeem_code.connect_to_the_world_to_redeem_a");
            if (redeemReply != null || inventoryPending || TradeWindowActive ||
                Windows.Current == GameplayWindow.Service && (servicePending != 0 || serviceClosing || serviceFaulted))
                return T("ui.redeem_code.wait_for_the_current_operation_to_finish");
            return null;
        }

        void OpenRedeemCode()
        {
            if (disposed || interactionSuspended || prompt != null) return;

            playSound?.Invoke("button");
            ShowPrompt(T("ui.redeem_code.redeem_code"),
                T("ui.redeem_code.have_a_code_enter_it_to_receive"),
                "", SubmitRedeemCode, null);
            prompt.View.AddToClassList("gameplay-prompt--redeem");
            var field = FFView.RequireClass<TextField>(prompt.View, "gameplay-prompt-value");
            field.maxLength = 32;
            FFWidgets.BindTextEditing(field);
            var confirm = FFView.RequireClass<Button>(prompt.View, "gameplay-prompt-confirm");
            confirm.text = T("ui.redeem_code.redeem");
            // The pointer-up that opened the dialog can restore focus to the cabinet.
            field.schedule.Execute(() => field.Focus());
            field.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode is not (KeyCode.Return or KeyCode.KeypadEnter)) return;
                evt.StopImmediatePropagation();
                if (!confirm.enabledInHierarchy) return;
                using var submit = NavigationSubmitEvent.GetPooled();
                submit.target = confirm;
                confirm.SendEvent(submit);
            }, TrickleDown.TrickleDown);
        }

        async Task SubmitRedeemCode(string code)
        {
            if (disposed || interactionSuspended || Windows.Current is not (GameplayWindow.Inventory or GameplayWindow.Nanos or GameplayWindow.Service))
                throw new InvalidOperationException(T("ui.redeem_code.open_the_inventory_first"));
            if (RedeemUnavailable() is string reason) throw new InvalidOperationException(reason);
            code = code.Trim();
            if (code.Length < 3 || code.Length > 32)
                throw new ArgumentException(T("ui.redeem_code.enter_a_code_of_3_to_32"));
            if (code.Any(char.IsWhiteSpace))
                throw new ArgumentException(T("ui.redeem_code.codes_cannot_contain_spaces"));

            var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            redeemReply = reply;
            try
            {
                await sendChat("/redeem " + code);
                if (await Task.WhenAny(reply.Task, Task.Delay(TimeSpan.FromSeconds(10))) != reply.Task)
                    throw new TimeoutException(T("ui.redeem_code.the_server_did_not_respond_to_the"));
                string result = await reply.Task;
                if (result != RedeemSuccessMessage) throw new InvalidOperationException(RedeemMessage(result).Resolve(language));
            }
            finally { if (redeemReply == reply) redeemReply = null; }
        }

        static ChatLine RedeemMessage(string message) => message switch
        {
            RedeemSuccessMessage => ChatLine.Localized("ui.hud.chat.redeem.success"),
            "/redeem: Unknown code" => ChatLine.Localized("ui.hud.chat.redeem.unknown"),
            "/redeem: You have already redeemed this code item" => ChatLine.Localized("ui.hud.chat.redeem.repeat"),
            "/redeem: Not enough space in inventory" => ChatLine.Localized("ui.hud.chat.redeem.full"),
            "/redeem: Finish trading before redeeming a code" => ChatLine.Localized("ui.hud.chat.redeem.trade"),
            "/redeem: Could not save code rewards; try again later" => ChatLine.Localized("ui.hud.chat.redeem.failed"),
            _ => new ChatLine(message)
        };

        bool ReceiveServerChatMessage(ProtocolFrame frame)
        {
            if (!ProtocolChat.TryDecodeServerMessage(frame, out var message)) return false;
            if (string.IsNullOrWhiteSpace(message)) return true;
            if (message == RedeemSuccessMessage || message.StartsWith("/redeem: ", StringComparison.Ordinal))
                redeemReply?.TrySetResult(message);
            AppendChat(ChatChannel.All, RedeemMessage(message));
            RefreshChat(chatView);
            return true;
        }
    }
}
