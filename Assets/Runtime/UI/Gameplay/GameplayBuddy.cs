using System;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using UnityEngine;
using UnityEngine.UIElements;
using static FFOne.UI.FFWidgets;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        VisualElement buddyPanel, buddyEntry;
        ScrollView buddyList;
        Button[] buddyRows;
        Button buddyWarp, buddyDelete, buddyAdd, buddyMore;
        Label buddyHeading;
        long warpBuddyUid;
        float nextBuddyWarp, buddyWarpDeadline;
        bool BuddyVisible => Windows.Current == GameplayWindow.NanoCom && chatChannel == ChatChannel.Friend &&
            !interactionSuspended && !session.Snapshot.IsTutorial && gameGuide == null;
        string BuddyText(string key) => LocalizationCatalog.Lookup("ui.buddy." + key, language);

        void BuildBuddy(VisualElement root)
        {
            buddyPanel = FFView.InstantiateClass(SocialViewAddress, "buddy-list-window");
            // The expanded menu chat can extend over the buddy list.
            root.Insert(0, buddyPanel);
            buddyHeading = SocialRole<Label>(buddyPanel, "buddy-heading");
            // Previously published chat templates had no management action in the buddy list.
            buddyMore = buddyPanel.Q<Button>(className: "ff-chat-social");
            if (buddyMore != null)
            {
                buddyMore.clicked += () =>
                {
                    if (!BuddyVisible || buddyEntry != null || prompt != null || expandedInvitation || !SocialAvailable) return;
                    playSound?.Invoke("button");
                    OpenSocial();
                };
            }
            buddyList = SocialRole<ScrollView>(buddyPanel, "buddy-rows");
            buddyRows = new Button[social.Friends.Count];
            buddyDelete = BindSocialButton(buddyPanel, "buddy-delete", "", () => {
                var buddy = SelectedChatFriend; if (buddy == null || !SocialAvailable) return;
                ShowPrompt(T("ui.buddy.delete_buddy"), buddy.Name, null,
                    _ => SelectedChatFriend?.Uid == buddy.Uid ? SocialSend(() => socialClient.RemoveFriendAsync(buddy.Slot, buddy.Uid, false, socialToken)) : Task.CompletedTask,
                    null, "ui/en/gameplay/chat/icons/buddy");
            });
            buddyWarp = BindSocialButton(buddyPanel, "buddy-warp", "", () => {
                var buddy = SelectedChatFriend;
                if (buddy == null || !SocialAvailable || raceRunning || racePending != 0 || RaceExitPending || Time.unscaledTime < nextBuddyWarp) return;
                async Task WarpToBuddy()
                {
                    if (!SocialAvailable || SelectedChatFriend?.Uid != buddy.Uid || raceRunning || RaceExitPending) return;
                    warpBuddyUid = buddy.Uid; buddyWarpDeadline = Time.unscaledTime + 12;
                    try { await socialClient.WarpToBuddyAsync(buddy.Slot, buddy.Uid, socialToken); }
                    catch { warpBuddyUid = 0; throw; }
                    RefreshBuddy();
                }
                ShowPrompt(T("ui.buddy.warp_to_buddy_2"), buddy.Name, null, _ => WarpToBuddy(), null,
                    "ui/en/gameplay/chat/icons/buddy", confirmOnSubmit: true);
            });
            buddyAdd = BindSocialButton(buddyPanel, "buddy-add", "", OpenBuddyEntry);
            LocalizeBuddy();
            SocialRole<VisualElement>(root, "ff-chat-window").RegisterCallback<GeometryChangedEvent>(_ => PlaceChat());
        }

        void LocalizeBuddy()
        {
            buddyHeading.text = FFStyle.Caption(BuddyText("title"));
            buddyDelete.text = T("ui.buddy.delete");
            buddyWarp.text = FFStyle.Caption(BuddyText("warp"));
            buddyAdd.text = FFStyle.Caption(BuddyText("add"));
            if (buddyMore != null)
            {
                buddyMore.text = T("ui.buddy.more");
                buddyMore.tooltip = SocialTitle;
            }
            FFWidgets.FitTree(buddyPanel);
            if (groupHud?.parent != null) RefreshGroupHud();
        }

        Button CreateBuddyRow(int slot)
        {
            var row = CreateSocialRow<Button>("social-buddy-row");
            row.name = "buddy-" + slot;
            row.clicked += () =>
            {
                // Roster updates may replace the occupant of an existing slot.
                var buddy = social.Friends[slot];
                if (!BuddyVisible || buddy == null || buddy.Blocked || row.userData != buddy) return;
                whisperTarget = whisperTarget?.Uid == buddy.Uid ? null : buddy;
                playSound?.Invoke("button");
                RefreshChat(chatView);
                chatInput.Focus();
            };
            return row;
        }

        void RefreshBuddy()
        {
            if (buddyPanel == null) return;
            bool visible = BuddyVisible;
            buddyPanel.EnableInClassList("social-hidden", !visible);
            if (!visible && buddyList.contentContainer.childCount == 0) return;
            var friends = social.Friends;
            int occupied = 0, index = 0;
            FriendInfo selected = null;
            for (int slot = 0; slot < friends.Count; slot++)
            {
                var buddy = friends[slot];
                if (buddy != null) occupied++;
                var row = buddyRows[slot];
                if (!visible || buddy == null || buddy.Blocked)
                {
                    if (row?.parent != null)
                    {
                        row.RemoveFromHierarchy();
                        row.userData = null;
                    }
                    continue;
                }
                row ??= buddyRows[slot] = CreateBuddyRow(slot);
                if (row.userData != buddy)
                {
                    row.userData = buddy;
                    row.text = buddy.Name;
                }
                if (buddy.Uid == whisperTarget?.Uid) selected = buddy;
                row.EnableInClassList("social-buddy-row--selected", selected == buddy);
                row.EnableInClassList("social-buddy-row--online", buddy.State != 0);
                if (row.parent == null) buddyList.Insert(index, row);
                index++;
            }
            if (!visible) return;
            buddyDelete.SetEnabled(selected != null && SocialAvailable && !socialSending);
            // Presence is polled every ten seconds. Only the shard knows the current instance.
            buddyWarp.SetEnabled(selected != null && SocialAvailable && !raceRunning && racePending == 0 &&
                !RaceExitPending && Time.unscaledTime >= nextBuddyWarp);
            buddyAdd.SetEnabled(!socialSending && occupied < friends.Count);
            buddyMore?.SetEnabled(SocialAvailable);
            PlaceChat();
        }

        void OpenBuddyEntry()
        {
            if (buddyEntry != null || !BuddyVisible || prompt != null) return;
            playSound?.Invoke("button");
            buddyEntry = FFView.InstantiateClass(SocialViewAddress, "buddy-add-dialog");
            var panel = SocialRole<VisualElement>(buddyEntry, "buddy-add-window");
            layers.Add(buddyEntry, UiLayer.Dialog);
            buddyEntry.RegisterCallback<GeometryChangedEvent>(_ => {
                if (buddyEntry == null) return;
                float w = buddyEntry.resolvedStyle.width, h = buddyEntry.resolvedStyle.height;
                ScaledRect(panel, new Rect((w - 526) / 2, (h - 164) / 2, 526, 164), RetrobutionLayout.Scale(h), new Vector2(w / 2, h / 2));
            });
            SocialRole<Label>(panel, "buddy-add-title").text = FFStyle.Caption(BuddyText("add_title"));
            var instruction = SocialRole<Label>(panel, "buddy-add-instruction");
            instruction.text = BuddyText("add_instruction");
            var field = SocialRole<TextField>(panel, "buddy-full-name");
            BindSocialButton(panel, "buddy-add-cancel", T("ui.buddy.cancel"),
                () => { playSound?.Invoke("no_button"); CloseBuddyEntry(); });
            void Submit()
            {
                if (socialClient == null || !SocialAvailable || socialSending || buddyEntry == null) return;
                var parts = field.value.Trim().Split(new[] { ' ' }, 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 2 || parts[0].Length > 8 || parts[1].Trim().Length == 0 || parts[1].Trim().Length > 16) {
                    instruction.text = BuddyText("add_name_error"); field.Focus(); return;
                }
                CloseBuddyEntry(); playSound?.Invoke("yes_button");
                _ = SocialSend(() => socialClient.RequestFriendByNameAsync(parts[0], parts[1].Trim(), socialToken));
            }
            var submit = BindSocialButton(panel, "buddy-add-submit", BuddyText("add"), Submit);
            submit.SetEnabled(socialClient != null);
            field.RegisterCallback<KeyDownEvent>(e => { if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) { Submit(); e.StopPropagation(); } });
            chatView.SetEnabled(false); Windows.View.SetEnabled(false); field.Focus();
        }

        void CloseBuddyEntry()
        {
            if (buddyEntry == null) return;
            bool restoreFocus = buddyEntry.focusController?.focusedElement is VisualElement focused && buddyEntry.Contains(focused);
            buddyEntry.RemoveFromHierarchy(); buddyEntry = null;
            bool enabled = !interactionSuspended && gameGuide == null;
            chatView?.SetEnabled(enabled); Windows.View?.SetEnabled(enabled);
            if (restoreFocus && enabled && BuddyVisible) buddyAdd.Focus();
        }

        bool ReceiveBuddyWarp(ProtocolFrame frame)
        {
            if (frame.PacketType != 0x310000c9 && frame.PacketType != 0x310000db && frame.PacketType != 0x31000101) return false;
            bool local = frame.PacketType == 0x31000101;
            Protocol0104.RequireSize(frame.Payload, local ? 1 : frame.PacketType == 0x310000db ? 16 : 12);
            if (warpBuddyUid == 0 || !local && Protocol0104.Read64(frame.Payload, 0) != warpBuddyUid) return true;
            warpBuddyUid = 0;
            if (local) { nextBuddyWarp = Time.unscaledTime + 60; Windows.Close(); }
            else Error?.Invoke(frame.PacketType == 0x310000db ? T("ui.buddy.your_buddy_is_on_a_different_shard") :
                T("ui.buddy.unable_to_warp_to_this_buddy"));
            RefreshBuddy(); return true;
        }
    }
}
