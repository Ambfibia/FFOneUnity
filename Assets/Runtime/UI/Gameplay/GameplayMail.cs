using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        sealed class MailDraft
        {
            public string Recipient, Subject = "", Body = "", Taros = "0";
            public readonly List<MailAttachment> Attachments = new();

            // Preserve partially typed numbers across a language change, including an empty field.
            public bool TryGetAmount(out int amount) =>
                int.TryParse(Taros, out amount) && amount >= 0 && amount <= int.MaxValue - 130;
        }

        IReadOnlyList<MailSummary> mailSummaries = Array.Empty<MailSummary>();
        MailUpdate mailDetail;
        int mailPage = 1, mailUnread;
        long mailSelected;
        uint mailPending;
        float mailDeadline;
        bool mailFaulted, mailGuideFolder = true;
        string mailStatus = "";
        MailDraft mailDraft;
        internal Func<long, string, string, int, IReadOnlyList<MailAttachment>, Task> RequestSendMail { private get; set; }
        public bool MailBusy => mailPending != 0 || mailFaulted;
        public int UnreadMail => mailUnread;
        void SignalNewMail()
        {
            // ReceiveNewMail and cnGUINanocom.SetNewMail each start their own copy.
            playSound?.Invoke("email_arrived");
            playSound?.Invoke("email_arrived");
            mailAlarmUntil = Time.unscaledTime + 2;
        }
        public void OpenMail()
        {
            if (!SocialAvailable || Windows.Current == GameplayWindow.Mail) return;
            // Choose the previewed letter before building the inbox, which marks its selection read.
            if (guideMailNotice.Visible && pendingGuideMail.TryPeek(out int body))
            {
                int index = GuideLetterIndex(body);
                if (index >= 0)
                {
                    mailGuideFolder = true;
                    guideMailPage = index / 5;
                    mailSelected = guideMails[index].Index;
                    mailDetail = null;
                }
            }
            Windows.Open(GameplayWindow.Mail);
            if (!mailGuideFolder) _ = LoadMailPage(mailPage);
        }
        Task LoadMailPage(int page)
        { mailPage = page; mailDetail = null; mailSelected = 0; return BeginMail(ProtocolMail.ListOk, () => socialClient.ListMailAsync(page, socialToken)); }
        async Task BeginMail(uint expected, Func<Task> action)
        {
            if (MailBusy || TravelBusy || disposed || inventoryPending || TradeWindowActive || ServiceActive) return;
            mailPending = expected; mailDeadline = Time.unscaledTime + 12; mailStatus = T("ui.mail.waiting_for_server"); RefreshMail();
            try { await action(); }
            catch (OperationCanceledException) { if (!disposed) MailFault(T("ui.mail.connection_closed")); }
            catch (Exception error) { if (!disposed) MailFault(error.Message); }
        }
        void MailFault(string message)
        {
            mailFaulted = true; mailPending = 0;
            mailStatus = message + T("ui.mail.re_enter_the_world_to_synchronize"); RefreshMail(); Error?.Invoke(mailStatus);
        }
        void TickMail()
        {
            if (mailPending != 0 && Time.unscaledTime >= mailDeadline)
                MailFault(T("ui.mail.mail_action_was_not_acknowledged"));
        }
        bool ReceiveMail(ProtocolFrame frame)
        {
            if (!ProtocolMail.TryDecode(frame, out var u)) return false;
            if (u.Type == ProtocolMail.New)
            {
                if (u.Unread > mailUnread) SignalNewMail();
                mailUnread = u.Unread; return true;
            }
            if (u.Type == ProtocolMail.ListOk) mailSummaries = u.Summaries;
            if (u.Type == ProtocolMail.ReadOk)
            {
                if (mailUnread > 0 && mailSummaries.Any(m => m.Index == u.Index && !m.Read)) mailUnread--;
                mailDetail = u;
                mailSummaries = mailSummaries.Select(m => m.Index != u.Index ? m : new MailSummary { Index = m.Index, SenderUid = m.SenderUid,
                    Sender = m.Sender, Subject = m.Subject, Read = true, HasAttachments = u.Taros > 0 || u.Items.Any(i => i.ItemId > 0) }).ToArray();
            }
            if (mailPending != 0 && !mailFaulted && (u.Type == mailPending || u.Type == mailPending + 1))
            {
                uint expected = mailPending; mailPending = 0;
                mailStatus = u.Failed ? u.Error == 9 ? T("ui.mail.attachments_cannot_cross_time_periods")
                    : T("ui.mail.server_rejected_the_mail_action") + u.Error : "";
                if (!u.Failed)
                {
                    if (expected == ProtocolMail.SendOk)
                    { mailDraft = null; RebuildMail(); _ = LoadMailPage(mailPage); return true; }
                    if (expected == ProtocolMail.DeleteOk) { _ = LoadMailPage(mailPage); return true; }
                    // Follow-up read is ordered after the server's give-item post-states, and also
                    // reports remaining taros when a claim only partially fits the currency cap.
                    if (expected == ProtocolMail.ItemOk || expected == ProtocolMail.AllOk || expected == ProtocolMail.TarosOk)
                    { _ = BeginMail(ProtocolMail.ReadOk, () => socialClient.ReadMailAsync(mailSelected, socialToken)); return true; }
                    if (expected == ProtocolMail.ReadOk) _ = SocialSend(() => socialClient.CheckMailAsync(socialToken));
                }
            }
            RefreshMail(); return true;
        }
        void RebuildMail()
        { if (Windows.Current == GameplayWindow.Mail) Windows.Refresh(); }
        VisualElement BuildMailView() => BuildMailPresentation();
        void RefreshMailCost()
        {
            if (mailDraft == null || Windows.Current != GameplayWindow.Mail) return;
            var label = MailRole<Label>(Windows.View, "mail-cost");
            label.text = mailDraft.TryGetAmount(out int amount)
                ? T("ui.mail.postage_value").Substitute("{cost}", ProtocolMail.Cost(amount, mailDraft.Attachments.Count).ToString())
                : T("ui.mail.invalid_taros_amount");
        }
        void RefreshMail()
        {
            if (Windows.Current != GameplayWindow.Mail || Windows.View == null) return; var root = Windows.View; bool ready = !MailBusy;
            MailRole<Label>(root, "mail-status").text = mailStatus;
            foreach (var b in root.Query<Button>().ToList())
                if (b.name.StartsWith("mail-") && b.name != "mail-close") b.SetEnabled(ready);
            MailRole<Button>(root, "mail-refresh").SetEnabled(ready && !mailGuideFolder);
            RefreshMailInventory(root, ready);
            root.Query<TextField>().ForEach(field => field.SetEnabled(ready));
            root.Query<DropdownField>().ForEach(field => field.SetEnabled(ready));
            RefreshMailRows(root, ready);
            if (mailDraft != null)
            {
                MailRole<Button>(root, "mail-delete").SetEnabled(false);
                var items = MailRole<ScrollView>(root, "mail-compose-items"); items.Clear();
                var itemTemplate = FFView.LoadTemplate("ui/views/Retrobution/MailComposeItem");
                var catalog = GameplayUiCatalog.Load();
                foreach (var item in session.Snapshot.Inventory.Where(i => !i.IsEmpty))
                {
                    int slot = item.Slot; bool selected = mailDraft.Attachments.Any(a => a.InventorySlot == slot);
                    string name = catalog.Item(item, language)?.Name ?? $"{item.ItemType}:{item.ItemId}";
                    var button = FFView.InstantiateRoot<Button>(itemTemplate);
                    button.name = "mail-inventory-" + slot;
                    button.text = (selected ? "✓ " : "") + name + (item.AppearanceId == 0 ? " ×" + item.Quantity : "");
                    button.clicked += () => SelectMailAttachment(item);
                    button.SetEnabled(ready);
                    items.Add(button);
                }
                RefreshMailCost(); return;
            }
            var guideMessage = mailGuideFolder ? guideMails.FirstOrDefault(mail => mail.Index == mailSelected) : null;
            bool playerRead = !mailGuideFolder && mailDetail != null && mailDetail.Index == mailSelected;
            bool read = guideMessage != null || playerRead;
            var selectedMessage = mailSummaries.FirstOrDefault(m => m.Index == mailSelected);
            void SetMessageText(Label label, string text)
            {
                label.SetCopy(text);
                // The detail pane is reused when switching from a guide to a player letter.
                if (guideMessage == null) LocalizationTarget.Exclude(label);
            }
            SetMessageText(MailRole<Label>(root, "mail-detail-from"), guideMessage?.Sender ?? selectedMessage?.Sender ?? "");
            SetMessageText(MailRole<Label>(root, "mail-detail-subject"), guideMessage?.Subject ?? selectedMessage?.Subject ?? "");
            var message = MailRole<VisualElement>(root, "mail-message");
            SetMailVisibility(message, read);
            SetMailVisibility(MailRole<Label>(root, "mail-no-selection"), !read);
            bool hasItems = playerRead && mailDetail.Items.Any(item => item.ItemId > 0);
            message.EnableInClassList("mail-message--attached", hasItems);
            var attachments = MailRole<VisualElement>(root, "mail-attachments");
            SetMailVisibility(attachments, hasItems);
            SetMailVisibility(MailRole<VisualElement>(root, "mail-claims"), playerRead && (hasItems || mailDetail.Taros > 0));
            SetMailVisibility(MailRole<Label>(root, "mail-guide-note"), guideMessage != null);

            var portrait = MailRole<Image>(root, "mail-sender-portrait");
            portrait.image = guideMessage == null ? null : FFWidgets.Texture(GameplayUiCatalog.Load().NpcPortrait(guideMessage.Npc, language));
            SetMailVisibility(portrait, portrait.image != null);
            var body = MailRole<ScrollView>(message, "mail-read-body");
            SetMessageText(MailRole<Label>(body, "mail-detail-body"), guideMessage?.Body ?? (playerRead ? mailDetail.Body : ""));
            var selection = (mailGuideFolder, mailSelected);
            if (!read) body.userData = null;
            else if (body.userData is not ValueTuple<bool, long> previous || selection != previous)
            {
                body.scrollOffset = Vector2.zero;
                body.userData = selection;
            }
            for (int i = 0; i < 4; i++)
            {
                var b = (Button)attachments[i];
                var item = playerRead ? mailDetail.Items[i] : default;
                b.text = item.ItemId == 0 ? "—" : (GameplayUiCatalog.Load().Item(item.ItemType, item.ItemId, language)?.Name ?? $"{item.ItemType}:{item.ItemId}") + " ×" + (item.Option & 0xffff);
                b.SetEnabled(ready && playerRead && item.ItemId > 0 && session.Snapshot.Inventory.Any(v => v.IsEmpty));
            }
            MailRole<Button>(root, "mail-take-all").SetEnabled(ready && playerRead && mailDetail.Items.Any(i => i.ItemId > 0) && session.Snapshot.Inventory.Count(i => i.IsEmpty) >= mailDetail.Items.Count(i => i.ItemId > 0));
            MailRole<Button>(root, "mail-take-taros").text = T("ui.mail.take_amount").Substitute("{amount}", (playerRead ? mailDetail.Taros : 0).ToString());
            MailRole<Button>(root, "mail-take-taros").SetEnabled(ready && playerRead && mailDetail.Taros > 0); MailRole<Button>(root, "mail-delete").SetEnabled(ready && playerRead);
        }
        void SelectMailAttachment(GameplayItemState item)
        {
            var draft = mailDraft;
            if (MailBusy || draft == null) return;
            int existing = draft.Attachments.FindIndex(a => a.InventorySlot == item.Slot);
            if (existing >= 0) { draft.Attachments.RemoveAt(existing); RefreshMail(); return; }
            if (draft.Attachments.Count >= 4 || RejectCombinedTransfer(item, true)) return;
            ShowPrompt(T("ui.mail.attach_item"), T("ui.mail.stack_limit").Substitute("{max}", item.Quantity.ToString()), "1", value => {
                if (draft != mailDraft) return Task.CompletedTask;
                if (!int.TryParse(value, out int count) || count < 1 || count > item.Quantity) throw new ArgumentException(T("ui.mail.invalid_quantity"));
                draft.Attachments.Add(new MailAttachment(item.Slot, new EquipmentItem { ItemId = item.ItemId, ItemType = item.ItemType, Option = (item.Option & unchecked((int)0xffff0000)) | count, TimeLimit = item.TimeLimit })); RefreshMail(); return Task.CompletedTask;
            }, null);
            prompt.EnableQuantityInput(item.Quantity);
        }
        void TakeMailAttachment(int slot)
        {
            int destination = session.Inventory.FreeSlot();
            if (destination < 0) return;
            _ = BeginMail(ProtocolMail.ItemOk, () => socialClient.TakeMailItemAsync(mailSelected, destination, slot, socialToken));
        }
        void PromptSendMail()
        {
            var draft = mailDraft;
            if (MailBusy || draft == null) return;
            if (!long.TryParse(draft.Recipient, out long uid) || uid <= 0 || uid == session.Snapshot.CharacterUid ||
                !draft.TryGetAmount(out int amount))
            {
                mailStatus = T("ui.mail.invalid_recipient_or_amount");
                RefreshMail();
                return;
            }
            int cost = ProtocolMail.Cost(amount, draft.Attachments.Count);
            if (cost > session.Snapshot.Taros) { mailStatus = T("ui.mail.not_enough_taros_for_postage_and_attachments"); RefreshMail(); return; }
            var items = draft.Attachments.ToArray();
            foreach (var a in items)
            {
                var real = session.Snapshot.Inventory[a.InventorySlot];
                if (real.ItemId != a.Item.ItemId || real.ItemType != a.Item.ItemType || real.Quantity < (a.Item.Option & 0xffff)) { draft.Attachments.Clear(); mailStatus = T("ui.mail.inventory_changed_select_attachments_again"); RefreshMail(); return; }
            }
            var friend = social.Friends.FirstOrDefault(f => f != null && !f.Blocked && f.Uid == uid);
            string recipient = T("ui.mail_presentation.to_uid") + " " + uid.ToString(CultureInfo.InvariantCulture);
            if (friend != null) recipient = friend.Name + "\n" + recipient;
            string confirmation = T("ui.mail.pay_postage").Substitute("{cost}", cost.ToString()).WithPrefix(recipient + "\n");
            string subject = draft.Subject, body = draft.Body;
            ShowPrompt(T("ui.mail.send_mail"), confirmation, null,
                _ => draft == mailDraft && RequestSendMail != null
                    ? BeginMail(ProtocolMail.SendOk, () => RequestSendMail(uid, subject, body, amount, items))
                    : Task.CompletedTask, null);
        }
    }
}
