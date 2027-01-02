using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Gameplay;
using FFOne.Network;
using FFOne.Content;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        internal Action<int, bool> NanoComPresented;
        internal Func<int, NetworkEntityView> MissionSpeaker;
        internal Action<int, string, Transform> MissionVoiceRequested;
        internal Action<string> FirstUseVoice;
        Func<int, System.Threading.Tasks.Task> recordFirstUse;
        readonly ulong[] seenFirstUse = new ulong[2];
        readonly Queue<(int condition, bool playVoice)> firstUseHints = new();
        bool firstUseHintsEnabled = true;
        VisualElement worldWelcome;
        float welcomeSecondsLeft;

        internal void ConfigureFirstUse(WorldEntry entry, Func<int, System.Threading.Tasks.Task> record)
        {
            firstUseHints.Clear();
            DismissWorldWelcome();
            seenFirstUse[0] = unchecked((ulong)Protocol0104.Read64(entry.RawLoadData, 2540));
            seenFirstUse[1] = unchecked((ulong)Protocol0104.Read64(entry.RawLoadData, 2548));
            recordFirstUse = record;
        }

        void CheckRewardHints(GameplayUiState previous, GameplayUiState reward)
        {
            // Only a server reward adds loot. Moving existing items between slots is not a pickup.
            if (reward.Inventory.Any(item => item.IsGainOver(previous.Inventory[item.Slot])))
                CheckFirstUse(2);
        }

        internal void WelcomeToWorld(bool fromTutorial)
        {
            var state = session.Snapshot;
            // The tutorial already introduces the destination. Keep the written objective
            // without a second voice-over or the returning player's login greeting.
            if (!fromTutorial)
            {
                if (trackedObjective != null)
                {
                    objectiveVisibility.ShowLoginReminder();
                    UpdateObjectiveVisibility();
                }
                QueueGuideMessage(state.Guide, false, login: true);
            }
            if (state.Level <= 1 && state.MapNumber == 0) CheckFirstUse(46, playVoice: !fromTutorial);
        }

        internal void CheckFirstUse(int condition, bool playVoice = true)
        {
            if (!firstUseHintsEnabled || recordFirstUse == null || session.Snapshot.IsTutorial || condition < 1 || condition > 128) return;
            int index = (condition - 1) / 64;
            ulong mask = 1UL << ((condition - 1) % 64);
            if ((seenFirstUse[index] & mask) != 0 || string.IsNullOrEmpty(GameplayUiCatalog.Load().FirstUseMessage(condition, language).message)) return;
            seenFirstUse[index] |= mask;
            _ = RecordFirstUse(condition, index, mask);
            firstUseHints.Enqueue((condition, playVoice));
        }

        async System.Threading.Tasks.Task RecordFirstUse(int condition, int index, ulong mask)
        {
            try { await recordFirstUse(condition); }
            catch (Exception ex) when (!disposed)
            {
                seenFirstUse[index] &= ~mask;
                if (ex is not OperationCanceledException) Error?.Invoke(ex.Message);
            }
            catch (Exception) when (disposed) { }
        }
        MissionCall delayedGreeting;
        float greetingDue;

        internal void QueueGuideMessage(int guide, bool levelUp, bool login = false)
        {
            int npc = GuideMailNpc(guide);
            if (npc <= 0) return;
            string text = GameplayUiCatalog.Load().MentorMessage(guide, levelUp, language, guideMails.Any(mail => mail.Offer));
            if (string.IsNullOrWhiteSpace(text)) return;
            var call = new MissionCall(npc, text, language);
            // ReceiveStartGames checks the welcome flag before CheckFirstUse records it.
            if (login && (seenFirstUse[0] & (1UL << 45)) == 0)
            {
                delayedGreeting = call;
                greetingDue = Time.time + 8;
            }
            else EnqueueMissionCall(call);
        }
        internal void ShowNanoAcquisition(int id)
        {
            var item = GameplayUiCatalog.Load().Nano(id, language);
            if (item == null) return;
            playSound?.Invoke("nano_creation");
            // The Past rewards can arrive while the destination camera is still loading.
            if (interactionSuspended || !NanoRewardWorld || !NanoRewardWorld.LocalReady) rewardRecoveryChecked = false;
            else if (session.Snapshot.Nanos.Any(nano => nano.Id == id && nano.SkillId == 0)) StartNanoReward(id);
            if (showNpcMessagesInChat)
            {
                string name = item.Name;
                AppendChat(ChatChannel.All, ChatLine.Localized("ui.hud.chat.reward.nano", text => text.Replace("{name}", name)));
                RefreshChat(chatView);
            }
        }
        readonly Queue<MissionCall> missionLines = new();
        readonly GameplayJournalNotice journalNotice = new();
        VisualElement missionDialogue;
        WorldEntity conversationNpc;
        VisualElement conversationBlackout;
        IVisualElementScheduledItem conversationReveal;
        DialogueCameraMode DialogueMode => NanoRewardWorld ? NanoRewardWorld.DialogueMode : DialogueCameraMode.Normal;

        void ApplyConversationCamera()
        {
            Windows.View?.EnableInClassList("npc-dialogue-fullscreen", DialogueMode != DialogueCameraMode.Normal);
            if (DialogueMode != DialogueCameraMode.Stationary) return;
            conversationReveal?.Pause();
            conversationBlackout?.RemoveFromHierarchy();
        }

        // Only the letterboxed menus own the world view. Vendor, barber and
        // transport screens use their own portraits and preview cameras.
        internal int? ConversationNpcId => (Windows.Current is GameplayWindow.NpcMissions or GameplayWindow.Journal ||
            Windows.View?.ClassListContains("npc-service-root") == true) ? conversationNpc?.Id : null;

        bool CanShowMissionMessage => !DetachedCameraActive && Windows.Current is null or GameplayWindow.NanoCom &&
            conversationNpc == null && currentInvitation == null && !interactionSuspended && prompt == null && rewardView == null;

        bool CanShowMissionNotice => CanShowMissionMessage && !OverlayBlocksInput && !hideHud && launcherHud == null &&
            missionDialogue == null && missionLines.Count == 0 && delayedGreeting == null;

        void TickMissionNotices(float delta)
        {
            if (!journalNotice.Pending && pendingGuideMail.Count == 0) return;
            var above = groupHud != null && groupHud.childCount > 0 ? groupHud[groupHud.childCount - 1] : Hud.StatusEffects;
            var below = locationDebug.resolvedStyle.display == DisplayStyle.Flex && chatWindow.visible
                ? locationDebug : chatWindow;
            var parent = layers.Host(UiLayer.Hud);
            bool visible = CanShowMissionNotice;
            // The frame in which the journal expires cannot also use up the letter's reading time.
            float mailDelta = journalNotice.Pending ? 0 : delta;
            journalNotice.Tick(parent, language, delta, visible, above, below);
            TickGuideMailNotice(parent, mailDelta, visible && !journalNotice.Pending && !TravelBusy, above, below);
        }

        async System.Threading.Tasks.Task ReportConversation(int npc, bool active)
        {
            if (socialClient == null || !socialClient.IsWorldLoaded || socialToken.IsCancellationRequested) return;
            try { await socialClient.InteractNpcAsync(npc, active, socialToken); }
            catch (Exception error)
            {
                if (!disposed && !socialToken.IsCancellationRequested) Error?.Invoke(error.Message);
            }
        }

        void ClearConversation()
        {
            if (conversationNpc != null)
            {
                _ = ReportConversation(conversationNpc.Id, false);
                worldAnnotations?.EndConversation(conversationNpc.Id, showBalloons);
                var actor = ResolveServiceNpc?.Invoke(conversationNpc.Id);
                if (actor) actor.InConversation = false;
            }
            conversationNpc = null;
            missionMenuParent = null;
        }

        void UpdateNpcConversation()
        {
            if (disposed) return;
            ApplyConversationCamera();
            WorldEntity next = Windows.Current switch {
                GameplayWindow.NpcServices => serviceMenuNpc,
                GameplayWindow.NpcMissions => missionMenuNpc,
                GameplayWindow.Travel => travelNpc,
                GameplayWindow.Service => serviceNpc,
                GameplayWindow.Barber => barberNpc,
                GameplayWindow.Journal => missionNpc,
                GameplayWindow.Mentor => conversationNpc,
                _ => null
            };
            if (next?.Id == conversationNpc?.Id) return;
            var previous = conversationNpc;
            ClearConversation();
            conversationNpc = next;
            if (next != null)
            {
                _ = ReportConversation(next.Id, true);
                var actor = ResolveServiceNpc?.Invoke(next.Id);
                if (actor) actor.InConversation = true;
            }
            if (ConversationNpcId.HasValue || previous != null &&
                previousWindow is GameplayWindow.NpcServices or GameplayWindow.NpcMissions or GameplayWindow.Journal &&
                ConversationCamera.FadeOnExit(WorldNpcCatalog.Load().Find(previous.NpcType)?.Category ?? 0))
                RevealConversation();
            if (next == null)
            {
                if (previous != null)
                {
                    if (previousWindow is not (GameplayWindow.Service or GameplayWindow.Travel or GameplayWindow.Journal))
                        playSound?.Invoke("close_screen");
                    ServiceVoice?.Invoke(previous, "Farewell");
                }
                ShowMissionLine();
                return;
            }
            if (Windows.Current is not (GameplayWindow.Service or GameplayWindow.Journal)) playSound?.Invoke("open_screen");
            var rules = WorldMissionCatalog.Load();
            var state = session.Snapshot;
            bool quest = MissionRules.HasReadyMission(next.NpcType, rules, state);
            var speaker = WorldNpcCatalog.Load().Find(next.NpcType);
            nextBark[next.Id] = Time.unscaledTime + 15;
            string greeting = speaker == null ? null : SpeechText(
                "content.tabledata.npc.npc_string." + speaker.GreetingId + ".str_comment", speaker.Greeting);
            // A shop or portal can also offer a mission. Keep its actual quest
            // dialogue and any authored directions in chat, without a greeting balloon.
            if (speaker?.IsVendor == true || speaker?.Category == 5 ||
                travelCatalog?.Warps.Any(w => w.Npc == next.NpcType) == true)
            {
                worldAnnotations?.DismissGreeting(next.Id);
                if (showNpcMessagesInChat && !string.IsNullOrWhiteSpace(greeting))
                    AppendNpcChat(NpcSpeaker(next.NpcType), greeting);
            }
            else if (string.IsNullOrWhiteSpace(greeting))
            {
                worldAnnotations?.DismissGreeting(next.Id);
            }
            else if (ConversationNpcId.HasValue)
            {
                GetWorldAnnotations().ShowNpcGreeting(next, greeting);
                if (showNpcMessagesInChat) AppendNpcChat(NpcSpeaker(next.NpcType), greeting);
            }
            else PublishNpcSpeech(next, greeting);
            ServiceVoice?.Invoke(next, quest ? "QGreeting" : "Greeting");
        }

        void RevealConversation()
        {
            if (DialogueMode == DialogueCameraMode.Stationary) return;
            // The blackout covers the menu and survives closing or replacing it.
            if (conversationBlackout == null)
            {
                conversationBlackout = FFView.InstantiateRoot("ui/views/Retrobution/DialogueFade");
                conversationBlackout.AddToClassList("npc-conversation-entering");
            }
            conversationReveal?.Pause();
            if (conversationBlackout.parent == null) layers.Add(conversationBlackout, UiLayer.Cinematic);
            conversationBlackout.style.opacity = 1;
            // Loading the menu can span a slow frame. Start at the first panel
            // update so the cut is always covered, even on first interaction.
            float? start = null;
            conversationReveal = conversationBlackout.schedule.Execute(() =>
            {
                start ??= Time.unscaledTime;
                float opacity = ConversationCamera.FadeOpacity(Time.unscaledTime - start.Value);
                conversationBlackout.style.opacity = opacity;
                if (opacity > 0) return;
                conversationReveal.Pause();
                conversationBlackout.RemoveFromHierarchy();
            }).Every(1);
        }
        static readonly string[] BarkFields = { "str_name", "str_comment", "str_comment1", "str_comment2" };
        const double BarkCooldownSeconds = 10 * 60;
        readonly Dictionary<string, double> spokenBarks = new(StringComparer.Ordinal);
        readonly Dictionary<int, float> nextBark = new();
        float nextBarkScan;
        int missionBarkSeconds;

        string SpeechText(string key, string fallback)
        {
            string localized = LocalizationCatalog.Lookup(key, language);
            return localized == key ? fallback : localized;
        }

        internal void OnNpcHeadLanding(NetworkEntityView actor)
        {
            if (!disposed && actor && !actor.Entity.Scenery)
                PublishNpcSpeech(actor.Entity, actor.Definition.HeadReply(language));
        }

        void PublishNpcSpeech(WorldEntity speaker, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (showBalloons) GetWorldAnnotations().ShowNpcBubble(speaker, text);
            if (showNpcMessagesInChat) AppendNpcChat(NpcSpeaker(speaker.NpcType), text);
        }

        internal void TickAmbientBarks(NetworkWorldController world)
        {
            if (!world || !world.LocalReady || !world.Replicas || serviceClient == null ||
                disposed || session.Snapshot.Hp <= 0 || Time.unscaledTime < nextBarkScan) return;
            float now = Time.unscaledTime;
            nextBarkScan = now + 1;
            if (++missionBarkSeconds >= 20)
            {
                missionBarkSeconds = 0;
                var completed = session.Snapshot.CompletedMissions;
                if (completed.Count > 0)
                {
                    // Roll one completed mission before testing whether it has a line for any nearby NPC.
                    int mission = completed[UnityEngine.Random.Range(0, completed.Count)];
                    var task = WorldMissionCatalog.Load().Tasks.FirstOrDefault(row => row.MissionId == mission && row.IsFinal);
                    if (task != null && task.BarkerTextIds.Any(text => text > 0))
                    {
                        var npc = world.Replicas.Actors.FirstOrDefault(actor =>
                            GameplayMissionProgression.InSpeechRange(actor, world.Player.position) &&
                            actor.Definition?.BarkerType is >= 1 and <= 4 && task.BarkerTextIds[actor.Definition.BarkerType - 1] > 0);
                        if (npc) _ = SendBark(npc.Entity.Id, task.TaskId, true);
                    }
                }
            }
            foreach (var actor in world.Replicas.Actors)
            {
                var entity = actor.Entity;
                var sets = actor.Definition?.BarkSets;
                if (sets == null || sets.Length == 0 || entity.Hidden || entity.Scenery || entity.Hp <= 0 ||
                    (world.Player.position - actor.transform.position).sqrMagnitude >= 100) continue;
                // Roll on approach too. A short walk past an NPC can take less than one bark period.
                if (nextBark.TryGetValue(entity.Id, out float due) && now < due) continue;
                nextBark[entity.Id] = now + 15;
                if (UnityEngine.Random.Range(0, 100) < 10)
                    _ = SendBark(entity.Id, sets[UnityEngine.Random.Range(0, sets.Length)]);
            }
        }

        async System.Threading.Tasks.Task SendBark(int npc, int number, bool mission = false)
        {
            try { await (mission ? serviceClient.RequestMissionBarkAsync(number, npc, serviceToken) :
                serviceClient.RequestAmbientBarkAsync(npc, number, serviceToken)); }
            catch (OperationCanceledException) when (serviceToken.IsCancellationRequested) { }
            catch (Exception e) { if (!disposed) Debug.LogWarning("Could not request NPC speech: " + e.Message); }
        }

        internal void ReceiveNpcSpeech(ProtocolFrame frame)
        {
            if (frame.PacketType is not (FusionClient.AmbientBarkReply or FusionClient.MissionBarkReply)) return;
            bool ambient = frame.PacketType == FusionClient.AmbientBarkReply;
            if (frame.Payload.Length != (ambient ? 12 : 8)) throw new ProtocolException("Invalid NPC speech payload.");
            int id = Protocol0104.Read32(frame.Payload,0), number = Protocol0104.Read32(frame.Payload,4);
            var actor = ResolveServiceNpc?.Invoke(id);
            if (!actor || actor.Entity.Hidden || actor.Entity.Hp <= 0 || number <= 0) return;
            // Mission barks are ambient reactions to previously completed missions.
            if (conversationNpc != null || interactionSuspended || Windows.IsOpen || (!showBalloons && !showNpcMessagesInChat)) return;
            string text;
            if (ambient)
            {
                int line = Protocol0104.Read32(frame.Payload, 8);
                if (line < 0 || line >= BarkFields.Length || !actor.Definition.BarkSets.Contains(number)) return;
                string source = WorldNpcCatalog.Load().BarkLine(number, line);
                if (string.IsNullOrWhiteSpace(source)) return;
                text = SpeechText("content.tabledata.npc.npc_barker." + number + "." + BarkFields[line], source);
            }
            else text = GameplayUiCatalog.Load().MissionLine(number, language);
            if (TryRecordBark(text, Time.realtimeSinceStartupAsDouble)) PublishNpcSpeech(actor.Entity, text);
        }

        internal bool TryRecordBark(string text, double now)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            // Different NPCs and source strings can share the same translated line.
            string key = string.Join(" ", text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
            if (spokenBarks.TryGetValue(key, out double last) && now - last < BarkCooldownSeconds) return false;
            spokenBarks[key] = now;
            return true;
        }

        public void QueueMissionDialogue(int task, GameplayMissionEdge edge)
        {
            if (disposed) return;
            var definition = WorldMissionCatalog.Load().Find(task);
            if (definition?.IsTechnical == true) return;
            journalNotice.OnMissionEdge(definition, edge);
            var dialogue = GameplayMissionProgression.Dialogue(definition, edge);
            if (dialogue == null) return;
            PublishMissionSpeech(definition, edge, dialogue);
            var call = MissionCall.FromTask(definition, edge, language);
            if (call != null) EnqueueMissionCall(call);
            ReceiveMissionLetter(definition, edge, dialogue);
        }

        void PublishMissionSpeech(WorldMissionDefinition task, GameplayMissionEdge edge, WorldMissionDialogue dialogue)
        {
            bool handIn = edge is GameplayMissionEdge.Success or GameplayMissionEdge.Complete;
            if (edge == GameplayMissionEdge.Start && task.IsFirst && task.GiverNpc == conversationNpc?.NpcType)
                worldAnnotations?.DismissQuestSpeech(conversationNpc);

            int speakerType = dialogue.BubbleNpc;
            var catalog = GameplayUiCatalog.Load();
            string message = catalog.DialogueLine(task, edge, true, language);
            bool deliveryReply = false;
            // A delivery can end with the destination character speaking, while
            // the rescued companion's reply introduces the next journal entry.
            if (edge == GameplayMissionEdge.Start && task.DeliveredEscort > 0 && task.JournalNpc > 0 &&
                dialogue.MessageString <= 0 && dialogue.BubbleString <= 0 &&
                GameplayMissionProgression.SameMissionSpeaker(WorldNpcCatalog.Load().Find(task.JournalNpc),
                    WorldNpcCatalog.Load().Find(task.DeliveredEscort)))
            {
                speakerType = task.DeliveredEscort;
                message = catalog.Mission(task.TaskId, language)?.ActiveDescription;
                deliveryReply = true;
            }
            // Some turn-ins have a journal response but no separate overhead line.
            if (edge == GameplayMissionEdge.Complete && task.EndNpc == conversationNpc?.NpcType &&
                (speakerType <= 0 || string.IsNullOrWhiteSpace(message)))
            {
                speakerType = task.EndNpc;
                message = catalog.Mission(task.TaskId, language)?.CompletionDescription;
            }
            if (speakerType > 0 && !string.IsNullOrWhiteSpace(message))
            {
                // A type can have several live replicas. Only the selected instance
                // is visible while the conversation menu owns the camera.
                var speaker = conversationNpc;
                if (speakerType != speaker?.NpcType)
                {
                    var actor = MissionSpeaker?.Invoke(speakerType);
                    speaker = actor ? actor.Entity : null;
                }
                if (speaker != null)
                {
                    if (showBalloons || speaker.Id == ConversationNpcId)
                    {
                        var annotations = GetWorldAnnotations();
                        if (handIn || deliveryReply) annotations.DismissQuestSpeech(speaker);
                        if (deliveryReply || handIn && task.EscortNpc > 0 && task.EndNpc > 0)
                            annotations.ShowDeliveryBubble(speaker, message, NpcSpeaker(speakerType),
                                deliveryReply ? task.DeliveredEscort : task.EscortNpc, deliveryReply);
                        else annotations.ShowNpcBubble(speaker, message, quest: true);
                    }
                    if (showNpcMessagesInChat) AppendNpcChat(NpcSpeaker(speakerType), message);
                }
            }
            var (npc, cue) = GameplayMissionProgression.MissionVoice(task, edge);
            if (npc <= 0) return;
            var source = npc == conversationNpc?.NpcType ? ResolveServiceNpc?.Invoke(conversationNpc.Id) : null;
            if (!source) source = MissionSpeaker?.Invoke(npc);
            MissionVoiceRequested?.Invoke(npc, cue, source ? source.transform : null);
        }

        void EnqueueMissionCall(MissionCall call)
        {
            // The chat event belongs to SetMessageBox, even when another card is still in front.
            if (showNpcMessagesInChat) AppendNpcChat(call.Title, call.Message);
            if (missionLines.Count >= 128) missionLines.Dequeue();
            missionLines.Enqueue(call);
            ShowMissionLine();
        }

        void TickMissionCalls()
        {
            if (delayedGreeting != null && Time.time >= greetingDue)
            {
                var call = delayedGreeting;
                delayedGreeting = null;
                EnqueueMissionCall(call);
            }
            if (missionLines.Count > 0) ShowMissionLine();
        }

        void ShowMissionLine()
        {
            if (disposed || !CanShowMissionMessage || missionDialogue != null || missionLines.Count == 0) return;
            ShowMissionMessage(missionLines.Dequeue());
        }

        string NpcSpeaker(int npc) => GameplayWorldAnnotations.NpcName(npc, language);

        void AppendNpcChat(string speaker, string message)
        {
            string prefix = string.IsNullOrEmpty(speaker) ? "" : speaker + ": ";
            var source = LocalizedText.Source(message);
            AppendChat(ChatChannel.All, source == null ? new ChatLine(prefix + message) :
                ChatLine.Localized(source.Key, text => prefix + (source.Render == null ? text : source.Render(text))));
            RefreshChat(chatView);
        }

        // The hint covers NanoCom's left-hand shortcuts, including race cancellation.
        bool CanShowWorldWelcome => !DetachedCameraActive && !Windows.IsOpen && worldAnnotations?.ShowingDelivery != true;

        void TickFirstUse(float delta)
        {
            if (!firstUseHintsEnabled || !session.Snapshot.IsActive)
            {
                firstUseHints.Clear();
                DismissWorldWelcome();
                return;
            }
            // Hints sit above the map and item selectors. Preserve their time
            // while a full menu owns the pointer.
            bool visible = CanShowWorldWelcome;
            if (worldWelcome != null) worldWelcome.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            if (!visible) return;
            if (worldWelcome != null)
            {
                welcomeSecondsLeft -= delta;
                if (welcomeSecondsLeft <= 0) DismissWorldWelcome();
            }
            if (worldWelcome == null && firstUseHints.Count > 0)
            {
                var (condition, playVoice) = firstUseHints.Dequeue();
                var hint = GameplayUiCatalog.Load().FirstUseMessage(condition, language);
                welcomeSecondsLeft = hint.duration > 0 ? hint.duration : 15;
                worldWelcome = FFView.InstantiateClass("ui/views/GameplayPrompt", "ff-world-welcome");
                FFView.RequireClass<Label>(worldWelcome, "ff-world-welcome-body").text = hint.message;
                var dismiss = FFView.RequireClass<Button>(worldWelcome, "ff-world-welcome-dismiss");
                dismiss.tooltip = T("ui.mission_dialogue.dismiss");
                dismiss.clicked += DismissWorldWelcome;
                layers.Add(worldWelcome, UiLayer.Hint);
                if (showNpcMessagesInChat) AppendNpcChat(NpcSpeaker(730), hint.message);
                if (playVoice && !string.IsNullOrWhiteSpace(hint.cue)) FirstUseVoice?.Invoke(hint.cue);
            }
            if (worldWelcome == null) return;
            float height = parent.resolvedStyle.height;
            if (float.IsFinite(height) && height > 0)
            {
                float hintHeight = worldWelcome.layout.height;
                float available = height;
                if (groupHud != null && groupHud.childCount > 0)
                {
                    // This hint is anchored at the bottom left, below the party.
                    // A roster refresh can replace its last row before layout runs.
                    float bottom = groupHud[groupHud.childCount - 1].worldBound.yMax;
                    if (!float.IsFinite(bottom)) return;
                    available = Mathf.Max(0, parent.worldBound.yMax - bottom - 8);
                }
                float scale = Mathf.Min(RetrobutionLayout.HudScale(height), available / (hintHeight > 0 ? hintHeight : 620f));
                worldWelcome.style.scale = new Scale(new Vector3(scale, scale, 1));
            }
        }

        void RefreshMissionNotificationVisibility()
        {
            journalNotice.SetVisible(CanShowMissionNotice);
            guideMailNotice.SetVisible(CanShowMissionNotice && !journalNotice.Pending && !TravelBusy);
            if (worldWelcome != null)
                worldWelcome.style.display = CanShowWorldWelcome ? DisplayStyle.Flex : DisplayStyle.None;
            if (missionDialogue != null)
                missionDialogue.style.display = CanShowMissionMessage ? DisplayStyle.Flex : DisplayStyle.None;
        }

        void DismissWorldWelcome()
        {
            if (worldWelcome == null) return;
            FirstUseVoice?.Invoke(null);
            worldWelcome.RemoveFromHierarchy();
            worldWelcome = null;
        }

        void ShowMissionMessage(MissionCall call)
        {
            var card = call.Show(minimap);
            // The chat copy can be edited while this call is still queued.
            if (translations != null) LocalizationTarget.Refresh(card, null, language);
            missionDialogue = card;
            card.name = "mission-nanocom-message";
            playSound?.Invoke("comm_slidein");
            float age = 0, revealAge = 0, previousTick = Time.time;
            bool presented = false;
            GameplayNanoComMessage.Place(card, 0);
            card.schedule.Execute(() => {
                if (missionDialogue != card) return;
                float now = Time.time;
                bool visible = CanShowMissionMessage;
                var display = visible ? DisplayStyle.Flex : DisplayStyle.None;
                if (card.style.display.value != display) card.style.display = display;
                float delta = now - previousTick;
                previousTick = now;
                // Invitations take the front slot. The interrupted call keeps its
                // remaining lifetime and slides back in when it reaches the front again.
                if (currentInvitation != null)
                {
                    revealAge = 0;
                    presented = false;
                    return;
                }
                // HideMenu disables the NanoCom update while a different game mode owns the screen.
                if (!visible || EditingTranslation) return;
                age += delta;
                revealAge += delta;
                if (age > GameplayNanoComMessage.NpcLifetime)
                {
                    if (missionLines.Count == 0) playSound?.Invoke("comm_slideout");
                    AdvanceMissionLine();
                    return;
                }
                GameplayNanoComMessage.Place(card, revealAge);
                // cnGUINanocom.PlayVO runs once when the slide has finished, including
                // ordinary mission messages. Only the Nano frame also plays ES710.
                if (!presented && revealAge >= GameplayNanoComMessage.RevealSeconds)
                {
                    presented = true;
                    if (call.Npc > 0 || call.NanoMission) NanoComPresented?.Invoke(call.Npc, call.NanoMission);
                }
            }).Every(16);
        }

        void AdvanceMissionLine()
        {
            missionDialogue?.RemoveFromHierarchy();
            missionDialogue = null;
            ShowMissionLine();
        }

        void DisposeMissionDialogue()
        {
            journalNotice.Clear();
            ClearGuideMailNotices();
            conversationReveal?.Pause();
            conversationBlackout?.RemoveFromHierarchy();
            DismissWorldWelcome();
            missionDialogue?.RemoveFromHierarchy();
            missionDialogue = null;
            missionLines.Clear();
            delayedGreeting = null;
            firstUseHints.Clear();
            MissionSpeaker = null;
            MissionVoiceRequested = null;
            NanoComPresented = null;
            MissionTimeRemaining = null;
        }
    }
}
