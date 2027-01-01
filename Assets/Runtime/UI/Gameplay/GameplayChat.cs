using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using FFOne.World;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    // Keep authorship when reusing a row. A player or NPC may say
    // exactly the same thing as a translated notification, even with its prefix.
    internal readonly struct ChatLine
    {
        readonly string literal;
        readonly string key;
        readonly Func<string, string> format;

        public ChatLine(string literal) : this(literal, null, null) { }

        ChatLine(string literal, string key, Func<string, string> format)
        {
            this.literal = literal;
            this.key = key;
            this.format = format;
        }

        public static ChatLine Localized(string key, Func<string, string> format = null) =>
            new(null, key, format);

        public bool IsEmpty => key == null && string.IsNullOrWhiteSpace(literal);

        public string Resolve(string language)
        {
            if (key == null) return literal;
            string text = LocalizationCatalog.Lookup(key, language);
            return format == null ? text : format(text);
        }

        public void Present(TextElement label, string language, string timestamp)
        {
            label.text = timestamp + Resolve(language);
            if (key == null)
            {
                LocalizationTarget.Exclude(label);
                return;
            }
            var render = format;
            LocalizationTarget.Bind(label, key, text => timestamp + (render == null ? text : render(text)));
        }
    }

    public sealed partial class GameplayUiController
    {
        enum ChatChannel { All, Group, Friend }
        readonly List<(long Sequence, ChatLine Text, string Tone, long Buddy, string Time, ChatChannel? Source)>[] chatHistory = { new(), new(), new() };
        readonly List<GameplayChatPresentation.Row> chatRows = new();
        long chatSequence;
        readonly int[] chatColors = { 1, 3, 2 };
        internal event Action<Vector2> ChatResized;
        internal event Action<bool> ChatVisibilityChanged;
        VisualElement chatWindow;
        Button resizeChat, chatToggle, quickChatButton;
        bool showChatInGame = true;
        bool previewingChat;
        ChatChannel DisplayedChannel => previewingChat ? ChatChannel.All : chatChannel;
        int resizePointer = -1;
        bool showChatTimestamp;
        readonly List<string> sentHistory = new();
        int historyCursor;
        ChatChannel chatChannel;
        VisualElement chatView;
        TextField chatInput;
        ChatCommandHints commandHints;
        int chatUserLevel = int.MaxValue;
        Button chatSend;
        Button groupTab, buddyTab;
        ScrollView chatList;
        VisualElement emptyChatChannel;
        Label emptyChatText;
        Image legacyEmptyChatIcon;
        Func<string, Task> sendChat;
        bool chatPending;
        NetworkWorldController locationDebugWorld;
        Label locationDebug;
        public event Action<string> Error;

        public void SetChatSender(Func<string, Task> sender) { sendChat = sender; UpdateChatSend(); }

        void ApplyChatPreferences(JObject options)
        {
            showChatTimestamp = (bool?)options?["display"]?["chat_timestamp"] ?? false;
            if (options?["chat"] is JObject size)
            {
                chatWindow.style.width = (float)size["width"];
                chatWindow.style.height = (float)size["height"];
                showChatInGame = (bool?)size["show_in_game"] ?? true;
                RefreshChatVisibility();
            }
            if (options?["colors"] is not JObject colors) return;
            int general = (int)colors["general"], group = (int)colors["group"], buddy = (int)colors["buddy"];
            if (chatColors[(int)ChatChannel.All] == general && chatColors[(int)ChatChannel.Group] == group &&
                chatColors[(int)ChatChannel.Friend] == buddy) return;
            chatColors[(int)ChatChannel.All] = general;
            chatColors[(int)ChatChannel.Group] = group;
            chatColors[(int)ChatChannel.Friend] = buddy;
            RefreshChat(chatView);
        }

        internal void ConfigureChatCommands(int userLevel, NetworkWorldController world)
        {
            if (DetachedCameraActive) cameraWorld.ExitDetachedCamera();
            cameraWorld = world;
            chatUserLevel = userLevel;
            locationDebugWorld = ChatCommandCatalog.HasAdminAccess(userLevel) ? world : null;
            if (!locationDebugWorld) return;
            locationDebug.schedule.Execute(RefreshLocationDebug).Every(200);
        }

        public void ReceiveChat(ProtocolFrame frame)
        {
            ReceiveAdministration(frame);
            RecordChatTraffic(frame);
            if (frame.PacketType == 0x310000c5 && locationDebugWorld)
            {
                Protocol0104.RequireSize(frame.Payload, 12);
                if (Protocol0104.Read32(frame.Payload, 0) == session.Snapshot.PlayerId)
                    locationDebugWorld.ApplyChatMovementValue(Protocol0104.Read32(frame.Payload, 4), Protocol0104.Read32(frame.Payload, 8));
            }
            if (frame.PacketType == 0x31000054)
            {
                Protocol0104.RequireSize(frame.Payload, 8);
                if (Protocol0104.Read32(frame.Payload, 0) != session.Snapshot.PlayerId) return;
                int code = Protocol0104.Read32(frame.Payload, 4);
                string key = code == 1 ? "ui.chat.command.nano.unknown_server" : code == 2 ? "ui.chat.command.nano.already_owned" : "ui.chat.command.nano.rejected";
                AppendChat(ChatChannel.All, ChatLine.Localized(key, text => text.Replace("{error}", code.ToString())));
                RefreshChat(chatView);
                return;
            }
            if (ReceiveServerChatMessage(frame)) return;
            if (!ProtocolChat.TryDecode(frame, out var message)) return;
            if (message.Kind == ChatMessageKind.Rejected)
            {
                Error?.Invoke(T("ui.hud.chat.rejected").Substitute("{code}", message.ErrorCode.ToString()));
                return;
            }
            bool own = message.PlayerId == session.Snapshot.PlayerId;
            string name = own ? session.Snapshot.DisplayName : socialPeers?.Invoke()?.FirstOrDefault(p => p.Kind == WorldEntityKind.Player && p.Id == message.PlayerId)?.Character?.DisplayName ?? message.PlayerId.ToString();
            AppendChat(ChatChannel.All, FormatChat("local", name, message.Text), source: ChatChannel.All);
            if (showBalloons && frame.PacketType == ProtocolChat.Success)
                GetWorldAnnotations().ShowPlayerBubble(message.PlayerId, message.Text);
            if (own) playSound?.Invoke("outgoing_chat");
            else if (!showChatInGame)
            {
                var friend = social.Friends.FirstOrDefault(f => f != null && f.PlayerId == message.PlayerId);
                if (friend?.Blocked != true && (friend != null || IsGroupMember(message.PlayerId))) chatPreview.Reveal();
            }
            RefreshChat(chatView);
        }

        void ShowRewardChat(GameplayUiState previous, GameplayUiState reward)
        {
            if (reward.IsTutorial || !showNpcMessagesInChat) return;
            foreach (var item in reward.Inventory)
            {
                if (item.ItemType != 9 || !item.IsGainOver(previous.Inventory[item.Slot])) continue;
                int? kind = GameplayUiCatalog.Load().Item(item.ItemType, item.ItemId, language)?.ChestKind;
                if (kind is 0 or 1) AppendChat(ChatChannel.All, ChatLine.Localized(
                    kind == 0 ? "ui.hud.chat.reward.crate" : "ui.hud.chat.reward.egg"));
            }
            AddCurrency("ui.hud.chat.reward.taros", previous.Taros, reward.Taros);
            AddCurrency("ui.hud.chat.reward.fusion_matter", previous.FusionMatter, reward.FusionMatter);
            RefreshChat(chatView);

            void AddCurrency(string key, int before, int total)
            {
                if (total <= before) return;
                AppendChat(ChatChannel.All, ChatLine.Localized(key, text => text
                    .Replace("{amount}", (total - before).ToString()).Replace("{total}", total.ToString())));
            }
        }

        internal void ShowEggPickup(int skill, int buff)
        {
            if (disposed || session.Snapshot.IsTutorial) return;
            string name = GameplayUiCatalog.Load().SkillName(skill, language);
            bool hasPower = !string.IsNullOrWhiteSpace(name);
            var player = session.Snapshot;
            bool fullHealth = buff == ProtocolBuff.Heal && player.Hp == player.MaxHp;
            if (hasPower) rewardCounters.QueueEgg(skill, buff, fullHealth);
            if (!showNpcMessagesInChat) return;
            string key = hasPower
                ? (fullHealth ? "ui.hud.chat.reward.power_full" : "ui.hud.chat.reward.power")
                : (fullHealth ? "ui.hud.chat.reward.coco_full" : "ui.hud.chat.reward.coco");
            AppendChat(ChatChannel.All, ChatLine.Localized(key, text => text.Replace("{name}", name)));
            RefreshChat(chatView);
        }

        internal void RecordEggHealing(int amount)
        {
            if (!disposed) rewardCounters.RecordEggHealing(amount);
        }

        internal void ShowSystemChat(string message)
        {
            // The Error event carries strings. Only recover a source explicitly
            // attached by the catalog, never infer it from server-provided words.
            var source = LocalizedText.Source(message);
            ShowSystemChat(source == null ? new ChatLine(message) : ChatLine.Localized(source.Key, source.Render));
        }

        internal void ShowSystemChat(ChatLine message, bool continuation = false)
        {
            if (disposed || message.IsEmpty) return;
            // CnGuiChat.ReceiveSystem routes type 1 to both general and group history.
            AppendChat(ChatChannel.All, message, "system", continuation: continuation);
            AppendChat(ChatChannel.Group, message, "system", continuation: continuation);
            RefreshChat(chatView);
        }

        ChatLine FormatChat(string channel, string sender, string message) =>
            new(LocalizationCatalog.Lookup("ui.hud.chat.message." + channel, language)
                .Replace("{sender}", sender).Replace("{message}", message));

        void AppendChat(ChatChannel channel, ChatLine text, string tone = null, long buddy = 0, ChatChannel? source = null,
            bool continuation = false)
        {
            var lines = chatHistory[(int)channel];
            // CnGuiChat.AddChatString stamps incoming lines once, even when the display changes.
            string time = GameplayChatPresentation.Timestamp(showChatTimestamp && !continuation);
            while (lines.Count >= GameplayChatPresentation.HistoryLimit)
            {
                // Keep unread deliveries until the buddy tab actually shows them.
                int oldest = channel == ChatChannel.Friend && unreadWhispers.Count > 0
                    ? lines.FindIndex(line => !unreadWhispers.ContainsKey(line.Sequence)) : 0;
                if (oldest < 0) break;
                if (oldest == 0 && chatRows.Count > 0 && chatRows[0].Sequence == lines[0].Sequence)
                {
                    var first = chatRows[0];
                    first.View.RemoveFromHierarchy();
                    chatRows.RemoveAt(0);
                    chatRows.Add(first);
                }
                lines.RemoveAt(oldest);
            }
            lines.Add((++chatSequence, text, tone, buddy, time, source));
        }

        FriendInfo SelectedChatFriend => whisperTarget != null ? social.Friends.FirstOrDefault(f => f != null && !f.Blocked && f.Uid == whisperTarget.Uid) : null;
        bool GroupChatAvailable => socialClient != null && social.Members.Count > 1;
        bool CanSendChat => chatChannel switch {
            ChatChannel.Group => GroupChatAvailable,
            ChatChannel.Friend => socialClient != null && SelectedChatFriend != null,
            _ => sendChat != null
        };
        void UpdateChatSend()
        {
            chatSend?.SetEnabled(CanSendChat && !chatPending && !string.IsNullOrWhiteSpace(chatInput.value));
        }

        void RefreshCommandHints()
        {
            if (chatChannel == ChatChannel.All && chatView.ClassListContains("ff-chat-root--active") &&
                quickMenu == null && prompt == null && !interactionSuspended && !disposed)
                commandHints?.Refresh(language, chatUserLevel);
            else
                commandHints?.Hide();
        }

        void SelectChatChannel(ChatChannel channel, FriendInfo recipient = null)
        {
            if (interactionSuspended || prompt != null || gameGuide != null || session.Snapshot.IsTutorial) return;
            // The tabs remain visible on the HUD even with the chat input folded.
            if (Windows.Current != GameplayWindow.NanoCom && (Windows.IsOpen || !Windows.Open(GameplayWindow.NanoCom))) return;
            CloseQuickChat();
            if (chatChannel != channel || recipient != null) whisperTarget = recipient;
            if (chatChannel != channel)
            {
                playSound?.Invoke("button");
                chatChannel = channel;
                LocalizeChat();
            }
            if (channel == ChatChannel.Group) groupTab.RemoveFromClassList("ff-chat-unread");
            if (channel == ChatChannel.Friend) buddyTab.RemoveFromClassList("ff-chat-unread");
            RefreshChat(chatView);
            chatInput.Focus();
        }

        void BindChat(VisualElement root)
        {
            GameplayChatPresentation.Configure(root);
            locationDebug = FFView.RequireClass<Label>(root, "ff-location-debug");
            FFWidgets.Font(locationDebug, true, 12);
            var input = chatInput = FFView.RequireClass<TextField>(root, "ff-chat-input");
            // Older code-only development builds can still load the previous Chat.uxml.
            if (root.Q(className: "ff-chat-hints") is { } hints)
                commandHints = new ChatCommandHints(hints, input, LocationChoices);
            chatList = FFView.RequireClass<ScrollView>(root, "ff-chat-history");
            BindChatCaret(input);
            FFWidgets.BindTextEditing(input);
            input.maxLength = ProtocolChat.MaximumTextUnits;
            FFWidgets.Font(input, true, 12);
            var send = chatSend = FFView.RequireClass<Button>(root, "ff-chat-send");
            chatToggle = root.Q<Button>(className: "ff-chat-toggle") ?? FFView.RequireClass<Button>(root, "retro-style-fdbbb643ada9247b");
            chatToggle.clicked += ToggleChatVisibility;
            quickChatButton = root.Q<Button>(className: "ff-chat-quick");
            if (quickChatButton != null) quickChatButton.clicked += () => ToggleQuickChat(false);
            else
            {
                // Code-only updates can still have the two-button chat template.
                input.AddToClassList("ff-input");
                chatToggle.RegisterCallback<PointerDownEvent>(evt => {
                    if (evt.button != 1) return;
                    evt.StopPropagation();
                    ToggleQuickChat(false);
                });
            }
            FFView.RequireClass<Button>(root, "ff-chat-emotes").clicked += () => ToggleQuickChat(true);
            groupTab = FFView.RequireClass<Button>(root, "ff-chat-group");
            buddyTab = FFView.RequireClass<Button>(root, "ff-chat-friend");
            groupTab.clicked += () => SelectChatChannel(ChatChannel.Group);
            buddyTab.clicked += () => SelectChatChannel(ChatChannel.Friend);
            FFView.RequireClass<Button>(root, "ff-chat-all").clicked += () => SelectChatChannel(ChatChannel.All);
            var window = chatWindow = FFView.RequireClass<VisualElement>(root, "ff-chat-window");
            BuildBuddy(root);
            emptyChatChannel = root.Q(className: "ff-chat-empty-channel");
            if (emptyChatChannel != null)
                emptyChatText = FFView.RequireClass<Label>(emptyChatChannel, "ff-chat-empty-text");
            else
            {
                // Code-only builds may still load the previous Chat.uxml from Addressables.
                emptyChatChannel = FFWidgets.Group(window, "chat-empty-channel");
                emptyChatChannel.AddToClassList("ff-chat-empty-channel");
                FFStyle.Background(emptyChatChannel, "ui/en/gameplay/chat/empty-state-background", Vector4.zero);
                legacyEmptyChatIcon = FFWidgets.Image(emptyChatChannel, "chat-channel-icon", "ui/en/gameplay/chat/icons/buddy", 10, 15, 29, 29);
                emptyChatText = new Label { pickingMode = PickingMode.Ignore };
                emptyChatText.AddToClassList("ff-chat-empty-text");
                FFWidgets.Font(emptyChatText, true, 12);
                emptyChatText.style.color = Color.white;
                emptyChatText.style.whiteSpace = WhiteSpace.Normal;
                emptyChatText.style.position = Position.Absolute;
                emptyChatText.style.left = 50;
                emptyChatText.style.top = 7;
                emptyChatText.style.right = 5;
                emptyChatChannel.Add(emptyChatText);
            }
            FFWidgets.AutoFit(emptyChatText);
            var resize = resizeChat = FFView.RequireClass<Button>(root, "ff-chat-resize");
            Vector2 initialSize = default, initialPointer = default;
            void LayoutChat()
            {
                float w = window.resolvedStyle.width, h = window.resolvedStyle.height;
                if (!(w > 0 && h > 0)) return;
                root.EnableInClassList("ff-chat-compact", w < 390);
                resize.style.left = w - 29;
                FFWidgets.Rect(emptyChatChannel, w / 16, (h - 53) / 2 - 15, w - w / 8, 60);
                PlaceChat();
            }
            window.RegisterCallback<GeometryChangedEvent>(_ => LayoutChat());
            resize.RegisterCallback<PointerDownEvent>(e => {
                if (e.button != 0 || resizePointer >= 0 || interactionSuspended || prompt != null || gameGuide != null) return;
                resizePointer = e.pointerId;
                initialPointer = e.position;
                initialSize = GameplayChatPresentation.Size(window);
                resize.CapturePointer(e.pointerId);
            }, TrickleDown.TrickleDown);
            resize.RegisterCallback<PointerMoveEvent>(e => {
                if (resizePointer != e.pointerId || !resize.HasPointerCapture(e.pointerId)) return;
                if ((e.pressedButtons & 1) == 0) { FinishChatResize(); return; }
                Vector2 delta = ((Vector2)e.position - initialPointer) / RetrobutionLayout.HudScale(parent.resolvedStyle.height);
                window.style.width = Mathf.Clamp(initialSize.x + delta.x, GameplayChatPresentation.MinimumWidth, GameplayChatPresentation.MaximumWidth);
                window.style.height = Mathf.Clamp(initialSize.y - delta.y, GameplayChatPresentation.MinimumHeight, GameplayChatPresentation.MaximumHeight);
            });
            resize.RegisterCallback<PointerUpEvent>(e => { if (resizePointer == e.pointerId && e.button == 0) FinishChatResize(); });
            resize.RegisterCallback<PointerCaptureOutEvent>(e => { if (resizePointer == e.pointerId) FinishChatResize(); });
            input.RegisterValueChangedCallback(_ => { UpdateChatSend(); RefreshCommandHints(); });
            input.RegisterCallback<FocusInEvent>(_ => RefreshCommandHints());
            input.RegisterCallback<KeyDownEvent>(evt =>
            {
                // A single-line TextField consumes Return before bubbling it back to the field.
                if (evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter)
                {
                    evt.StopImmediatePropagation();
                    if (WindowChangedThisFrame || !input.enabledInHierarchy) return;
                    if (string.IsNullOrWhiteSpace(input.value)) Windows.Close();
                    else if (send.enabledInHierarchy) _ = SubmitChat(input, send);
                    return;
                }
                if (!evt.altKey && !evt.ctrlKey && !evt.commandKey && !evt.shiftKey && commandHints?.HandleKey(evt.keyCode) == true)
                    evt.StopImmediatePropagation();
            }, TrickleDown.TrickleDown);
            send.clicked += () => { playSound?.Invoke("button"); _ = SubmitChat(input, send); };
            input.RegisterCallback<KeyDownEvent>(evt => {
                if (evt.keyCode == KeyCode.UpArrow || evt.keyCode == KeyCode.DownArrow)
                {
                    historyCursor = Mathf.Clamp(historyCursor + (evt.keyCode == KeyCode.UpArrow ? -1 : 1), 0, sentHistory.Count);
                    if (historyCursor < sentHistory.Count) { input.value = sentHistory[historyCursor]; input.SelectRange(input.value.Length, input.value.Length); }
                    evt.StopPropagation();
                }
            });
            UpdateChatSend(); RefreshChat(root);
        }

        static void BindChatCaret(TextField input)
        {
            const int interval = 500;
            const string hidden = "ff-chat-input--caret-hidden";
            var blink = input.schedule.Execute(() => input.ToggleInClassList(hidden)).Every(interval);
            blink.Pause();

            void ShowCaret()
            {
                input.RemoveFromClassList(hidden);
                blink.ExecuteLater(interval);
            }

            void StopBlinking()
            {
                blink.Pause();
                input.RemoveFromClassList(hidden);
            }

            input.RegisterCallback<FocusInEvent>(_ => ShowCaret());
            input.RegisterCallback<FocusOutEvent>(_ => StopBlinking());
            input.RegisterCallback<DetachFromPanelEvent>(_ => StopBlinking());
            input.RegisterCallback<KeyDownEvent>(_ => ShowCaret(), TrickleDown.TrickleDown);
            input.RegisterCallback<PointerDownEvent>(_ => { if (blink.isActive) ShowCaret(); }, TrickleDown.TrickleDown);
        }

        async Task SubmitChat(TextField input, Button send)
        {
            if (chatPending || !CanSendChat || disposed || interactionSuspended || gameGuide != null || prompt != null || session.Snapshot.IsTutorial || Windows.Current != GameplayWindow.NanoCom) return;
            string submitted = input.value;
            string command = submitted.Trim();
            var local = ChatCommandCatalog.Find(command, language);
            if (chatChannel == ChatChannel.All && local?.Kind == ChatCommandKind.CashMall)
            {
                input.SetValueWithoutNotify("");
                Windows.Open(GameplayWindow.CashMall);
                return;
            }
            chatPending = true; send.SetEnabled(false);
            try
            {
                Task request = chatChannel switch {
                    ChatChannel.Friend => socialClient.SendFriendChatAsync(SelectedChatFriend.Slot, SelectedChatFriend.Uid, submitted, socialToken),
                    ChatChannel.Group => socialClient.SendGroupChatAsync(submitted, socialToken),
                    _ => SendWorldChat(submitted)
                };
                await request;
                if (disposed) return;
                RememberChatSubmission(submitted, input);
            }
            catch (Exception error)
            {
                if (disposed) return;
                // Show the error in history while retaining the draft for corrections.
                commandHints?.Hide();
                Error?.Invoke(error.Message);
            }
            finally
            {
                chatPending = false;
                if (!disposed) UpdateChatSend();
            }
        }

        void RememberChatSubmission(string submitted, TextField input)
        {
            sentHistory.Add(submitted);
            if (sentHistory.Count > 20) sentHistory.RemoveAt(0);
            historyCursor = sentHistory.Count;
            // Preserve a newer draft entered while the write was pending.
            if (input.value == submitted) input.SetValueWithoutNotify("");
            if (Windows.Current == GameplayWindow.NanoCom) Windows.Close();
        }

        void FinishChatResize()
        {
            if (resizePointer < 0) return;
            int pointer = resizePointer;
            resizePointer = -1;
            if (resizeChat.HasPointerCapture(pointer)) resizeChat.ReleasePointer(pointer);
            try { ChatResized?.Invoke(GameplayChatPresentation.Size(chatWindow)); }
            catch (System.IO.IOException error) { Error?.Invoke(error.Message); }
            catch (UnauthorizedAccessException error) { Error?.Invoke(error.Message); }
        }

        void ToggleChatVisibility()
        {
            if (interactionSuspended || prompt != null || gameGuide != null || !session.Snapshot.IsActive ||
                session.Snapshot.IsTutorial || Windows.IsOpen && Windows.Current != GameplayWindow.NanoCom) return;
            showChatInGame = !showChatInGame;
            chatPreview.Reset();
            CloseQuickChat();
            RefreshChatVisibility();
            if (Windows.Current == GameplayWindow.NanoCom) chatInput.Focus();
            playSound?.Invoke("button");
            try { ChatVisibilityChanged?.Invoke(showChatInGame); }
            catch (System.IO.IOException error) { Error?.Invoke(error.Message); }
            catch (UnauthorizedAccessException error) { Error?.Invoke(error.Message); }
        }

        void UpdateChatPreview()
        {
            bool folded = !showChatInGame && !session.Snapshot.IsTutorial && !chatView.ClassListContains("ff-chat-root--active");
            bool preview = folded && chatPreview.Visible;
            chatWindow.style.opacity = folded ? chatPreview.Opacity : 1;
            chatWindow.style.visibility = folded && !preview ? Visibility.Hidden : StyleKeyword.Null;
            if (preview == previewingChat) return;
            // All receives a copy of both social channels. Never change the
            // selected recipient or channel just to display incoming messages.
            previewingChat = preview;
            if (chatChannel == ChatChannel.All) return;
            UpdateChatTab();
            RefreshChat(chatView);
        }

        void RefreshChatVisibility()
        {
            UpdateChatPreview();
            chatToggle.EnableInClassList("ff-chat-toggle--hidden", !showChatInGame);
            chatToggle.tooltip = showChatInGame
                ? T("ui.chat.hide_chat_during_gameplay")
                : T("ui.chat.show_chat_during_gameplay");
            if (quickChatButton != null) quickChatButton.tooltip = T("ui.chat.quick_chat");
            else chatToggle.tooltip += T("ui.chat.right_click_for_quick_chat");
        }

        void SetChatActive(bool active)
        {
            if (chatView == null) return;
            active = active && gameGuide == null && !interactionSuspended && !session.Snapshot.IsTutorial;
            CaptureAdministrationTarget(active);
            if (!active) { FinishChatResize(); CloseQuickChat(); CloseBuddyEntry(); }
            // NanoCom owns the shortcuts behind the open chat. Keep its popup menus
            // above those shortcuts but below invitations, guides and modal dialogs.
            var host = layers.Host(active ? UiLayer.Window : UiLayer.Hud);
            if (chatView.parent != host) host.Add(chatView);
            else if (active) chatView.BringToFront();
            RefreshBuddy();
            if (session.Snapshot.IsTutorial) chatInput.SetValueWithoutNotify("");
            GameplayChatPresentation.SetActive(chatView, active);
            LocalizeChat();
            if (active) chatInput.schedule.Execute(() => {
                if (!disposed && !EditingTranslation && quickMenu == null && buddyEntry == null && prompt == null && gameGuide == null && !interactionSuspended && !session.Snapshot.IsTutorial && Windows.Current == GameplayWindow.NanoCom) chatInput.Focus();
            });
        }

        void LocalizeChat()
        {
            if (chatView == null) return;
            GameplayChatPresentation.Localize(chatView, language);
            RefreshChatVisibility();
            UpdateChatTab();
        }

        void UpdateChatTab()
        {
            bool friend = DisplayedChannel == ChatChannel.Friend, group = DisplayedChannel == ChatChannel.Group;
            chatView.EnableInClassList("ff-chat-channel-friend", friend);
            chatView.EnableInClassList("ff-chat-channel-group", group);
            chatView.EnableInClassList("ff-chat-channel-all", !friend && !group);
            RefreshCommandHints();
            string channel = group ? "group" : friend ? "buddy" : "all";
            ChatLine.Localized("ui.hud.chat.channel." + channel)
                .Present(FFView.RequireClass<Label>(chatView, "ff-chat-active-tab-label"), language, null);
            string previous = emptyChatText.text;
            ChatLine.Localized(group ? "ui.hud.chat.empty.group" : "ui.hud.chat.empty.buddy").Present(emptyChatText, language, null);
            if (emptyChatText.text != previous)
            {
                // Switching between empty tabs keeps the same geometry.
                FFWidgets.FitTree(emptyChatChannel);
            }
            if (legacyEmptyChatIcon != null)
                legacyEmptyChatIcon.image = FFWidgets.Texture("ui/en/gameplay/chat/icons/" + (group ? "group" : "buddy"));
        }

        void PlaceChat()
        {
            if (chatView == null) return;
            float height = parent.resolvedStyle.height;
            var size = GameplayChatPresentation.Place(chatView, height);
            rewardCounters.Layout(parent.resolvedStyle.width, height, size);
            if (buddyPanel != null) {
                float scale = RetrobutionLayout.HudScale(height);
                if (!float.IsFinite(height) || height <= 0) return;
                buddyPanel.style.left = size.x * scale; buddyPanel.style.top = height - 150 * scale;
                buddyPanel.style.transformOrigin = new TransformOrigin(0, 0); buddyPanel.style.scale = new Scale(new Vector3(scale, scale, 1));
            }
        }

        void RefreshChat(VisualElement root)
        {
            RefreshBuddy();
            var list = chatList;
            bool empty = DisplayedChannel switch
            {
                ChatChannel.Group => !GroupChatAvailable,
                ChatChannel.Friend => !social.Friends.Any(f => f != null && !f.Blocked),
                _ => false
            };
            root.EnableInClassList("ff-chat-channel-empty", empty);
            if (legacyEmptyChatIcon != null)
            {
                emptyChatChannel.style.display = empty ? DisplayStyle.Flex : DisplayStyle.None;
                list.style.display = empty ? DisplayStyle.None : DisplayStyle.Flex;
            }
            UpdateChatSend();
            int count = 0;
            bool changed = false;
            bool readingWhispers = BuddyVisible && DisplayedChannel == ChatChannel.Friend && unreadWhispers.Count > 0;
            if (!empty)
            {
                long buddy = DisplayedChannel == ChatChannel.Friend ? SelectedChatFriend?.Uid ?? 0 : 0;
                foreach (var line in chatHistory[(int)DisplayedChannel])
                {
                    if (buddy != 0 && line.Buddy != buddy) continue;
                    if (readingWhispers && unreadWhispers.Remove(line.Sequence, out long id)) _ = AcknowledgeWhisper(id);
                    if (count == chatRows.Count) chatRows.Add(new GameplayChatPresentation.Row());
                    var row = chatRows[count++];
                    int? color = line.Source.HasValue ? chatColors[(int)line.Source.Value] : null;
                    if (row.View.parent == null) list.Add(row.View);
                    else if (row.Sequence == line.Sequence && row.Language == language && row.ChannelColor == color) continue;
                    row.Bind(line.Text, language, line.Time, line.Tone, color, line.Sequence);
                    changed = true;
                }
            }
            while (list.contentContainer.childCount > count)
            {
                list.contentContainer.RemoveAt(list.contentContainer.childCount - 1);
                changed = true;
            }
            if (changed) GameplayChatPresentation.ScrollToLatest(list);
            if (readingWhispers) buddyTab.EnableInClassList("ff-chat-unread", unreadWhispers.Count > 0);
        }
    }

    public static class GameplayChatPresentation
    {
        // The options window exposes the first three rows of cnOption.arrayColor.
        static readonly Color[] Palette =
        {
            Color.red, new(1,.6f,0), new(.5f,.66f,0), new(0,.39f,0), new(0,.47f,.47f), new(.5f,0,.5f),
            new(1,1,0), Color.black, Color.magenta, new(1,.78f,0), new(1,1,0), Color.green,
            Color.cyan, new(0,.7f,1), new(.56f,.12f,.35f), new(.39f,.39f,.39f), new(1,.6f,.8f), new(1,.8f,.6f)
        };

        internal static Color PaletteColor(int index) => index < Palette.Length
            ? Palette[index] : ColorPalette.Shade(index - Palette.Length);

        internal static string Timestamp(bool enabled) =>
            enabled ? DateTime.Now.ToString("'['HH:mm:ss'] '", System.Globalization.CultureInfo.InvariantCulture) : null;

        public static void SetActive(VisualElement root, bool active)
        {
            // CnGuiChat.DoChatWindow disables only the history box while idle.
            // Match IMGUI's disabled background without fading received text.
            var background = FFView.RequireClass<VisualElement>(root, "ff-chat-history-area").Q(className: "retro-background");
            if (background != null) background.style.opacity = active ? 1 : .5f;
            var history = FFView.RequireClass<ScrollView>(root, "ff-chat-history");
            history.verticalScrollerVisibility = ScrollerVisibility.AlwaysVisible;
            history.verticalScroller.slider.focusable = active;
            history.verticalScroller.lowButton.focusable = active;
            history.verticalScroller.highButton.focusable = active;
            root.EnableInClassList("ff-chat-root--active", active);
            foreach (string id in new[] { "chat-input", "chat-send", "chat-emotes" })
                FFView.RequireClass<VisualElement>(root, "ff-" + id).style.display = active ? DisplayStyle.Flex : DisplayStyle.None;
            FFView.RequireClass<VisualElement>(root, "ff-chat-inactive-input").style.display = active ? DisplayStyle.None : DisplayStyle.Flex;
        }

        internal const float MinimumWidth = 325;
        internal const float MinimumHeight = 135;
        internal const float MaximumWidth = 550;
        internal const float MaximumHeight = 250;

        // Before UI Toolkit resolves the UXML styles a hidden window can report
        // zero for both dimensions. Keep any explicit player resize on reopening.
        static float Dimension(float resolved, StyleLength inline, float minimum)
        {
            float value = inline.value.value;
            if (inline.value.unit == LengthUnit.Pixel && float.IsFinite(value) && value > 0) return value;
            return float.IsFinite(resolved) && resolved > 0 ? resolved : minimum;
        }

        internal static Vector2 Size(VisualElement panel) => new(
            Dimension(panel.resolvedStyle.width, panel.style.width, 440),
            Dimension(panel.resolvedStyle.height, panel.style.height, 150));

        internal static Vector2 Place(VisualElement root, float height)
        {
            if (!float.IsFinite(height) || height <= 0) return default;
            var panel = FFView.RequireClass<VisualElement>(root, "ff-chat-window");
            float scale = RetrobutionLayout.HudScale(height);
            // Bottom alignment is authored in USS. Feeding rounded heights back into top
            // alternates between two pixel rows at fractional PanelSettings scales.
            panel.style.scale = new Scale(new Vector3(scale, scale, 1));
            return Size(panel);
        }

        internal static void Localize(VisualElement root, string language)
        {
            void SetText(string id, string key) =>
                ChatLine.Localized(key).Present(FFView.RequireClass<Label>(root, "ff-" + id), language, null);
            SetText("chat-all-label", "ui.hud.chat.channel.all");
            SetText("chat-friend-label", "ui.hud.chat.channel.buddy");
            SetText("chat-group-label", "ui.hud.chat.channel.group");
            SetText("chat-active-tab-label", "ui.hud.chat.channel.all");
            var sendLabel = FFView.RequireClass<Button>(root, "ff-chat-send").Q<Label>(className: "retro-text");
            if (sendLabel != null) ChatLine.Localized("ui.hud.chat.submit").Present(sendLabel, language, null);
            SetText("chat-inactive-hint", "ui.hud.chat.inactive");
        }

        internal const int HistoryLimit = 50;

        internal sealed class Row
        {
            public readonly VisualElement View = FFView.InstantiateRoot("ui/views/Retrobution/ChatRow");
            readonly Label label;
            string toneClass;
            public long Sequence { get; private set; }
            public string Language { get; private set; }
            public int? ChannelColor { get; private set; }

            public Row()
            {
                label = FFView.RequireClass<Label>(View, "ff-chat-message");
                label.enableRichText = false;
                FFWidgets.Font(label, true, 12);
            }

            public void Bind(ChatLine line, string language, string timestamp, string tone, int? channelColor, long sequence)
            {
                Sequence = sequence;
                Language = language;
                ChannelColor = channelColor;
                line.Present(label, language, timestamp);
                if (toneClass != null) label.RemoveFromClassList(toneClass);
                toneClass = tone == null ? null : "ff-chat-message--" + tone;
                if (toneClass != null) label.AddToClassList(toneClass);
                label.style.color = channelColor.HasValue
                    ? (Color)new Color32(225, 227, 230, 255) * PaletteColor(channelColor.Value)
                    : StyleKeyword.Null;
            }
        }

        // Trade and tutorial transcripts only append, with no tab or recipient filters.
        internal static void AddLine(ScrollView list, ChatLine line, string language = null, string timestamp = null, string tone = null)
        {
            var content = list.contentContainer;
            Row row;
            if (content.childCount == HistoryLimit)
            {
                row = (Row)content[0].userData;
                row.View.BringToFront();
            }
            else
            {
                row = new Row();
                row.View.userData = row;
                list.Add(row.View);
            }
            row.Bind(line, language, timestamp, tone, null, 0);
        }

        internal static void ScrollToLatest(ScrollView list)
        {
            var content = list.contentContainer;
            if (content.childCount == 0) return;
            // A burst of messages needs one scroll after layout, even if the last row is recycled.
            if (content.userData is IVisualElementScheduledItem scroll) scroll.Resume();
            else content.userData = ScheduleScroll(list);
        }

        static IVisualElementScheduledItem ScheduleScroll(ScrollView list) => list.schedule.Execute(() =>
        {
            if (list.contentContainer.childCount > 0)
                list.verticalScroller.value = list.verticalScroller.highValue;
        });

        public static void Configure(VisualElement root)
        {
            SetActive(root, false);
            var history = FFView.RequireClass<ScrollView>(root, "ff-chat-history");
            history.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            // UI/Navigate also receives WASD. A read-only chat must not consume movement
            // by moving focus between the scroller's buttons.
            root.RegisterCallback<NavigationMoveEvent>(evt =>
            {
                if (!root.ClassListContains("ff-chat-root--active")) evt.StopImmediatePropagation();
            }, TrickleDown.TrickleDown);
            history.focusable = false;
            history.contentContainer.focusable = false;
            history.contentViewport.focusable = false;
            // A line added with the HUD hidden has no measured height until the next layout.
            history.contentContainer.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                if (evt.newRect.height > 0 && evt.oldRect.height != evt.newRect.height)
                    ScrollToLatest(history);
            });
            root.Query<TextElement>().ForEach(text =>
            {
                text.enableRichText = false;
                if (!text.ClassListContains("ff-chat-hints-title")) FFWidgets.Font(text, true, 12);
            });
            // The body/input use Chalet, while largeChatTab and largeChatTab_sel
            // explicitly use JEFFE___12 in fusionfallchatskin.
            foreach (string id in new[] { "chat-all-label", "chat-friend-label", "chat-group-label", "chat-active-tab-label" })
                FFWidgets.Font(FFView.RequireClass<Label>(root, "ff-" + id), false, 12);
        }
    }
}
