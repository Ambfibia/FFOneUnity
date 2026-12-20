using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Tutorial
{
    public sealed partial class TutorialController
    {
        VisualElement tutorialChat, tutorialNpcMessage;
        ScrollView tutorialChatHistory;
        GameplayHudStatus tutorialHudStatus;
        float tutorialLastCombatResult = float.NegativeInfinity;
        string tutorialChatMessage, lastComputressGuidance, lastTutorialInstruction;
        readonly Queue<(int Npc, int Line, int Nano)> missionCalls = new();
        VisualElement missionCall, missionBubble;
        TutorialActor bubbleSpeaker;
        float missionCallAge, bubbleUntil;
        int missionCallFrame = -1;
        bool pendingNanoMissionAccent;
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
            string[] shared = { "mop_info", "npc_info", "target_icon1a", "target_icon2", "nano_win", "nano_draw", "nano_lose" };
            string[] affinity = { "blue_icon", "red_icon", "yellow_icon", "a_icon", "b_icon", "c_icon" };
            string[] instructions = { "tut_mouse", "tut_right", "tut_left", "tut_up", "tut_down", "tut_lmouse", "tut_rmouse", "tut_move", "tut_move_w", "tut_move_s", "tut_jump", "tut_one" };
            var addresses = shared.Select(value => GameplayTargetHud.Art + value)
                .Concat(new[] { "ui/ru/gameplay/shared/mop_info", "ui/ru/gameplay/player/character_info" })
                .Append(GameplayNanoComMessage.NpcFrame)
                .Append(GameplayNanoComMessage.NanoFrame)
                .Append(catalog.Nano(1)?.IconAddress)
                .Concat(new[] { "world_icon", "nrnanoicon", "nrcomicon" }.Select(icon => "ui/en/gameplay/journal/" + icon))
                .Concat(affinity.Select(value => GameplayTargetHud.AffinityArt + value))
                .Concat(instructions.Select(value => "ui/en/gameplay/tutorial/" + value))
                .Concat(new[] { "ui/en/gameplay/group/hp_bar", "ui/en/gameplay/player/DiskFront", "ui/en/gameplay/nano/active/nano_info", "ui/en/gameplay/nano/stamina/nano_st_bar", "ui/en/gameplay/shared/combat-frame", "ui/en/gameplay/shared/danger", "ui/ru/gameplay/shared/danger", catalog.SkillIcon(1) })
                .Concat((content?.Actors ?? Array.Empty<TutorialActorDefinition>()).Select(actor => catalog.NpcPortrait(actor.NpcType)))
                .Where(value => !string.IsNullOrEmpty(value)).Distinct(StringComparer.Ordinal);
            await Task.WhenAll(addresses.Select(value => (Task)ContentAssets.GetAsync<Texture2D>(value, cancellation))
                .Append(ContentAssets.GetAsync<VisualTreeAsset>("ui/views/Retrobution/ChatRow", cancellation))
                .Concat(new[] { "mission_completed", "mission_accepted", "task_completed", "comm_slidein", "comm_slideout",
                    "open_screen", "close_screen", "tab_click01", "zoom_in", "zoom_out",
                    "mouse_click01", "mouse_click02", "mouse_click03", "mouse_click04", "mouse_click05" }
                    .Select(cue => ContentAssets.GetAsync<AudioClip>("audio/sfx/ui/" + cue, cancellation)))
                .Append(TutorialEffectAssets.PreloadAsync(865, cancellation))
                .Append(TutorialEffectAssets.PreloadAsync(866, cancellation)));
        }

        void CreateTutorialChrome()
        {
            tutorialHudStatus = new GameplayHudStatus(tutorialHudRoot, "tutorial", Language);

            tutorialChat = FFView.InstantiateClass("ui/views/Retrobution/Chat", "ff-chat-root");
            tutorialChat.name = "tutorial-chat";
            GameplayChatPresentation.Configure(tutorialChat);
            // The tutorial never unlocks Social/FreeChat input. Keep the original
            // receiving surface and menu lesson without dispatching shard messages.
            tutorialChat.Query<Button>().ForEach(button => button.SetEnabled(false));
            FFView.RequireClass<VisualElement>(tutorialChat, "ff-chat-entry-row").RegisterCallback<PointerDownEvent>(evt => {
                if (evt.button == 0 && Stage.Allows(8)) TutorialUiAction(() => mainMenu = true);
            });
            GameplayChatPresentation.Localize(tutorialChat, Language);
            tutorialChatHistory = FFView.RequireClass<ScrollView>(tutorialChat, "ff-chat-history");
            tutorialHudRoot.Add(tutorialChat);
            tutorialChatMessage = null;
        }

        void AppendComputressGuidance(string cue)
        {
            // The very first guidance line is spoken before the chat becomes visible.
            if ((eventScene || IsCinematic) && Stage.Scene != TutorialScene.BasicMove &&
                !(IsCinematic && hiddenHud == 0)) return;
            if (cue?.StartsWith("Computress_", StringComparison.OrdinalIgnoreCase) != true) return;
            string text = DexterShipTimeline.NormalizeSubtitle(VoiceSubtitleText);
            if (text == lastComputressGuidance || !AppendTutorialChat(text)) return;
            lastComputressGuidance = text;
        }

        bool AppendTutorialChat(string text, string tone = null)
        {
            if (!tutorialNpcMessagesInChat || tutorialChatHistory == null || string.IsNullOrWhiteSpace(text)) return false;
            var rows = tutorialChatHistory.contentContainer;
            if (rows.childCount >= 50) rows.RemoveAt(0);
            GameplayChatPresentation.AddLine(tutorialChatHistory, text, tone);
            GameplayChatPresentation.ScrollToLatest(tutorialChatHistory);
            return true;
        }

        void AdvanceTutorialTask(int next, bool beginsCinematic = false)
        {
            if (currentTask == next) return;
            var missions = FFOne.World.WorldMissionCatalog.Load();
            // A call belongs to the task that queued it. Don't resume an old
            // destination hint on the other side of a portal or cutscene.
            missionCalls.Clear();
            missionCall?.RemoveFromHierarchy();
            missionCall = null;
            pendingNanoMissionAccent = false;
            var previous = missions.Find(currentTask);
            if (previous != null && next > 0 && !previous.IsFinal) playHudSound?.Invoke("task_completed");
            var finished = previous?.SuccessDialogue;
            QueueTutorialCall(finished);
            PublishTutorialMissionBubble(finished, !beginsCinematic);
            currentTask = next;
            if (next <= 0) return;
            var started = missions.Find(next);
            QueueTutorialCall(started?.StartDialogue, started?.MissionType == 2 && started.IsFirst ? started.GrantedNanoId : 0);
        }

        void PublishTutorialMissionBubble(FFOne.World.WorldMissionDialogue row, bool showBubble)
        {
            if (row?.BubbleString is not > 0 || tutorialHudRoot == null) return;
            var speaker = actors.Values.FirstOrDefault(actor => actor && actor.NpcType == row.BubbleNpc);
            if (!speaker) return;
            string line = GameplayUiCatalog.Load().MissionLine(row.BubbleString, Language);
            if (string.IsNullOrWhiteSpace(line)) return;
            bool sameNanoComLine = row.BubbleNpc == row.MessageNpc && row.BubbleString == row.MessageString && (row.MessageType & 2) != 0;
            if (!sameNanoComLine)
                AppendTutorialChat(Localized("content.npc." + row.BubbleNpc + ".name") + ": " + line);
            if (!showBubble) return;
            bubbleSpeaker = speaker;
            missionBubble?.RemoveFromHierarchy();
            missionBubble = FFView.InstantiateClass("ui/views/Retrobution/GameplayHud", "world-speech");
            missionBubble.AddToClassList("world-speech--quest");
            FFView.RequireClass<Label>(missionBubble, "world-speech-copy").text = line;
            tutorialHudRoot.Add(missionBubble);
            bubbleUntil = Time.unscaledTime + 7;
        }

        void QueueTutorialCall(FFOne.World.WorldMissionDialogue row, int nano = 0)
        {
            if (row?.MessageNpc > 0 && row.MessageString > 0 && (row.MessageType & 2) != 0)
                missionCalls.Enqueue((row.MessageNpc, row.MessageString, nano));
        }

        void TickTutorialMissionDialogue()
        {
            if (missionBubble != null)
            {
                if (!bubbleSpeaker || !TutorialBriefingOpen && Time.unscaledTime >= bubbleUntil)
                { missionBubble.RemoveFromHierarchy(); missionBubble = null; }
                else
                {
                    float anchor = bubbleSpeaker.Height * (TutorialBriefingOpen ? .75f : 1);
                    var point = ViewCamera.WorldToViewportPoint(bubbleSpeaker.transform.position + Vector3.up * anchor);
                    missionBubble.EnableInClassList("world-annotation--visible", tutorialBalloons && point.z > 0 &&
                        point.x >= 0 && point.x <= 1 && point.y >= 0 && point.y <= 1);
                    GameplayWorldAnnotations.PlaceAnnotation(missionBubble, tutorialHudRoot, point, 20, speech: true);
                }
            }
            bool canPresent = !journal && interacting == 0 && auxiliaryMessageTime <= 0;
            if (!canPresent)
            {
                if (missionCall != null) missionCall.style.display = DisplayStyle.None;
                return;
            }
            if (missionCall != null && missionCallFrame != Time.frameCount)
            {
                missionCallFrame = Time.frameCount;
                missionCallAge += Time.unscaledDeltaTime;
                if (missionCallAge >= GameplayNanoComMessage.NpcLifetime)
                {
                    missionCall.RemoveFromHierarchy(); missionCall = null;
                    PlayTutorialMissionSound("comm_slideout");
                }
            }
            if (missionCall == null && missionCalls.Count > 0)
            {
                var item = missionCalls.Dequeue();
                var catalog = GameplayUiCatalog.Load();
                bool nanoMission = item.Nano > 0;
                string title = Localized(nanoMission ? "ui.nanocom.nano_mission.title" : "content.npc." + item.Npc + ".name");
                string line = catalog.MissionLine(item.Line, Language);
                string icon = (nanoMission ? catalog.Nano(item.Nano, Language)?.IconAddress : null) ?? catalog.NpcPortrait(item.Npc);
                missionCall = GameplayNanoComMessage.Create(minimapDisk, title, line,
                    nanoMission ? GameplayNanoComMessage.NanoFrame : GameplayNanoComMessage.NpcFrame, icon);
                missionCall.AddToClassList("tutorial-mission-call");
                missionCallAge = 0; missionCallFrame = Time.frameCount;
                pendingNanoMissionAccent = nanoMission;
                PlayTutorialMissionSound("comm_slidein");
                AppendTutorialChat(title + ": " + line);
            }
            if (missionCall != null)
            {
                missionCall.style.display = DisplayStyle.Flex;
                GameplayNanoComMessage.Place(missionCall, missionCallAge);
                if (pendingNanoMissionAccent && missionCallAge >= GameplayNanoComMessage.RevealSeconds)
                {
                    pendingNanoMissionAccent = false;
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
            bool combat = interacting == 0 && playerHp > 0 && TutorialCombatHudPresentation.IsActive(tutorialLastCombatResult, Time.realtimeSinceStartup);
            tutorialHudStatus.ShowCombat(combat, tutorialTargetHud?.Visible == true, eventScene);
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
            if (auxiliaryMessageTime > 0 && !string.IsNullOrEmpty(auxiliaryMessage) &&
                (tutorialChatMessage != auxiliaryMessage || tutorialNpcMessage == null))
            {
                tutorialNpcMessage?.RemoveFromHierarchy();
                string speaker = Localized("content.npc.2671.name");
                tutorialNpcMessage = GameplayNanoComMessage.Create(minimapDisk, speaker, auxiliaryMessage,
                    GameplayNanoComMessage.NpcFrame, GameplayUiCatalog.Load().NpcPortrait(2671));
                bool newMessage = tutorialChatMessage != auxiliaryMessage;
                tutorialChatMessage = auxiliaryMessage;
                if (newMessage) AppendTutorialChat(speaker + ": " + auxiliaryMessage);
            }
            if (tutorialNpcMessage != null)
            {
                if (auxiliaryMessageTime <= 0) { tutorialNpcMessage.RemoveFromHierarchy(); tutorialNpcMessage = null; }
                else
                {
                    tutorialNpcMessage.style.display = !journal && interacting == 0 ? DisplayStyle.Flex : DisplayStyle.None;
                    GameplayNanoComMessage.Place(tutorialNpcMessage, GameplayNanoComMessage.NpcLifetime - auxiliaryMessageTime);
                }
            }
        }

        void LayoutTutorialChrome()
        {
            if (tutorialHudStatus == null) return;
            float width = tutorialHudRoot.resolvedStyle.width, height = tutorialHudRoot.resolvedStyle.height;
            if (!float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0) return;
            tutorialHudStatus.Layout(width, height);
            GameplayChatPresentation.Place(tutorialChat, height);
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
            int symbolEffect = npc && npc.Hp > 0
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
            BindTutorialMarker(TutorialMissionGoal, ref missionGoal, goal, 668, returnToGuide ? 1 : 2, returnToGuide ? -1 : 0);
        }

        internal static int TutorialMissionSymbolEffect(int npcType, int task)
        {
            if (npcType <= 0) return 0;
            var missions = World.WorldMissionCatalog.Load();
            if (task <= 0) return missions.Find(2248)?.GiverNpc == npcType ? 866 : 0;
            var active = missions.Find(task);
            return active?.Type == 1 && active.EndNpc == npcType ? 865 : 0;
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
            missionCalls.Clear();
            missionBubble = missionCall = null;
            bubbleSpeaker = null;
            if (tutorialMovementMarker && effects) effects.DestroyNamed("Tutorial movement marker");
            if (effects) { effects.DestroyNamed(TutorialMissionSymbol); effects.DestroyNamed(TutorialMissionGoal); }
            missionSymbol = missionGoal = null; missionSymbolEffect = 0; missionSymbolMesh = null;
            missionCallAge = 0; missionCallFrame = -1; pendingNanoMissionAccent = false;
            tutorialMovementMarker = null; tutorialChat = tutorialNpcMessage = null; tutorialHudStatus = null;
            tutorialChatHistory = null; lastComputressGuidance = lastTutorialInstruction = null;
            tutorialChatMessage = null; tutorialLastCombatResult = float.NegativeInfinity;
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
