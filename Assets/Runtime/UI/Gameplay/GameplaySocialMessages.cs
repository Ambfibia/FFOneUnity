using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Network;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;
using static FFOne.UI.FFWidgets;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        sealed class Invitation
        {
            public string Key, Sender, Icon;
            public Func<bool,Task> Answer;
        }
        readonly Queue<Invitation> invitations=new();
        const int InvitationLifetimeSeconds = 20;
        VisualElement messageRoot, messageCard, groupHud;
        readonly GroupMemberRow[] groupRows = new GroupMemberRow[3];
        VisualElement groupGap, groupNpcRow, groupNpcHealth;
        Label groupNpcName;
        Label invitationExpiration;
        Invitation currentInvitation;
        float invitationStart;
        int invitationSeconds;
        bool expandedInvitation, allowBuddyInvites=true;
        bool InvitationBlocked => DetachedCameraActive || interactionSuspended || gameGuide != null || buddyEntry != null || prompt != null || TradeWindowActive;
        bool CanExpandInvitation => !EditingTranslation && currentInvitation != null && !expandedInvitation && !InvitationBlocked;
        WorldEntity selectedPeer;

        internal bool OpenPlayer(WorldEntity peer)
        {
            if (!SocialAvailable || prompt != null || peer?.Character == null || peer.Kind != WorldEntityKind.Player ||
                peer.Hidden || !peer.Interactable || peer.Hp <= 0 || peer.Id == session.Snapshot.PlayerId) return false;
            selectedPeer = peer;
            if (Windows.Current == GameplayWindow.Contacts) Windows.Refresh();
            else if (!Windows.Open(GameplayWindow.Contacts)) { selectedPeer = null; return false; }
            return true;
        }

        bool IsPresent(WorldEntity peer) => socialPeers?.Invoke()?.Any(entity =>
            entity.Kind == WorldEntityKind.Player && entity.Id == peer.Id && entity.Character?.Uid == peer.Character.Uid &&
            entity.Hp > 0 && !entity.Hidden && entity.Interactable) == true;

        VisualElement BuildPlayerMenu()
        {
            var peer = selectedPeer;
            var root = FFView.InstantiateClass(SocialViewAddress, "player-interaction");
            var panel = SocialRole<VisualElement>(root, "player-menu");
            var name = SocialRole<Label>(panel, "player-name");
            name.text = FFStyle.Caption(peer.Character.DisplayName);
            AutoFit(name);
            BindSocialButton(panel, "player-dismiss", "", () => Windows.Close()).tooltip = T("ui.social_messages.close");
            FriendInfo buddy = null;
            var offer = BindAction("trade", () => OfferTrade(peer.Id));
            var invite = BindAction("group", () => SocialSend(() => socialClient.InviteGroupAsync(peer.Id, socialToken)));
            var add = BindAction("buddy", () => SocialSend(() => socialClient.RequestFriendAsync(peer.Id, peer.Character.Uid, socialToken)));
            var ignore = BindAction("ignore", () => SocialSend(() => buddy == null
                ? socialClient.BlockNearbyAsync(peer.Id, peer.Character.Uid, socialToken)
                : socialClient.RemoveFriendAsync(buddy.Slot, buddy.Uid, true, socialToken)));
            BindAction("close", () => Task.CompletedTask);
            root.RegisterCallback<GeometryChangedEvent>(_ => Place());
            panel.RegisterCallback<GeometryChangedEvent>(_ => Place());
            root.userData = (Action)Refresh;
            Refresh();

            void Place()
            {
                float w = root.layout.width, h = root.layout.height;
                float pw = panel.layout.width, ph = panel.layout.height;
                if (!(w > 0 && h > 0 && pw > 0 && ph > 0)) return;
                float scale = Mathf.Min(RetrobutionLayout.Scale(h), Mathf.Min(w / pw, h / ph));
                panel.style.scale = new Scale(new Vector3(scale, scale, 1));
                panel.style.left = Mathf.Min(.58f * w, w - pw * scale);
                panel.style.top = Mathf.Min(.27f * h, h - ph * scale);
            }

            void Refresh()
            {
                buddy = social.Friends.FirstOrDefault(friend => friend?.Uid == peer.Character.Uid);
                bool ready = !socialSending && SocialAvailable;
                bool hasSlot = social.Friends.Any(friend => friend == null);
                offer.SetEnabled(CanOfferTrade);
                invite.SetEnabled(ready && social.Members.Count < 4 && !IsGroupMember(peer.Id));
                add.SetEnabled(ready && buddy == null && hasSlot);
                ignore.SetEnabled(ready && (buddy == null ? hasSlot : !buddy.Blocked));
            }

            Button BindAction(string key, Func<Task> command) => BindSocialButton(panel, "player-" + key,
                FFOne.Content.LocalizationCatalog.Lookup("ui.player_menu." + key, language), () =>
                {
                    if (WindowChangedThisFrame || Windows.View != root || prompt != null || interactionSuspended) return;
                    playSound?.Invoke("button");
                    Windows.Close();
                    if (IsPresent(peer)) _ = command();
                });
            return root;
        }

        string InvitationText(string suffix) => FFOne.Content.LocalizationCatalog.Lookup(
            currentInvitation.Key + suffix, language).Substitute("{name}", currentInvitation.Sender)
                .Substitute("{seconds}", invitationSeconds.ToString());

        void QueueInvitation(bool group, string sender, Func<bool,Task> answer)
        {
            invitations.Enqueue(new Invitation {
                Key = group ? "ui.nanocom.group." : "ui.nanocom.buddy.", Sender = sender, Answer = answer,
                Icon = group ? "ui/en/gameplay/system/messicon_group" : "ui/en/gameplay/nanocom/messicon_buddy"
            });
            TickInvitations();
        }

        void TickInvitations()
        {
            if(currentInvitation==null)
            {
                // Wait for the first actionable frame. Later overlays must not restart or pause the countdown.
                if (invitations.Count == 0 || InvitationBlocked)
                {
                    ShowMissionLine();
                    return;
                }
                currentInvitation=invitations.Dequeue(); invitationStart=Time.unscaledTime; expandedInvitation=false;
                invitationSeconds = InvitationLifetimeSeconds;
                messageCard = GameplayNanoComMessage.Create(minimap, InvitationText("compact_title"),
                    InvitationText("compact_body"), GameplayNanoComMessage.InvitationFrame, currentInvitation.Icon, ExpandInvitation);
                messageRoot = messageCard;
                messageRoot.name = "nanocom-invitation";
                RefreshMissionNotificationVisibility();
                playSound?.Invoke("comm_slidein");
            }
            float age=Time.unscaledTime-invitationStart;
            if (age >= InvitationLifetimeSeconds) { _ = AnswerInvitation(false, false); return; }
            int remainingSeconds = Mathf.CeilToInt(InvitationLifetimeSeconds - age);
            if (remainingSeconds != invitationSeconds)
            {
                invitationSeconds = remainingSeconds;
                if (expandedInvitation) invitationExpiration.text = InvitationText("expiration");
                else ((NanoComMessageCard)messageCard).Body.text = InvitationText("compact_body");
            }
            if(expandedInvitation)
            {
                float w=parent.resolvedStyle.width,h=parent.resolvedStyle.height;
                if(!float.IsFinite(w) || !float.IsFinite(h))return;
                float scale=FrontendLayout.UiScale(h);
                ScaledRect(messageCard,new Rect((w-520)/2,(h-164)/2,520,164),scale,new Vector2(w/2,h/2));
            }
            else GameplayNanoComMessage.Place(messageCard, age);
        }

        void ExpandInvitation()
        {
            if (!CanExpandInvitation) return;
            const string view = "ui/views/Retrobution/NanoCom";
            var dialog = FFView.InstantiateClass(view, "nanocom-invitation-dialog");
            var card = FFView.RequireClass<VisualElement>(dialog, "nanocom-invitation-panel");
            FFView.RequireClass<Image>(card, "nanocom-invitation-icon").image = Texture(currentInvitation.Icon);
            var title = FFView.RequireClass<Label>(card, "nanocom-invitation-title");
            title.text = FFStyle.Caption(InvitationText("expanded_title"));
            AutoFit(title);
            FFView.RequireClass<Label>(card, "nanocom-invitation-body").text = InvitationText("invitation");
            invitationExpiration = FFView.RequireClass<Label>(card, "nanocom-invitation-expiration");
            invitationExpiration.text = InvitationText("expiration");
            var decline = FFView.RequireClass<Button>(card, "nanocom-invitation-decline");
            var accept = FFView.RequireClass<Button>(card, "nanocom-invitation-accept");
            decline.text = T("ui.social_messages.decline");
            accept.text = T("ui.social_messages.accept");
            decline.clicked += () => _ = AnswerInvitation(false, true);
            accept.clicked += () => _ = AnswerInvitation(true, true);
            AutoFit(decline);
            AutoFit(accept);
            messageRoot.RemoveFromHierarchy();
            messageRoot = dialog;
            messageCard = card;
            expandedInvitation = true;
            layers.Add(dialog, UiLayer.Dialog);
            FocusWindow(dialog, decline);
            InputGateChanged?.Invoke(); TickInvitations();
        }

        async Task AnswerInvitation(bool accepted,bool clicked)
        {
            var request=currentInvitation;
            if(request==null)return;
            currentInvitation=null; expandedInvitation=false; messageRoot.RemoveFromHierarchy(); messageRoot=null;
            invitationExpiration = null;
            if(clicked)playSound?.Invoke(accepted?"yes_button":"no_button");
            if (invitations.Count == 0)
            {
                if (missionDialogue != null) playSound?.Invoke("comm_slidein");
                else if (missionLines.Count == 0) playSound?.Invoke("comm_slideout");
                else ShowMissionLine();
            }
            InputGateChanged?.Invoke();
            await SendInvitationAnswer(request.Answer, accepted);
        }

        async Task SendInvitationAnswer(Func<bool, Task> answer, bool accepted)
        {
            try { await answer(accepted); }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!disposed) Error?.Invoke(error.Message); }
        }

        void OnInvitationKey(KeyDownEvent evt)
        {
            if (!CanExpandInvitation) return;
            if (evt.target is VisualElement element && (element is TextField || element.GetFirstAncestorOfType<TextField>() != null)) return;
            if (evt.keyCode != KeyCode.Return && evt.keyCode != KeyCode.KeypadEnter) return;
            ExpandInvitation();
            evt.StopImmediatePropagation();
        }

        sealed class GroupMemberRow
        {
            public readonly VisualElement View;
            readonly Label name, level, nanoName;
            readonly VisualElement health, nano, nanoHealth;
            readonly Image nanoSkill;

            public GroupMemberRow(VisualElement view)
            {
                View = view;
                name = SocialRole<Label>(view, "party-name");
                level = SocialRole<Label>(view, "party-level");
                health = SocialRole<VisualElement>(view, "party-member-health");
                nano = SocialRole<VisualElement>(view, "party-nano");
                nanoName = SocialRole<Label>(nano, "party-nano-name");
                nanoHealth = SocialRole<VisualElement>(nano, "party-nano-health");
                nanoSkill = SocialRole<Image>(nano, "party-nano-skill");
            }

            public void Bind(GroupMember member, string language)
            {
                name.text = member.Name;
                level.text = member.Level.ToString();
                health.style.width = 186 * Mathf.Clamp01((float)member.Hp / Mathf.Max(1, member.MaxHp));
                nano.EnableInClassList("social-hidden", member.NanoId <= 0);
                if (member.NanoId <= 0)
                {
                    nanoName.text = "";
                    nanoHealth.style.width = 0;
                    nanoSkill.image = null;
                    return;
                }
                var catalog = GameplayUiCatalog.Load();
                nanoName.text = catalog.Nano(member.NanoId, language)?.Name ?? "";
                nanoHealth.style.width = 109 * Mathf.Clamp01(member.NanoStamina / 150f);
                nanoSkill.image = Texture(catalog.SkillIcon(member.NanoSkill));
            }
        }

        void PlaceGroupHud(GeometryChangedEvent change)
        {
            // Both siblings share the player scale. Use their unscaled layout so a
            // countdown or a second row of effects clears the first group member.
            float offset = Hud.StatusEffects.layout.yMax + 4 - groupHud.layout.yMin;
            if (float.IsFinite(offset)) groupHud.style.translate = new Translate(0, Mathf.Max(0, offset));
        }

        void RemoveGroupHud()
        {
            if (groupHud?.parent == null) return;
            Hud.StatusEffects.UnregisterCallback<GeometryChangedEvent>(PlaceGroupHud);
            groupHud.UnregisterCallback<GeometryChangedEvent>(PlaceGroupHud);
            groupHud.RemoveFromHierarchy();
            groupHud.Clear();
        }

        void RefreshGroupHud()
        {
            if (social.Members.Count == 0 && social.Npcs.Count == 0)
            {
                RemoveGroupHud();
                return;
            }
            groupHud ??= FFView.InstantiateClass(SocialViewAddress, "party-hud");
            if (groupHud.parent == null)
            {
                Hud.StatusEffects.RegisterCallback<GeometryChangedEvent>(PlaceGroupHud);
                groupHud.RegisterCallback<GeometryChangedEvent>(PlaceGroupHud);
                Hud.PlayerStatus.Add(groupHud);
            }
            int rows = 0;
            for (int i = 0; i < social.Members.Count && rows < groupRows.Length; i++)
            {
                var member = social.Members[i];
                if (member.Id == session.Snapshot.PlayerId) continue;
                var row = groupRows[rows] ??= new GroupMemberRow(CreateSocialRow<VisualElement>("party-member-row"));
                row.Bind(member, language);
                if (row.View.parent == null) groupHud.Insert(rows, row.View);
                rows++;
            }
            for (int i = rows; i < groupRows.Length; i++)
                groupRows[i]?.View.RemoveFromHierarchy();

            // The four-player roster reserves the local player's row above the NPC.
            if (social.Npcs.Count > 0 && rows < social.Members.Count)
            {
                groupGap ??= CreateSocialRow<VisualElement>("party-gap");
                if (groupGap.parent == null) groupHud.Insert(rows, groupGap);
            }
            else groupGap?.RemoveFromHierarchy();
            if (social.Npcs.Count == 0)
            {
                groupNpcRow?.RemoveFromHierarchy();
                return;
            }
            if (groupNpcRow == null)
            {
                groupNpcRow = CreateSocialRow<VisualElement>("party-npc-row");
                groupNpcName = SocialRole<Label>(groupNpcRow, "party-npc-name");
                groupNpcHealth = SocialRole<VisualElement>(groupNpcRow, "party-npc-hp");
            }
            var npc = social.Npcs[0];
            var definition = WorldNpcCatalog.Load().Find(npc.Type);
            groupNpcName.text = GameplayWorldAnnotations.NpcName(npc.Type, language, definition);
            groupNpcHealth.style.width = 180 * Mathf.Clamp01((float)npc.Hp / Mathf.Max(1, definition?.MaxHp ?? npc.Hp));
            if (groupNpcRow.parent == null) groupHud.Add(groupNpcRow);
        }
    }
}
