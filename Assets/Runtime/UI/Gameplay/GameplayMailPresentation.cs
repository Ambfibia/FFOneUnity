using System;
using System.Globalization;
using System.Linq;
using FFOne.Content;
using FFOne.Network;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        static TElement MailRole<TElement>(VisualElement root, string role) where TElement : VisualElement =>
            FFView.RequireClass<TElement>(root, role);

        static void SetMailVisibility(VisualElement element, bool visible) =>
            element.EnableInClassList("mail-hidden", !visible);

        VisualElement BuildMailPresentation()
        {
            var root = FFView.InstantiateRoot("ui/views/Retrobution/InventoryBag");
            BindInventory(root, false, () => Windows.Close(), true);
            root.name = "mail-root";
            root.AddToClassList("mail-screen");
            var panel = FFView.RequireClass<VisualElement>(root, "inventory-window");
            panel.name = "mail-window";
            var cabinet = FFView.RequireClass<VisualElement>(panel, "inventory-stuff");
            FFView.RequireClass<Button>(root, "inventory-close").name = "mail-close";
            FFView.RequireClass<Button>(root, "inventory-trash").RemoveFromHierarchy();
            FFView.RequireClass<Button>(root, "inventory-nanos-tab").AddToClassList("mail-hidden");
            FFView.RequireClass<Button>(root, "inventory-equipment-tab").SetEnabled(false);
            FFView.RequireClass<Button>(root, "inventory-hammer").AddToClassList("mail-hidden");

            var layout = FFView.InstantiateRoot("ui/views/Retrobution/Mail");
            layout.EnableInClassList("mail-inbox--russian", language == "ru");
            layout.EnableInClassList("mail-inbox--guide", mailGuideFolder);
            layout.EnableInClassList("mail-inbox--player", !mailGuideFolder);
            layout.EnableInClassList("mail-inbox--compose", mailDraft != null);
            layout.EnableInClassList("mail-inbox--read", mailDraft == null);
            panel.Add(layout);
            void Text(string role, string caption) => MailRole<Label>(layout, role).text = caption;
            void Button(string role, string caption, Action action) => BindMailButton(layout, role, caption, action);

            Button("mail-compose", mailDraft != null ? T("ui.mail_presentation.inbox") : T("ui.mail_presentation.send_mail"), () =>
            {
                if (MailBusy) return;
                mailDraft = mailDraft == null ? new MailDraft() : null;
                RebuildMail();
            });
            Button("mail-refresh", "↻", () => _ = LoadMailPage(mailPage));
            MailRole<Button>(layout, "mail-refresh").tooltip = T("ui.mail_presentation.refresh_inbox");
            void FolderTab(string role, string caption, bool guide)
            {
                var tab = MailRole<Button>(layout, role);
                var label = MailRole<Label>(tab, "mail-tab-caption");
                label.text = caption;
                FFWidgets.AutoFit(label);
                if (guide == mailGuideFolder)
                {
                    tab.AddToClassList("mail-tab-selected");
                    tab.BringToFront();
                }
                tab.clicked += () => SelectMailFolder(guide);
            }
            FolderTab("mail-guide-tab", T("ui.mail_presentation.guide_email"), true);
            FolderTab("mail-player-tab", T("ui.mail_presentation.player_email"), false);
            Text("mail-heading-from", T("ui.mail_presentation.from"));
            Text("mail-heading-subject", T("ui.mail_presentation.subject"));
            Text("mail-heading-day", T("ui.mail_presentation.day"));
            Text("mail-empty-folder", T("ui.mail_presentation.there_are_no_messages_in_this_folder"));
            Button("mail-previous", T("ui.mail_presentation.previous_5"), () => ChangeMailPage(-1));
            Button("mail-next", T("ui.mail_presentation.next_5"), () => ChangeMailPage(1));
            Text("mail-no-selection", T("ui.mail_presentation.there_is_no_message_selected"));
            Text("mail-from-caption", T("ui.mail_presentation.from_2"));
            Text("mail-subject-caption", T("ui.mail_presentation.subject_2"));
            Text("mail-guide-note", T("ui.mail_presentation.note_guide_emails_are_automatically_deleted_after"));
            Text("mail-status", mailStatus);

            var attachments = MailRole<VisualElement>(layout, "mail-attachments");
            for (int i = 0; i < attachments.childCount; i++)
            {
                int slot = i + 1;
                var attachment = (Button)attachments[i];
                attachment.clicked += () => TakeMailAttachment(slot);
                FFWidgets.AutoFit(attachment);
            }
            Button("mail-take-all", T("ui.mail_presentation.take_all_items"),
                () => _ = BeginMail(ProtocolMail.AllOk, () => socialClient.TakeAllMailItemsAsync(mailSelected, socialToken)));
            Button("mail-take-taros", "",
                () => _ = BeginMail(ProtocolMail.TarosOk, () => socialClient.TakeMailTarosAsync(mailSelected, socialToken)));

            var trash = MailRole<Button>(layout, "mail-delete");
            trash.clicked += () => ShowPrompt(T("ui.mail_presentation.delete_mail"),
                T("ui.mail_presentation.delete_this_message_and_any_remaining_attachments"), null,
                _ => BeginMail(ProtocolMail.DeleteOk, () => socialClient.DeleteMailAsync(mailSelected, socialToken)), null);
            cabinet.Add(trash);
            if (mailDraft != null) BindMailComposer(layout, mailDraft);
            root.RegisterCallback<GeometryChangedEvent>(_ => PlaceWindow());
            return root;
        }

        static void BindMailButton(VisualElement parent, string role, string caption, Action action)
        {
            var button = MailRole<Button>(parent, role);
            button.text = caption;
            button.clicked += action;
            FFWidgets.AutoFit(button);
        }

        void SelectMailFolder(bool guide)
        {
            if (MailBusy || (guide == mailGuideFolder && mailDraft == null)) return;
            mailGuideFolder = guide; guideMailPage = 0; mailSelected = 0; mailDetail = null; mailDraft = null; RebuildMail();
            if (!guide && SocialAvailable) _ = LoadMailPage(mailPage);
        }

        void BindMailComposer(VisualElement layout, MailDraft draft)
        {
            var composer = MailRole<VisualElement>(layout, "mail-form-template");
            var subject = MailRole<TextField>(composer, "mail-subject");
            subject.label = T("ui.mail_presentation.subject_3");
            subject.SetValueWithoutNotify(draft.Subject);
            subject.RegisterValueChangedCallback(evt => draft.Subject = evt.newValue);
            var body = MailRole<TextField>(composer, "mail-body");
            body.SetValueWithoutNotify(draft.Body);
            body.RegisterValueChangedCallback(evt => draft.Body = evt.newValue);
            var taros = MailRole<TextField>(composer, "mail-taros");
            taros.label = T("ui.mail_presentation.taros");
            taros.SetValueWithoutNotify(draft.Taros);
            new PadQuantity(taros, 0, int.MaxValue - 130);
            taros.RegisterValueChangedCallback(evt =>
            {
                draft.Taros = evt.newValue;
                RefreshMailCost();
            });

            var recipient = MailRole<TextField>(composer, "mail-recipient");
            recipient.label = T("ui.mail_presentation.to_uid");
            var picker = MailRole<DropdownField>(composer, "mail-friend");
            var recipients = social.Friends.Where(friend => friend != null && !friend.Blocked).ToArray();
            draft.Recipient ??= recipients.FirstOrDefault()?.Uid.ToString(CultureInfo.InvariantCulture) ?? "";
            recipient.SetValueWithoutNotify(draft.Recipient);
            recipient.RegisterValueChangedCallback(evt =>
            {
                draft.Recipient = evt.newValue ?? "";
                SelectFriend();
            });
            SetMailVisibility(picker, recipients.Length > 0);
            if (recipients.Length > 0)
            {
                picker.label = T("ui.mail_presentation.friend");
                picker.choices = recipients.Select(friend => friend.Name).ToList();
                SelectFriend();
                picker.RegisterValueChangedCallback(_ =>
                {
                    if (picker.index >= 0) recipient.value = recipients[picker.index].Uid.ToString(CultureInfo.InvariantCulture);
                });
            }

            void SelectFriend()
            {
                long.TryParse(draft.Recipient, out long uid);
                picker.SetValueWithoutNotify(Array.Find(recipients, friend => friend.Uid == uid)?.Name ?? "");
            }

            BindMailButton(composer, "mail-send", T("ui.mail_presentation.send"), PromptSendMail);
            BindMailButton(composer, "mail-clear-items", T("ui.mail_presentation.clear_items"), () =>
            {
                draft.Attachments.Clear();
                RefreshMail();
            });
        }

        void RefreshMailRows(VisualElement root, bool ready)
        {
            if (socialClient == null) guideMails = BuildGuideMail();
            if (guideMailPage * 5 >= guideMails.Count) guideMailPage = Math.Max(0, (guideMails.Count - 1) / 5);
            if (mailGuideFolder && !guideMails.Any(mail => mail.Index == mailSelected)) mailSelected = guideMails.Skip(guideMailPage * 5).FirstOrDefault()?.Index ?? 0;
            if (mailGuideFolder && mailDraft == null && guideMails.FirstOrDefault(mail => mail.Index == mailSelected) is { } opened)
                ReadGuideLetter(opened.BodyId);
            var summaries = mailGuideFolder ? guideMails.Skip(guideMailPage * 5).Take(5).Select(mail =>
                new MailSummary { Index = mail.Index, Sender = mail.Sender, Subject = mail.Subject, Read = readGuideMail.Contains(mail.BodyId) }).ToArray() : mailSummaries.ToArray();
            int first = summaries.Length == 0 ? 0 : (mailGuideFolder ? guideMailPage : mailPage - 1) * 5 + 1;
            int last = summaries.Length == 0 ? 0 : first + summaries.Length - 1;
            string range = first == last ? first.ToString(CultureInfo.InvariantCulture) : first + "–" + last;
            MailRole<Label>(root, "mail-page").text = mailGuideFolder
                ? T("ui.mail.pages").Substitute("{range}", range).Substitute("{total}", guideMails.Count.ToString())
                : T("ui.mail.page_number").Substitute("{number}", mailPage.ToString()).Substitute("{range}", first > 0 ? " · " + range : "");
            MailRole<Button>(root, "mail-previous").SetEnabled(ready && (mailGuideFolder ? guideMailPage > 0 : mailPage > 1));
            MailRole<Button>(root, "mail-next").SetEnabled(ready && (mailGuideFolder ? (guideMailPage + 1) * 5 < guideMails.Count : mailPage < 127 && mailSummaries.Count == 5));
            SetMailVisibility(MailRole<VisualElement>(root, "mail-empty-folder"), mailDraft == null && summaries.Length == 0);
            var list = MailRole<ScrollView>(root, "mail-list"); list.Clear();
            if (summaries.Length == 0) return;
            var rowTemplate = FFView.LoadTemplate("ui/views/Retrobution/MailRow");
            foreach (var summary in summaries)
            {
                var row = FFView.InstantiateRoot<Button>(rowTemplate);
                row.name = "mail-row-" + summary.Index;
                row.tooltip = summary.Subject;
                bool selected = summary.Index == mailSelected;
                row.EnableInClassList("mail-row-selected", selected);
                row.EnableInClassList("mail-row-unread", !summary.Read);
                row.EnableInClassList("mail-row-unselected", !selected);
                row.EnableInClassList("mail-row-no-attachment", !summary.HasAttachments);
                var sender = MailRole<Label>(row, "mail-row-from");
                var subject = MailRole<Label>(row, "mail-row-subject");
                sender.SetCopy(summary.Sender);
                subject.SetCopy(LocalizedText.Transform(summary.Subject ?? "",
                    text => text.Length > 24 ? text.Substring(0, 21) + "..." : text));
                FFWidgets.AutoFit(sender);
                FFWidgets.AutoFit(subject);
                row.clicked += () =>
                {
                    if (MailBusy || TravelBusy || mailDraft != null) return;
                    mailSelected = summary.Index;
                    mailDetail = null;
                    if (mailGuideFolder) { RefreshMail(); return; }
                    _ = BeginMail(ProtocolMail.ReadOk, () => socialClient.ReadMailAsync(summary.Index, socialToken));
                };
                row.SetEnabled(ready && mailDraft == null);
                list.Add(row);
            }
        }

        void ChangeMailPage(int delta)
        {
            if (MailBusy) return;
            if (mailGuideFolder) { guideMailPage = Math.Max(0, guideMailPage + delta); mailSelected = 0; RefreshMail(); }
            else _ = LoadMailPage(mailPage + delta);
        }

        void RefreshMailInventory(VisualElement root, bool ready)
        {
            var catalog = GameplayUiCatalog.Load();
            foreach (var item in session.Snapshot.Inventory)
            {
                var slot = InventoryBagSlot(root, item.Slot);
                BindInventoryBagItem(root, item, catalog, false);
                slot.SetEnabled(ready && !item.IsEmpty);
                slot.EnableInClassList("mail-item-attached", mailDraft?.Attachments.Any(a => a.InventorySlot == item.Slot) == true);
                if (!slot.ClassListContains("mail-inventory-bound"))
                {
                    int index = item.Slot;
                    slot.clicked += () => SelectMailAttachment(session.Snapshot.Inventory[index]);
                }
                slot.AddToClassList("mail-inventory-bound");
            }
            RefreshInventoryPresentation(root);
        }
    }
}
