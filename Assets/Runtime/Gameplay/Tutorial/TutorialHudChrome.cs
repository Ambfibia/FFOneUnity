using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.UI;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Tutorial
{
    public sealed partial class TutorialController
    {
        VisualElement tutorialChat, tutorialChatWindow;
        ScrollView tutorialChatHistory;
        GameplayHudStatus tutorialHudStatus;
        float tutorialLastCombatResult = float.NegativeInfinity;
        float tutorialLastDamage = float.NegativeInfinity;
        string lastComputressGuidance, lastTutorialInstruction;
        readonly Queue<MissionCall> missionCalls = new();
        readonly GameplayJournalNotice journalNotice = new();
        VisualElement missionCall, missionBubble, missionBubbleTail;
        Label missionBubbleText;
        TutorialActor bubbleSpeaker;
        float missionCallAge, bubbleStarted;
        int missionCallFrame = -1;
        MissionCall openingCall;
        const string TutorialMissionSymbol = "Tutorial mission symbol", TutorialMissionGoal = "Tutorial mission goal";
        GameObject missionSymbol, missionGoal;
        int missionSymbolEffect;
        SkinnedMeshRenderer missionSymbolMesh;
        // The animated marker pivots at its base. Aim at the visible glyph.
        Vector3 MissionSymbolCenter => missionSymbolMesh ? missionSymbolMesh.bounds.center : missionSymbol.transform.position;

        GameObject tutorialMovementMarker;
        Vector3 tutorialMovementMarkerPosition;

        public static async Task PreloadTutorialHudAsync(TutorialContent content, CancellationToken cancellation)
        {
            await ContentAssets.GetAsync<NativeDataDocument>(NativeData.Resource("data/tables/xdt"), cancellation);
            var catalog = GameplayUiCatalog.Load();
            var actors = content ? content.Actors : null;
            string[] shared = { "mop_info", "npc_info", "target_icon1a", "target_icon2", "nano_win", "nano_draw", "nano_lose" };
            string[] affinity = { "blue_icon", "red_icon", "yellow_icon", "a_icon", "b_icon", "c_icon" };
            string[] instructions = { "tut_mouse", "tut_right", "tut_left", "tut_up", "tut_down", "tut_lmouse", "tut_rmouse", "tut_move", "tut_move_w", "tut_move_s", "tut_jump", "tut_one" };
            var addresses = shared.Select(value => GameplayTargetHud.Art + value)
                .Concat(new[] { "ui/ru/gameplay/shared/mop_info", "ui/en/gameplay/player/character_info", "ui/ru/gameplay/player/character_info" })
                .Append(GameplayNanoComMessage.NpcFrame)
                .Append(GameplayNanoComMessage.NanoFrame)
                .Append(catalog.Nano(1)?.IconAddress)
                .Concat(new[] { "world_icon", "world_banner", "nrnanoicon", "nrcomicon" }.Select(icon => "ui/en/gameplay/journal/" + icon))
                .Concat(affinity.Select(value => GameplayTargetHud.AffinityArt + value))
                .Concat(instructions.Select(value => "ui/en/gameplay/tutorial/" + value))
                .Concat(new[] { "ui/en/gameplay/group/hp_bar", "ui/en/gameplay/player/DiskFront", "ui/en/gameplay/nano/active/nano_info", "ui/en/gameplay/nano/stamina/nano_st_bar", "ui/en/gameplay/shared/combat-frame", "ui/en/gameplay/shared/danger", "ui/ru/gameplay/shared/danger", catalog.SkillIcon(1) })
                .Concat((actors ?? Array.Empty<TutorialActorDefinition>()).SelectMany(actor =>
                    new[] { catalog.NpcPortrait(actor.NpcType), catalog.NpcPortrait(actor.NpcType, "ru") }))
                .Where(value => !string.IsNullOrEmpty(value)).Distinct(StringComparer.Ordinal);
            await Task.WhenAll(addresses.Select(value => (Task)ContentAssets.GetAsync<Texture2D>(value, cancellation))
                .Concat(new[] { "TutorialPresentation", "GameplayHud", "GameplayNanoHud", "GameplayBuffEffects",
                    "GameplayMinimap", "CombatHud", "TargetHud", "TargetReticle", "WorldSpeech", "Chat", "ChatRow" }
                    .Select(view => ContentAssets.GetAsync<VisualTreeAsset>("ui/views/Retrobution/" + view, cancellation)))
                .Append(ContentAssets.GetAsync<AudioClip>("audio/sfx/nano/nano_creation_complete", cancellation))
                .Concat(new[] { "mission_completed", "mission_accepted", "task_completed", "comm_slidein", "comm_slideout",
                    "open_screen", "close_screen", "tab_click01", "zoom_in", "zoom_out",
                    "mouse_click01", "mouse_click02", "mouse_click03", "mouse_click04", "mouse_click05" }
                    .Select(cue => ContentAssets.GetAsync<AudioClip>("audio/sfx/ui/" + cue, cancellation)))
                .Append(TutorialEffectAssets.PreloadAsync(865, cancellation))
                .Append(TutorialEffectAssets.PreloadAsync(866, cancellation)));
        }

        void CreateTutorialChrome()
        {
            tutorialChat = FFView.InstantiateClass("ui/views/Retrobution/Chat", "ff-chat-root");
            tutorialChat.name = "tutorial-chat";
            GameplayChatPresentation.Configure(tutorialChat);
            tutorialChatWindow = FFView.RequireClass<VisualElement>(tutorialChat, "ff-chat-window");
            ApplyTutorialChatSize();
            // The tutorial never unlocks Social/FreeChat input. Keep the original
            // receiving surface and menu lesson without dispatching shard messages.
            tutorialChat.Query<Button>().ForEach(button => button.SetEnabled(false));
            FFView.RequireClass<VisualElement>(tutorialChat, "ff-chat-entry-row").RegisterCallback<PointerDownEvent>(evt => {
                if (evt.button == 0 && Stage.Allows(8)) TutorialUiAction(() => mainMenu = true);
            });
            GameplayChatPresentation.Localize(tutorialChat, Language);
            tutorialChatHistory = FFView.RequireClass<ScrollView>(tutorialChat, "ff-chat-history");
            tutorialChat.RegisterCallback<GeometryChangedEvent>(_ => LayoutTutorialChat());
            tutorialHudRoot.Add(tutorialChat);
            tutorialHudStatus = new GameplayHudStatus(tutorialHudRoot, tutorialHudRoot, "tutorial", Language);
        }

        void AppendComputressGuidance()
        {
            // The very first guidance line is spoken before the chat becomes visible.
            if ((eventScene || IsCinematic) && Stage.Scene != TutorialScene.BasicMove &&
                !(IsCinematic && hiddenHud == 0)) return;
            string text = DexterShipTimeline.NormalizeSubtitle(VoiceSubtitleText);
            if (text == lastComputressGuidance || !AppendTutorialChat(text)) return;
            lastComputressGuidance = text;
        }

        bool AppendTutorialChat(string text, string tone = null)
        {
            if (!tutorialNpcMessagesInChat || tutorialChatHistory == null || string.IsNullOrWhiteSpace(text)) return false;
            // Spoken guidance and NPC dialogue are transcripts, even if a subtitle has a key.
            var source = tone == "instruction" ? LocalizedText.Source(text) : null;
            var line = source != null && source.Key.StartsWith("tutorial.instruction.", StringComparison.Ordinal)
                ? ChatLine.Localized(source.Key) : new ChatLine(text);
            GameplayChatPresentation.AddLine(tutorialChatHistory, line, Language, GameplayChatPresentation.Timestamp(tutorialChatTimestamp), tone);
            GameplayChatPresentation.ScrollToLatest(tutorialChatHistory);
            return true;
        }

        void AdvanceTutorialTask(int next)
        {
            if (currentTask == next) return;
            var missions = WorldMissionCatalog.Load();
            var previous = missions.Find(currentTask);
            // The first mission plays its own completion cue on reward confirmation.
            if (previous != null && (next == 0 || !previous.IsFinal))
                playHudSound?.Invoke(GameplayMissionProgression.CompletionSound(next == 0));
            if (previous != null)
                PublishTutorialDialogue(previous, previous.IsFinal ? GameplayMissionEdge.Complete : GameplayMissionEdge.Success);
            currentTask = next;
            if (next <= 0) return;
            var started = missions.Find(next);
            if (started != null) PublishTutorialDialogue(started, GameplayMissionEdge.Start);
        }

        void PublishTutorialDialogue(WorldMissionDefinition task, GameplayMissionEdge edge)
        {
            journalNotice.OnMissionEdge(task, edge);
            var row = GameplayMissionProgression.Dialogue(task, edge);
            if (row == null) return;
            string line = GameplayUiCatalog.Load().MissionLine(row.BubbleString, Language);
            bool hasBubble = row.BubbleNpc > 0 && line.Length > 1;
            var speaker = hasBubble ? actors.Values.FirstOrDefault(actor => actor && actor.NpcType == row.BubbleNpc) : null;
            if (speaker)
            {
                AppendTutorialChat(GameplayWorldAnnotations.NpcName(row.BubbleNpc, Language) + ": " + line);
                if (tutorialBalloons && tutorialHudRoot != null) ShowTutorialBubble(speaker, line);
            }
            var (npc, cue) = GameplayMissionProgression.MissionVoice(task, edge);
            if (npc > 0 && (!hasBubble || speaker))
            {
                var contact = actors.Values.FirstOrDefault(actor => actor && actor.NpcType == npc);
                RequestTutorialVoice(npc, cue, contact ? contact.transform : null);
            }
            var call = MissionCall.FromTask(task, edge, Language, tutorial: true);
            if (call != null) QueueTutorialCall(call, ShowTutorialCall(task, edge, call));
        }

        // A contact waiting at the destination speaks in person. Keep the text in chat
        // without repeating the arrival prompt on NanoCom. Nano unlocks have their own card.
        internal static bool ShowTutorialCall(WorldMissionDefinition task, GameplayMissionEdge edge, MissionCall call) =>
            call.NanoMission || edge != GameplayMissionEdge.Start || call.Npc != task.EndNpc;

        void RequestTutorialVoice(int npc, string cue, Transform speaker)
        {
            var definition = WorldNpcCatalog.Load().Find(npc);
            if (definition != null) ServiceVoiceRequested?.Invoke(definition, cue, speaker);
        }

        void ShowTutorialBubble(TutorialActor speaker, string line)
        {
            DismissTutorialBubble();
            bubbleSpeaker = speaker;
            missionBubble = FFView.InstantiateRoot("ui/views/Retrobution/WorldSpeech");
            missionBubble.AddToClassList("world-speech--quest");
            missionBubbleTail = FFView.RequireClass<VisualElement>(missionBubble, "world-speech-tail");
            missionBubbleText = FFView.RequireClass<Label>(missionBubble, "world-speech-copy");
            GameplayWorldAnnotations.SetNpcSpeech(missionBubbleText, line);
            tutorialHudRoot.Add(missionBubble);
            bubbleStarted = Time.time;
        }

        void DismissTutorialBubble()
        {
            missionBubble?.RemoveFromHierarchy();
            missionBubble = missionBubbleTail = null;
            missionBubbleText = null;
            bubbleSpeaker = null;
        }

        void QueueTutorialCall(MissionCall call, bool showCard = true)
        {
            if (showCard) missionCalls.Enqueue(call);
            AppendTutorialChat(call.Title + ": " + call.Message);
        }

        void TickTutorialMissionDialogue()
        {
            if (missionBubble != null)
            {
                if (!bubbleSpeaker || !tutorialBalloons ||
                    Time.time - bubbleStarted > GameplayWorldAnnotations.SpeechLifetime(missionBubbleText.resolvedStyle.height))
                {
                    DismissTutorialBubble();
                }
                else
                {
                    float anchor = bubbleSpeaker.Height * (TutorialBriefingOpen ? .75f : 1);
                    var point = ViewCamera.WorldToViewportPoint(bubbleSpeaker.transform.position + Vector3.up * anchor);
                    missionBubble.EnableInClassList("world-annotation--visible", tutorialBalloons && point.z > 0 &&
                        point.x >= 0 && point.x <= 1 && point.y >= 0 && point.y <= 1);
                    GameplayWorldAnnotations.PlaceAnnotation(missionBubble, tutorialHudRoot, point, 20, missionBubbleTail);
                }
            }
            bool hidden = journal || interacting != 0 || eventScene && Stage.Scene != TutorialScene.None;
            journalNotice.Tick(tutorialHud.View, Language, Time.deltaTime,
                !hidden && TutorialHudCanInteract && missionCall == null && missionCalls.Count == 0,
                tutorialHud.StatusEffects, tutorialChatWindow);
            if (hidden)
            {
                if (missionCall != null) missionCall.style.display = DisplayStyle.None;
                return;
            }
            if (missionCall != null && missionCallFrame != Time.frameCount)
            {
                missionCallFrame = Time.frameCount;
                missionCallAge += Time.deltaTime;
                if (missionCallAge > GameplayNanoComMessage.NpcLifetime)
                {
                    missionCall.RemoveFromHierarchy(); missionCall = null;
                    openingCall = null;
                    if (missionCalls.Count == 0) PlayTutorialMissionSound("comm_slideout");
                }
            }
            if (missionCall == null && missionCalls.Count > 0)
            {
                openingCall = missionCalls.Dequeue();
                missionCall = openingCall.Show(minimapDisk);
                missionCall.AddToClassList("tutorial-mission-call");
                missionCallAge = 0; missionCallFrame = Time.frameCount;
                PlayTutorialMissionSound("comm_slidein");
            }
            if (missionCall != null)
            {
                missionCall.style.display = DisplayStyle.Flex;
                GameplayNanoComMessage.Place(missionCall, missionCallAge);
                if (openingCall != null && missionCallAge >= GameplayNanoComMessage.RevealSeconds)
                {
                    var call = openingCall;
                    openingCall = null;
                    RequestTutorialVoice(call.Npc, "CommOut", null);
                    if (!call.NanoMission) return;
                    if (effects && Player) effects.PresentNanoMissionAccent(Player);
                    if (sound)
                    {
                        var cue = ContentAssets.Load<AudioClip>("audio/sfx/nano/nano_creation_complete");
                        if (cue) sound.PlayOneShot(cue);
                    }
                }
            }
        }

        void PlayTutorialMissionSound(string cue)
        {
            var clip = ContentAssets.Load<AudioClip>("audio/sfx/ui/" + cue);
            if (sound && clip) sound.PlayOneShot(clip);
        }

        void TickTutorialChrome(bool equipped)
        {
            if (tutorialHudStatus == null) return;
            if (showComputressHints && instruction != lastTutorialInstruction && AppendTutorialChat(instruction, "instruction"))
                lastTutorialInstruction = instruction;
            else if (string.IsNullOrWhiteSpace(instruction))
                lastTutorialInstruction = null;
            bool danger = interacting == 0 && playerHp > 0 && TutorialCombatHudPresentation.IsActive(tutorialLastDamage, Time.realtimeSinceStartup);
            tutorialHudStatus.ShowCombat(danger, suppressFrame: eventScene);
            tutorialHudStatus.BindNano(equipped && nanoActive ? 1 : 0, 1,
                nanoMaxStamina > 0 ? (float)nanoStamina / nanoMaxStamina : 0);
            float cooldown = equipped && nanoSkill?.Cooldown > 0 ? Mathf.Clamp01((nanoReadyAt - Time.time) / nanoSkill.Cooldown) : 0;
            tutorialHudStatus.Cooldown.Set(cooldown);
            tutorialNanoHud.ShowCooldown(0, cooldown);
            // cntutorialscript's Social lock keeps chat read-only, including when
            // Enter opens the NanoCom during the journal lesson.
            tutorialChat.style.display = interacting == 0 && !journal ? DisplayStyle.Flex : DisplayStyle.None;
            // CnGuiChat.DoChatWindow(false) always draws its inactive hint.
            // The tutorial's permission mask gates the Enter/menu action only.
        }

        void LayoutTutorialChrome()
        {
            if (tutorialHudStatus == null) return;
            float width = tutorialHudRoot.resolvedStyle.width, height = tutorialHudRoot.resolvedStyle.height;
            if (!float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0) return;
            tutorialHudStatus.Layout(width, height);
            LayoutTutorialChat();
        }

        void ApplyTutorialChatSize()
        {
            if (tutorialChatWindow == null || !tutorialChatSize.HasValue) return;
            tutorialChatWindow.style.width = tutorialChatSize.Value.x;
            tutorialChatWindow.style.height = tutorialChatSize.Value.y;
        }

        void LayoutTutorialChat()
        {
            if (tutorialChat == null) return;
            GameplayChatPresentation.Place(tutorialChat, tutorialHudRoot.resolvedStyle.height);
        }

        void TickTutorialMovementMarker()
        {
            bool worldVisible = effects && IsReady && !ending && !IsCinematic && hiddenHud == 0;
            TickTutorialMissionMarkers(worldVisible);
            if (!marker.HasValue || !worldVisible)
            {
                if (tutorialMovementMarker && effects) effects.DestroyNamed("Tutorial movement marker");
                tutorialMovementMarker = null;
                return;
            }
            if (tutorialMovementMarker && tutorialMovementMarkerPosition == marker.Value) return;
            tutorialMovementMarkerPosition = marker.Value;
            tutorialMovementMarker = effects.Spawn(750, marker.Value, 2, false, "Tutorial movement marker");
        }

        void TickTutorialMissionMarkers(bool worldVisible)
        {
            bool inMissionLesson = worldVisible && Stage.Chapter is >= 2 and <= 4;
            TutorialActor npc = null;
            if (inMissionLesson) actors.TryGetValue(ObjectiveNpc, out npc);
            int symbolEffect = npc && npc.Hp > 0 && npc.RuntimeId != interacting
                ? TutorialMissionSymbolEffect(npc.NpcType, currentTask) : 0;
            if (missionSymbolEffect != symbolEffect)
            {
                if (effects) effects.DestroyNamed(TutorialMissionSymbol);
                missionSymbol = null; missionSymbolMesh = null;
                missionSymbolEffect = symbolEffect;
            }
            Transform iconAnchor = npc ? npc.MissionIconAnchor : null;
            var previousSymbol = missionSymbol;
            BindTutorialMarker(TutorialMissionSymbol, ref missionSymbol, iconAnchor ? iconAnchor : npc ? npc.transform : null,
                symbolEffect, 1, npc && !iconAnchor ? npc.Height * .85f : 0);
            if (previousSymbol != missionSymbol)
                missionSymbolMesh = missionSymbol ? missionSymbol.GetComponentInChildren<SkinnedMeshRenderer>() : null;

            Transform goal = null;
            if (inMissionLesson)
            {
                int waypoint = World.WorldMissionCatalog.Load().Find(currentTask)?.WaypointNpc ?? 0;
                if (waypoint > 0)
                {
                    foreach (var actor in actors.Values)
                        if (actor && actor.NpcType == waypoint && actor.Hp > 0) { goal = actor.transform; break; }
                }
                else if (auxiliaryWaypoint > 0)
                {
                    var markerActor = Actor(auxiliaryWaypoint);
                    if (markerActor) goal = markerActor.transform;
                }
            }
            bool returnToGuide = worldVisible && Stage.Chapter == 5 && Stage.Step == 7;
            if (returnToGuide && Actor(ObjectiveNpc)) goal = Actor(ObjectiveNpc).transform;
            // Some goals use a separate invisible waypoint at the speaker's feet.
            if (goal && interacting != 0 && actors.TryGetValue(interacting, out var speaker) && speaker &&
                Vector3.ProjectOnPlane(goal.position - speaker.transform.position, Vector3.up).sqrMagnitude < .01f)
                goal = null;
            BindTutorialMarker(TutorialMissionGoal, ref missionGoal, goal, GameplayMissionProgression.WaypointEffect,
                returnToGuide ? 1 : GameplayMissionProgression.WaypointScale, returnToGuide ? -1 : 0);
        }

        internal static int TutorialMissionSymbolEffect(int npcType, int task)
        {
            if (npcType <= 0) return 0;
            var missions = World.WorldMissionCatalog.Load();
            if (task <= 0) return missions.Find(2248)?.GiverNpc == npcType ? FFOne.World.NetworkEntityView.MissionOfferEffect : 0;
            var active = missions.Find(task);
            return active?.Type == 1 && active.EndNpc == npcType ? FFOne.World.NetworkEntityView.MissionTurnInEffect : 0;
        }

        void BindTutorialMarker(string name, ref GameObject instance, Transform target, int effectId, float scale, float height = 0)
        {
            if (!effects) { instance = null; return; }
            if (effectId == 0 || !target)
            {
                if (instance) effects.DestroyNamed(name);
                instance = null;
                return;
            }
            if (instance && instance.transform.parent == target) return;
            var position = target.position + Vector3.up * height;
            instance = effects.Spawn(effectId, position, scale, instanceName: name);
            instance.transform.rotation = target.rotation;
            instance.transform.SetParent(target, true);
        }

        void ReleaseTutorialChrome()
        {
            journalNotice.Clear();
            missionCalls.Clear();
            DismissTutorialBubble();
            missionCall = null;
            if (tutorialMovementMarker && effects) effects.DestroyNamed("Tutorial movement marker");
            if (effects) { effects.DestroyNamed(TutorialMissionSymbol); effects.DestroyNamed(TutorialMissionGoal); }
            missionSymbol = missionGoal = null; missionSymbolEffect = 0; missionSymbolMesh = null;
            missionCallAge = 0; missionCallFrame = -1; openingCall = null;
            tutorialMovementMarker = null; tutorialChat = tutorialChatWindow = null; tutorialHudStatus = null;
            tutorialChatHistory = null; lastComputressGuidance = lastTutorialInstruction = null;
            tutorialLastCombatResult = tutorialLastDamage = float.NegativeInfinity;
        }

        // Primary GameFrame.SendCombatMode refreshes condition 1 with realtime,
        // even when it was already set. EndCombatMode clears it only after >5s.
        void RecordTutorialCombatResult() => tutorialLastCombatResult = Time.realtimeSinceStartup;
    }

    public static class TutorialCombatHudPresentation
    {
        public static bool IsActive(float lastResult, float now) => GameplayHudStatus.CombatActive(lastResult, now);
        public static float FrameAlpha(float realtime) => GameplayHudStatus.FrameAlpha(realtime);
    }
}
