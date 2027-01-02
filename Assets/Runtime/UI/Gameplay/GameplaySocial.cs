using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Network;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        FusionClient socialClient;
        CancellationToken socialToken;
        Func<IEnumerable<WorldEntity>> socialPeers;
        readonly SocialSession social = new();
        readonly HashSet<long> receivedWhispers = new();
        readonly Dictionary<long, long> unreadWhispers = new();
        FriendInfo whisperTarget;
        bool socialSending;
        string socialStatus = "";
        float socialRefreshAt;
        float nextMailCheck;
        public SocialSession Social => social;
        public void ConfigureSocial(FusionClient client, CancellationToken token, Func<IEnumerable<WorldEntity>> peers, IEnumerable<ProtocolFrame> bootstrap)
        {
            socialClient = client; socialToken = token; socialPeers = peers;
            RequestBuddyWarp = client == null ? null : (slot, uid) => client.WarpToBuddyAsync(slot, uid, token);
            RequestSendMail = client == null ? null : (uid, subject, body, taros, items) =>
                client.SendMailAsync(uid, subject, body, taros, items, token);
            SendEditorCommand = client == null ? null : bytes => client.EditWorldAsync(bytes, token);
            buddyMore?.SetEnabled(SocialAvailable);
            foreach (var frame in bootstrap ?? Array.Empty<ProtocolFrame>())
            {
                // Mission overrides can arrive in the same read as the loading acknowledgement.
                if (frame.PacketType == ProtocolAdministration.MissionEdit) ApplyAdminMissionEdit(frame.Payload);
                else if (frame.PacketType == ProtocolAdministration.NpcDialogueEdit) ApplyAdminDialogue(frame.Payload);
                else if (frame.PacketType == ProtocolAdministration.Achievement) ReceiveAchievement(frame.Payload);
                else ReceiveSocial(frame);
            }
            nextMailCheck = Time.unscaledTime + 60;
            UpdateGuideMailNotices(initial: true);
        }
        string SocialTitle => T("ui.social.friends_and_group");
        bool SocialAvailable => socialClient != null && !disposed && !interactionSuspended && !TradeWindowActive && !ServiceActive && !inventoryPending && !MailBusy && !TravelBusy && !serviceFaulted;
        public void OpenSocial()
        {
            if (!SocialAvailable) return;
            bool switchView = selectedPeer != null && Windows.Current == GameplayWindow.Contacts;
            selectedPeer = null;
            if (switchView) Windows.Refresh();
            else if (!Windows.Open(GameplayWindow.Contacts)) return;
            _ = SocialSend(() => socialClient.RefreshFriendsAsync(socialToken));
            socialRefreshAt = Time.unscaledTime + 10;
        }
        void TickSocial()
        {
            if (warpBuddyUid != 0 && Time.unscaledTime >= buddyWarpDeadline)
                EndBuddyWarp("ui.buddy.unable_to_warp_to_this_buddy");
            if (nextBuddyWarp > 0 && Time.unscaledTime >= nextBuddyWarp)
            {
                nextBuddyWarp = 0;
                RefreshBuddy();
            }
            if (selectedPeer != null && Windows.Current == GameplayWindow.Contacts && !IsPresent(selectedPeer)) Windows.Close();
            if (socialClient != null && (Windows.Current == GameplayWindow.Contacts && selectedPeer == null || BuddyVisible) && Time.unscaledTime >= socialRefreshAt)
            { socialRefreshAt = Time.unscaledTime + 10; _ = SocialSend(() => socialClient.RefreshFriendsAsync(socialToken)); RefreshSocial(); }
            if (socialClient != null && !socialSending && Time.unscaledTime >= nextMailCheck)
            { nextMailCheck = Time.unscaledTime + 600; _ = SocialSend(() => socialClient.CheckMailAsync(socialToken)); }
            TickMail();
        }
        async Task SocialSend(Func<Task> action)
        {
            if (disposed || socialSending) return; socialSending = true; RefreshSocial();
            try { await action(); }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!disposed) { socialStatus = error.Message; Error?.Invoke(error.Message); } }
            finally { socialSending = false; if (!disposed) { RefreshSocial(); RefreshTravel(); } }
        }
        public void ReceiveSocial(ProtocolFrame frame)
        {
            if (ReceiveBuddyWarp(frame)) return;
            if (ReceiveMail(frame)) return;
            if(frame.PacketType is 0x310000cb or 0x310000cc)
            {
                Protocol0104.RequireSize(frame.Payload,16);
                if(frame.PacketType==0x310000cb)_=SocialSend(()=>socialClient.RefreshFriendsAsync(socialToken));
                else Error?.Invoke(T("ui.social.unable_to_ignore_player"));
                return;
            }
            if (!ProtocolSocial.TryDecode(frame, out var u)) return;
            social.Apply(u);
            if(u.Members!=null || u.Npcs!=null)RefreshGroupHud();
            if (u.Failed) socialStatus = T("ui.social.server_rejected_the_social_action") + u.Error;
            if (u.Type is ProtocolSocial.WhisperFailed or ProtocolSocial.WhisperMenuFailed)
                Error?.Invoke(socialStatus);
            if (u.Type == 0x310000f0 || u.Type == 0x310000f2) travelStatus = socialStatus;
            if (u.Type == ProtocolSocial.Request || u.Type == ProtocolSocial.NamedRequest || u.Type == ProtocolSocial.Invite)
            {
                bool group = u.Type == ProtocolSocial.Invite;
                Task Answer(bool accept) => group ? socialClient.AnswerGroupAsync(u.Id, accept, socialToken)
                    : u.Type == ProtocolSocial.NamedRequest ? socialClient.AcceptNamedFriendAsync(u.Uid, u.First, u.Last, accept, socialToken)
                    : socialClient.AcceptFriendAsync(u.Id, accept, socialToken);
                if ((!group && !allowBuddyInvites) || (group && !allowGroupInvites) || social.Friends.Any(f=>f!=null && f.Blocked && (u.Id>0 && f.PlayerId==u.Id || u.Uid>0 && f.Uid==u.Uid)))
                { _ = SendInvitationAnswer(Answer, false); return; }
                string host = (socialPeers?.Invoke() ?? Enumerable.Empty<WorldEntity>()).FirstOrDefault(e => e.Kind == WorldEntityKind.Player && e.Id == u.Id)?.Character?.DisplayName
                    ?? social.Friends.FirstOrDefault(f => f?.PlayerId == u.Id)?.Name ?? T("ui.social.a_player");
                var sender=(u.First+" "+u.Last).Trim();
                QueueInvitation(group, sender.Length > 0 ? sender : host, Answer);
            }
            if (u.Type == ProtocolSocial.Added) { socialStatus = T("ui.social.friend_added"); _ = SocialSend(() => socialClient.RefreshFriendsAsync(socialToken)); }
            if (u.Type == ProtocolSocial.Join) socialStatus = T("ui.social.group_joined");
            if (u.Type == 0x31000088) socialStatus = T("ui.social.group_invitation_declined");
            bool groupChat = u.Type == ProtocolSocial.GroupChatOk || u.Type == ProtocolSocial.GroupMenuOk;
            if (u.Type == ProtocolSocial.QueuedWhisper)
            {
                if (u.ToUid != session.Snapshot.CharacterUid) return;
                if (!social.Friends.Any(f => f?.Uid == u.Uid && !f.Blocked)) return;
                if (!receivedWhispers.Add(u.MessageId))
                {
                    if (!unreadWhispers.ContainsValue(u.MessageId)) _ = AcknowledgeWhisper(u.MessageId);
                    return;
                }
            }
            if (groupChat || u.Type is ProtocolSocial.WhisperOk or ProtocolSocial.WhisperMenuOk or ProtocolSocial.QueuedWhisper)
            {
                if (social.Friends.Any(f => f != null && f.Blocked && (groupChat ? f.PlayerId == u.Id : f.Uid == u.Uid || f.Uid == u.ToUid))) return;
                string name = groupChat ? social.Members.FirstOrDefault(m => m.Id == u.Id)?.Name ?? u.Id.ToString()
                    : u.Uid == session.Snapshot.CharacterUid ? session.Snapshot.DisplayName : social.Friends.FirstOrDefault(f => f?.Uid == u.Uid)?.Name ?? u.Uid.ToString();
                var channel = groupChat ? ChatChannel.Group : ChatChannel.Friend;
                bool own = groupChat ? u.Id == session.Snapshot.PlayerId : u.Uid == session.Snapshot.CharacterUid;
                long buddy = groupChat ? 0 : own ? u.ToUid : u.Uid;
                AppendChat(channel, FormatChat("direct", name, u.Text), buddy: buddy, source: channel);
                if (u.MessageId != 0) unreadWhispers.Add(chatSequence, u.MessageId);
                if (!own && !showChatInGame) chatPreview.Reveal();
                if (!own && (DisplayedChannel != channel || !groupChat &&
                    (!BuddyVisible || SelectedChatFriend is { } selected && selected.Uid != buddy)))
                    (groupChat ? groupTab : buddyTab).AddToClassList("ff-chat-unread");
                AppendChat(ChatChannel.All, FormatChat(groupChat ? "group" : "buddy", name, u.Text), source: channel);
                if (!groupChat || u.Id == session.Snapshot.PlayerId)
                    playSound?.Invoke(groupChat || u.Uid == session.Snapshot.CharacterUid ? "outgoing_chat" : "incoming_tell");
            }
            RefreshChat(chatView); RefreshSocial(); RefreshTravel();
        }

        async Task AcknowledgeWhisper(long id)
        {
            if (socialClient == null || disposed) return;
            try { await socialClient.AcknowledgeWhisperAsync(id, socialToken); }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!disposed) Error?.Invoke(error.Message); }
        }
        const string SocialViewAddress = "ui/views/Retrobution/Chat";
        VisualTreeAsset socialRowTemplates;

        static TElement SocialRole<TElement>(VisualElement view, string role) where TElement : VisualElement =>
            FFView.RequireClass<TElement>(view, role);

        TElement CreateSocialRow<TElement>(string role) where TElement : VisualElement
        {
            if (!socialRowTemplates)
                socialRowTemplates = ((TemplateContainer)FFView.InstantiateClass(SocialViewAddress, "social-row-prototypes")).templateSource;
            var row = SocialRole<TElement>(socialRowTemplates.Instantiate(), role);
            row.RemoveFromHierarchy();
            return row;
        }

        static Button BindSocialButton(VisualElement view, string role, string text, Action run, string diagnosticName = null)
        {
            var button = SocialRole<Button>(view, role);
            if (diagnosticName != null) button.name = diagnosticName;
            button.text = FFStyle.Caption(text);
            button.clicked += run;
            FFWidgets.AutoFit(button);
            return button;
        }

        VisualElement BuildSocialView()
        {
            if (selectedPeer != null) return BuildPlayerMenu();
            var view = FFView.InstantiateClass(SocialViewAddress, "social-root");
            var first = SocialRole<TextField>(view, "friend-first");
            var last = SocialRole<TextField>(view, "friend-last");
            first.label = T("ui.social.first");
            last.label = T("ui.social.last");
            SocialRole<Label>(view, "social-title").text = SocialTitle;
            SocialRole<Label>(view, "friend-heading").text = T("ui.social.buddies");
            SocialRole<Label>(view, "group-heading").text = T("ui.social.group");
            var friendEmpty = SocialRole<Label>(view, "friend-empty");
            var groupEmpty = SocialRole<Label>(view, "group-empty");
            friendEmpty.text = T("ui.social.enter_a_player_s_first_and_last");
            groupEmpty.text = FFOne.Content.LocalizationCatalog.Lookup("ui.hud.chat.empty.group", language);
            var groupActions = SocialRole<VisualElement>(view, "social-group-actions");
            BindSocialButton(view, "social-close", "", () => Windows.Close()).tooltip = T("ui.social.close");
            var add = BindSocialButton(view, "friend-add-name", T("ui.social.add_friend"),
                () => _ = SocialSend(() => socialClient.RequestFriendByNameAsync(first.value.Trim(), last.value.Trim(), socialToken)));
            first.RegisterValueChangedCallback(_ => UpdateAdd());
            last.RegisterValueChangedCallback(_ => UpdateAdd());
            var refresh = BindSocialButton(view, "social-refresh", T("ui.social.refresh"),
                () => _ = SocialSend(() => socialClient.RefreshFriendsAsync(socialToken)));
            var leave = BindSocialButton(view, "group-leave", T("ui.social.leave_group"),
                () => _ = SocialSend(() => socialClient.LeaveGroupAsync(socialToken)));
            var groupChat = BindSocialButton(view, "social-group-channel", T("ui.social.group_chat"),
                () => OpenChat(ChatChannel.Group));

            var status = SocialRole<Label>(view, "social-status");
            var list = SocialRole<ScrollView>(view, "friend-list");
            var group = SocialRole<ScrollView>(view, "group-list");
            view.RegisterCallback<GeometryChangedEvent>(_ => PlaceWindow());
            view.userData = (Action)Refresh;
            view.RegisterCallback<AttachToPanelEvent>(_ => Refresh());
            return view;

            void OpenChat(ChatChannel channel, FriendInfo recipient = null)
            {
                if (SocialAvailable && Windows.Open(GameplayWindow.NanoCom))
                    SelectChatChannel(channel, recipient);
            }

            void UpdateAdd()
            {
                add.SetEnabled(socialClient != null && !socialSending && !string.IsNullOrWhiteSpace(first.value) &&
                    !string.IsNullOrWhiteSpace(last.value) && social.Friends.Any(friend => friend == null));
            }

            void Refresh()
            {
                status.text = socialStatus;
                list.Clear();
                bool ready = socialClient != null && !socialSending;
                UpdateAdd();
                refresh.SetEnabled(ready);
                foreach (var friend in social.Friends.Where(friend => friend != null))
                {
                    var row = CreateSocialRow<VisualElement>("social-friend-row");
                    SocialRole<Label>(row, "social-row-name").text = friend.Name +
                        (friend.Blocked ? T("ui.social.blocked") : friend.State != 0 ? T("ui.social.online") : "");
                    BindSocialButton(row, "social-row-chat", T("ui.social.chat"), () => OpenChat(ChatChannel.Friend, friend),
                        "friend-chat-" + friend.Slot).SetEnabled(ready && !friend.Blocked);
                    BindSocialButton(row, "social-row-block", T("ui.social.block"),
                        () => _ = SocialSend(() => socialClient.RemoveFriendAsync(friend.Slot, friend.Uid, true, socialToken)),
                        "friend-block-" + friend.Slot).SetEnabled(ready && !friend.Blocked);
                    BindSocialButton(row, "social-row-remove", friend.Blocked ? T("ui.social.unblock") : T("ui.social.remove"),
                        () => _ = SocialSend(() => socialClient.RemoveFriendAsync(friend.Slot, friend.Uid, false, socialToken)),
                        "friend-remove-" + friend.Slot).SetEnabled(ready);
                    list.Add(row);
                }
                foreach (var peer in (socialPeers?.Invoke() ?? Enumerable.Empty<WorldEntity>())
                    .Where(entity => entity.Kind == WorldEntityKind.Player && entity.Character != null && !entity.Hidden).Take(20))
                {
                    var row = CreateSocialRow<VisualElement>("social-peer-row");
                    SocialRole<Label>(row, "social-peer-name").text = T("ui.social.nearby").WithSuffix(peer.Character.DisplayName);
                    BindSocialButton(row, "social-peer-buddy", T("ui.social.add_friend_2"),
                        () => _ = SocialSend(() => socialClient.RequestFriendAsync(peer.Id, peer.Character.Uid, socialToken)),
                        "friend-nearby-" + peer.Id).SetEnabled(ready);
                    BindSocialButton(row, "social-peer-group", T("ui.social.invite_group"),
                        () => _ = SocialSend(() => socialClient.InviteGroupAsync(peer.Id, socialToken)),
                        "group-invite-" + peer.Id).SetEnabled(ready);
                    list.Add(row);
                }

                friendEmpty.EnableInClassList("social-hidden", list.contentContainer.childCount > 0);
                group.Clear();
                foreach (var member in social.Members)
                {
                    var label = CreateSocialRow<Label>("social-member-row");
                    label.name = "group-member-" + member.Id;
                    label.text = T("ui.social.member").Substitute("{level}", member.Level.ToString())
                        .Substitute("{hp}", member.Hp.ToString()).Substitute("{maxHp}", member.MaxHp.ToString())
                        .Substitute("{name}", member.Name);
                    group.Add(label);
                }
                foreach (var npc in social.Npcs)
                {
                    var row = CreateSocialRow<VisualElement>("social-group-npc-row");
                    var label = SocialRole<Label>(row, "social-group-npc-name");
                    label.name = "group-npc-" + npc.Id;
                    label.text = GameplayWorldAnnotations.NpcName(npc.Type, language) + $"   HP {npc.Hp}";
                    BindSocialButton(row, "social-group-npc-remove", T("ui.social.remove_npc"),
                        () => _ = SocialSend(() => socialClient.KickNpcAsync(npc.Id, socialToken)),
                        "group-npc-kick-" + npc.Id).SetEnabled(ready && !TravelBusy);
                    group.Add(row);
                }
                groupEmpty.EnableInClassList("social-hidden", group.contentContainer.childCount > 0);
                groupActions.EnableInClassList("social-hidden", social.Members.Count == 0);
                leave.SetEnabled(social.Members.Count > 0 && ready);
                groupChat.SetEnabled(GroupChatAvailable);
            }
        }

        void RefreshSocial()
        {
            RefreshBuddy();
            if (Windows.Current == GameplayWindow.Contacts && Windows.View?.userData is Action refresh)
                refresh();
        }

        void DisposeSocial()
        {
            SendEditorCommand = null;
            socialClient = null;
            invitations.Clear();
            currentInvitation = null;
            messageRoot?.RemoveFromHierarchy();
            RemoveGroupHud();
            CloseBuddyEntry();
        }
    }
}
