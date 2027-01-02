using System;
using System.Collections.Generic;
using System.Globalization;
using FFOne.Content;
using FFOne.Network;
using FFOne.World;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        GameplayWorldAnnotations worldAnnotations;
        Func<NetworkEntityView, string> actorNameRole;
        bool showMyName, showPlayerNames, showGroupNames, showNpcNames, showMonsterNames;
        bool showDamageNumbers, showCombatChat;
        bool showBalloons = true, showMinimap = true;

        internal void ApplyWorldDisplayPreferences(JObject preferences)
        {
            var display = preferences?["display"];
            showMyName = (bool?)display?["my_name"] ?? false;
            showPlayerNames = (bool?)display?["other_name"] ?? false;
            showGroupNames = (bool?)display?["group_name"] ?? false;
            showNpcNames = (bool?)display?["npc_name"] ?? false;
            showMonsterNames = (bool?)display?["monster_name"] ?? false;
            showDamageNumbers = (bool?)display?["floating_numbers"] ?? false;
            showCombatChat = (bool?)display?["combat_in_chat"] ?? false;
            showBalloons = (bool?)display?["balloon"] ?? true;
            showMinimap = (bool?)display?["minimap"] ?? true;
            Hud.Compass.SetPriorities(preferences?["compass_priorities"]);
            Hud.Compass.SetVisible((bool?)display?["compass"] ?? false);
            ApplyHudVisibility(display);
            UpdateMinimap();
            NanoHud.SetAnimated((bool?)display?["animated_nanos"] ?? true);
            worldAnnotations?.ApplyToggles(showDamageNumbers, showBalloons);
        }

        internal void UpdateWorldAnnotations(NetworkWorldController world, bool worldBlocked, IReadOnlyCollection<ShinyInterest> shinies)
        {
            nearbyShinies = shinies;
            UpdateGroupMapMarkers(world, shinies);
            bool blocked = worldBlocked || WorldHudBlocked;
            // NanoCom suspends aiming, but the labels are useful while entering admin commands.
            bool menuLabels = Windows.Current == GameplayWindow.NanoCom && !worldBlocked && !interactionSuspended && !OverlayBlocksInput;
            bool showNames = (!blocked || menuLabels) && (chatLocations.HasLabels || showDebugIds) ||
                !blocked && (showMyName || showPlayerNames || showGroupNames || showNpcNames || showMonsterNames);
            if (worldAnnotations == null)
            {
                if ((!showNames && !showBalloons) || !world || !world.LocalReady) return;
                GetWorldAnnotations();
            }

            var state = session.Snapshot;
            worldAnnotations.ApplyNight(world && world.StreetLampsOn);
            worldAnnotations.Tick(world, blocked, state.PlayerId, state.DisplayName,
                actorNameRole ??= ActorNameRole, showDebugIds || !blocked && showMyName, showNames, language,
                !interactionSuspended && prompt == null && gameGuide == null ? ConversationNpcId : null,
                minimap?.ObjectiveHint?.parent, showDebugIds, chatLocations.HasLabels ? chatLocations : null,
                menuLabels ? administrationTarget : targetActor, shinies,
                Windows.Current == GameplayWindow.NpcMissions ? Windows.View?.userData as VisualElement : null);
        }

        string ActorNameRole(NetworkEntityView actor)
        {
            if (actor.Entity.Kind == WorldEntityKind.Player)
            {
                // The selected player's name and vitals belong to the target panel.
                if (actor.Entity.Id == session.Snapshot.PlayerId) return null;
                if (showDebugIds) return "player";
                if (actor == targetActor) return null;
                if (IsGroupMember(actor.Entity.Id)) return showGroupNames ? "group" : null;
                return showPlayerNames ? "player" : null;
            }
            if (showDebugIds) return actor.Definition?.Hostile == true ? "hostile" : "npc";
            if (actor.Entity.Kind != WorldEntityKind.Npc) return null;
            if (actor.Definition?.Hostile == true) return showMonsterNames ? "hostile" : null;
            return showNpcNames ? "npc" : null;
        }

        bool IsGroupMember(int id)
        {
            foreach (var member in social.Members)
                if (member.Id == id) return true;
            return false;
        }

        GameplayWorldAnnotations GetWorldAnnotations()
        {
            return worldAnnotations ??= new GameplayWorldAnnotations(layers.Host(UiLayer.Hud));
        }

        void RecordCombatPresentation(CombatUpdate combat, bool outgoing)
        {
            if (!showDamageNumbers && !showCombatChat) return;
            int playerId = session.Snapshot.PlayerId;
            bool chatChanged = false;
            foreach (var hit in combat.Hits)
            {
                if (hit.Damage <= 0) continue;
                bool incoming = hit.Kind == WorldEntityKind.Player && hit.Id == playerId;
                if (!incoming && !outgoing) continue;

                if (showDamageNumbers) GetWorldAnnotations().ShowDamage(hit, incoming);
                if (!showCombatChat) continue;
                string other = incoming ? ResolveCombatName(combat.AttackerKind, combat.AttackerId) : ResolveCombatName(hit.Kind, hit.Id);
                string key = incoming ? "ui.hud.chat.combat.receive" : "ui.hud.chat.combat.attack";
                string damage = hit.Damage.ToString(CultureInfo.InvariantCulture);
                AppendChat(ChatChannel.All, ChatLine.Localized(key, text => text
                    .Replace("{damage}", damage).Replace("{actor}", other)), incoming ? "receive" : "attack");
                chatChanged = true;
            }
            if (chatChanged) RefreshChat(chatView);
        }

        string ResolveCombatName(WorldEntityKind kind, int id)
        {
            var actor = worldAnnotations?.FindActor(kind, id);
            var entity = actor ? actor.Entity : null;
            if (entity == null && socialPeers != null)
                foreach (var peer in socialPeers())
                    if (peer.Kind == kind && peer.Id == id) { entity = peer; break; }
            string title = GameplayWorldAnnotations.ActorName(entity, language);
            return !string.IsNullOrEmpty(title) ? title : kind == WorldEntityKind.Player ? T("ui.world_annotations.player") + id : T("ui.world_annotations.npc") + id;
        }

        internal void DisposeWorldAnnotations()
        {
            worldAnnotations?.Dispose();
            worldAnnotations = null;
        }
    }

    internal sealed class GameplayWorldAnnotations : IDisposable
    {
        const float NpcDistance = 30, PlayerHeight = 1.6f, MinSpeechTime = 7, DamageLifetime = 1;
        const int MaxDamagePopups = 24, MaxBubbles = 32;
        static readonly EventCallback<GeometryChangedEvent> SpeechLayout = OnSpeechLayout;
        readonly VisualElement overlay, nameLayer, bubbleLayer, damageLayer;
        readonly VisualTreeAsset nameTemplate = FFView.LoadTemplate("ui/views/Retrobution/WorldNameplate");
        readonly VisualTreeAsset speechTemplate = FFView.LoadTemplate("ui/views/Retrobution/WorldSpeech");
        readonly VisualTreeAsset damageTemplate = FFView.LoadTemplate("ui/views/Retrobution/WorldDamage");
        readonly Dictionary<(string Subject, int Id), Mark> names = new();
        readonly Dictionary<(WorldEntityKind, int), Mark> bubbles = new();
        readonly List<Mark> damage = new();
        readonly Stack<Mark> namePool = new();
        readonly Stack<Mark> damagePool = new();
        readonly Stack<Mark> bubblePool = new();
        readonly HashSet<(string Subject, int Id)> active = new();
        readonly List<(string Subject, int Id)> expiredNames = new();
        readonly List<(WorldEntityKind, int)> removed = new();
        NetworkWorldController lastWorld;
        NetworkWorldEntities replicaSet;
        int mapNumber;

        sealed class Mark
        {
            public VisualElement View;
            public Label Text, Coordinates;
            public float NextReading;
            public VisualElement SpeechTail;
            public WorldEntityKind Kind;
            public int ActorId, NpcType;
            public float Start, Expiry;
            public Vector3 LastPoint;
            public bool HasPoint;
            public bool NpcWasClose, Quest;
            public string Greeting;
            public Queue<string> PendingQuestLines;
            public int DeliveryEscort;
            public string DeliveryText, DeliveryCaption;
            public float ReplyAt;
        }

        internal GameplayWorldAnnotations(VisualElement host)
        {
            overlay = FFView.InstantiateRoot("ui/views/Retrobution/WorldAnnotations");
            host.Insert(0, overlay);
            nameLayer = FFView.RequireClass<VisualElement>(overlay, "world-names-layer");
            bubbleLayer = FFView.RequireClass<VisualElement>(overlay, "world-speech-layer");
            damageLayer = FFView.RequireClass<VisualElement>(overlay, "world-damage-layer");
        }

        static Mark RentMark(Stack<Mark> pool, VisualElement layer, VisualTreeAsset template, string textRole)
        {
            if (!pool.TryPop(out var mark))
            {
                var view = FFView.InstantiateRoot<VisualElement>(template);
                mark = new Mark { View = view, Text = FFView.RequireClass<Label>(view, textRole) };
            }
            layer.Add(mark.View);
            return mark;
        }

        static void ReturnMark(Stack<Mark> pool, Mark mark)
        {
            mark.View.RemoveFromHierarchy();
            mark.View.RemoveFromClassList("world-annotation--visible");
            pool.Push(mark);
        }

        internal void ApplyToggles(bool showDamage, bool showSpeech)
        {
            if (!showDamage) ClearDamage();
            if (!showSpeech) ClearBubbles(keepGreetings: true);
        }

        internal void ApplyNight(bool night) => bubbleLayer.EnableInClassList("world-speech-layer--night", night);

        internal void ShowDamage(CombatHit hit, bool incoming)
        {
            if (damage.Count == MaxDamagePopups) RemoveDamage(0);
            var mark = RentMark(damagePool, damageLayer, damageTemplate, "world-damage-copy");
            mark.HasPoint = false;
            mark.View.style.opacity = StyleKeyword.Null;
            mark.View.EnableInClassList("world-damage--incoming", incoming);
            mark.Text.text = hit.Damage.ToString(CultureInfo.InvariantCulture);
            mark.Kind = hit.Kind;
            mark.ActorId = hit.Id;
            mark.Start = Time.unscaledTime;
            mark.Expiry = mark.Start + DamageLifetime;
            damage.Add(mark);
        }

        void RemoveDamage(int index)
        {
            ReturnMark(damagePool, damage[index]);
            damage.RemoveAt(index);
        }

        internal void ShowPlayerBubble(int player, string message)
        {
            if (player <= 0) return;
            ShowBubble((WorldEntityKind.Player, player), player, 0, message);
        }

        internal void ShowNpcBubble(WorldEntity npc, string message, bool quest = false)
            => ShowBubble((WorldEntityKind.Npc, npc.Id), npc.Id, npc.NpcType, message, quest);

        internal void ShowDeliveryBubble(WorldEntity npc, string message, string speaker, int escortType, bool reply)
        {
            ShowNpcBubble(npc, message, quest: true);
            var mark = bubbles[(WorldEntityKind.Npc, npc.Id)];
            mark.DeliveryText = message;
            mark.DeliveryCaption = message.WithPrefix(speaker + ": ");
            if (!reply)
            {
                mark.DeliveryEscort = escortType;
                return;
            }
            // Both edges can arrive in one frame. Keep the reply on its actor and
            // in the map's own bubble collection so changing maps cancels it.
            foreach (var first in bubbles.Values)
            {
                if (first.DeliveryEscort != escortType) continue;
                first.ReplyAt = mark.Start = Mathf.Max(mark.Start, first.Start + MinSpeechTime);
                break;
            }
        }

        internal bool ShowingDelivery
        {
            get
            {
                foreach (var mark in bubbles.Values)
                    if (mark.DeliveryText != null && mark.View.ClassListContains("world-annotation--visible")) return true;
                return false;
            }
        }

        internal void ShowNpcGreeting(WorldEntity npc, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            ShowNpcBubble(npc, text);
            bubbles[(WorldEntityKind.Npc, npc.Id)].Greeting = text;
        }

        internal void EndConversation(int npcId, bool showSpeech)
        {
            // Release the pinned greeting without restarting the current line's reading time.
            if (!showSpeech) DismissNpcSpeech(npcId);
            else if (bubbles.TryGetValue((WorldEntityKind.Npc, npcId), out var mark)) mark.Greeting = null;
        }

        internal void DismissGreeting(int npcId)
        {
            var key = (WorldEntityKind.Npc, npcId);
            if (!bubbles.TryGetValue(key, out var mark)) return;
            mark.Greeting = null;
            if (!mark.Quest) DismissNpcSpeech(npcId);
        }

        internal void DismissQuestSpeech(WorldEntity npc)
        {
            if (!bubbles.TryGetValue((WorldEntityKind.Npc, npc.Id), out var mark) || !mark.Quest) return;
            string greeting = mark.NpcType == npc.NpcType ? mark.Greeting : null;
            DismissNpcSpeech(npc.Id);
            ShowNpcGreeting(npc, greeting);
        }

        void DismissNpcSpeech(int npcId) => RemoveBubble((WorldEntityKind.Npc, npcId));

        void RemoveBubble((WorldEntityKind, int) key)
        {
            if (!bubbles.Remove(key, out var mark)) return;
            ReturnMark(bubblePool, mark);
            mark.Greeting = null;
            mark.PendingQuestLines?.Clear();
            ClearDelivery(mark);
            mark.Text.UnregisterCallback(SpeechLayout);
            mark.Text.SetCopy("");
            mark.Text.style.width = StyleKeyword.Null;
            mark.SpeechTail.style.translate = StyleKeyword.Null;
        }

        void ShowBubble((WorldEntityKind, int) key, int actor, int npcType, string message, bool quest = false)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            if (!bubbles.TryGetValue(key, out var mark))
            {
                if (bubbles.Count == MaxBubbles)
                {
                    var oldest = key;
                    float start = float.PositiveInfinity;
                    foreach (var entry in bubbles)
                        if (entry.Value.Greeting == null && entry.Value.Start < start) { start = entry.Value.Start; oldest = entry.Key; }
                    RemoveBubble(oldest);
                }
                bubbles[key] = mark = RentMark(bubblePool, bubbleLayer, speechTemplate, "world-speech-copy");
                mark.SpeechTail ??= FFView.RequireClass<VisualElement>(mark.View, "world-speech-tail");
            }
            else if (key.Item1 == WorldEntityKind.Npc && mark.NpcType == npcType && mark.Quest)
            {
                // Only the selected NPC's dialogue stores a greeting. Ambient lines never queue.
                if (quest) (mark.PendingQuestLines ??= new()).Enqueue(message);
                return;
            }
            else
            {
                if (mark.NpcType != npcType) mark.Greeting = null;
                mark.PendingQuestLines?.Clear();
            }
            mark.ActorId = actor;
            mark.NpcType = npcType;
            mark.Kind = key.Item1;
            mark.NpcWasClose = false;
            SetSpeech(mark, message, quest, Time.time);
        }

        static void ClearDelivery(Mark mark)
        {
            if (mark.DeliveryText == null) return;
            mark.DeliveryText = mark.DeliveryCaption = null;
            mark.DeliveryEscort = 0;
            mark.ReplyAt = 0;
            mark.SpeechTail.style.visibility = StyleKeyword.Null;
        }

        static void SetSpeech(Mark mark, string message, bool quest, float start)
        {
            ClearDelivery(mark);
            mark.Quest = quest;
            mark.Start = start;
            mark.Expiry = mark.Start + MinSpeechTime;
            mark.View.EnableInClassList("world-speech--ordinary", mark.Kind == WorldEntityKind.Npc && !quest);
            mark.View.EnableInClassList("world-speech--quest", quest);
            if (mark.Kind == WorldEntityKind.Npc)
            {
                if (quest) mark.View.BringToFront();
                else mark.View.SendToBack();
                SetNpcSpeech(mark.Text, message);
            }
            else
            {
                mark.Text.text = message;
                LocalizationTarget.Exclude(mark.Text);
            }
        }

        internal static void SetNpcSpeech(Label label, string message)
        {
            label.SetCopy(message);
            if (label.layout.height > 0) MeasureNpcSpeech(label);
            else label.RegisterCallback(SpeechLayout);
        }

        static void OnSpeechLayout(GeometryChangedEvent evt)
        {
            if (evt.newRect.height <= 0) return;
            var label = (Label)evt.currentTarget;
            label.UnregisterCallback(SpeechLayout);
            MeasureNpcSpeech(label);
        }

        internal void RefreshSpeech(string key, string language)
        {
            // The delivery bubble switches between an overhead and an offscreen caption.
            // Both are cached, so a change must survive the next camera update.
            string Updated(string text)
            {
                var source = LocalizedText.Source(text);
                if (source == null || key != null && key != source.Key) return text;
                string value = LocalizationCatalog.Lookup(source.Key, language);
                return source.Render == null ? value : LocalizedText.Transform(value, source.Render);
            }
            foreach (var mark in bubbles.Values)
            {
                if (mark.Kind != WorldEntityKind.Npc) continue;
                mark.Greeting = Updated(mark.Greeting);
                mark.DeliveryText = Updated(mark.DeliveryText);
                mark.DeliveryCaption = Updated(mark.DeliveryCaption);
                var pending = mark.PendingQuestLines;
                for (int i = pending?.Count ?? 0; i > 0; --i)
                    pending.Enqueue(Updated(pending.Dequeue()));
                if (mark.Text.layout.height > 0) MeasureNpcSpeech(mark.Text);
            }
        }

        static void MeasureNpcSpeech(Label label)
        {
            // PrintName chooses the width before wrapping. With auto width UI Toolkit
            // would shrink the box to the longest line after wrapping.
            var size = label.MeasureTextSize(label.text, 0, VisualElement.MeasureMode.Undefined,
                0, VisualElement.MeasureMode.Undefined);
            label.style.width = size.x + label.resolvedStyle.paddingLeft + label.resolvedStyle.paddingRight;
        }

        internal NetworkEntityView FindActor(WorldEntityKind kind, int id) => FindActor(replicaSet, kind, id);

        internal bool HasVisibleSpeech(WorldEntity entity) =>
            bubbles.TryGetValue((entity.Kind, entity.Id), out var mark) && mark.View.ClassListContains("world-annotation--visible");

        static NetworkEntityView FindActor(NetworkWorldEntities replicas, WorldEntityKind kind, int id)
        {
            if (!replicas) return null;
            foreach (var view in replicas.Actors)
                if (view && view.Entity != null && view.Entity.Kind == kind && view.Entity.Id == id) return view;
            return null;
        }

        internal static bool VisibleActor(NetworkEntityView actor) => actor && actor.isActiveAndEnabled && actor.Entity != null &&
            !actor.Entity.Hidden && actor.Definition?.HiddenMarker != true;

        // Location probes have a replicated position but no visible model or health.
        // Include only NPCs in this exception. Hidden players stay hidden.
        internal static bool DiagnosticActor(NetworkEntityView actor) => actor && (actor.IsNpc || VisibleActor(actor));

        static Vector3 Head(NetworkEntityView actor, float fraction)
        {
            var point = actor.transform.position + Vector3.up * ((actor.Definition?.Height ?? actor.TargetHeight) * actor.transform.lossyScale.y * fraction);
            if (!actor.IsNpc && actor.Avatar && actor.Avatar.PersonalVehicleId > 0) point.y += .35f;
            if (actor.IsNpc && actor.Definition is { Hostile: false })
                point.y = actor.NpcHeadTop;
            point.y = Mathf.Max(point.y, actor.OverheadIconTop);
            return point;
        }

        internal static float SpeechLifetime(float height) => height > 0 ? Mathf.Max(MinSpeechTime, height / 5) : MinSpeechTime;

        internal void Tick(NetworkWorldController world, bool blocked, int localId, string localName,
            Func<NetworkEntityView, string> nameRole, bool self, bool showNames, string language, int? speakingNpc,
            VisualElement objective = null, bool debugIds = false, ChatLocations locations = null,
            NetworkEntityView target = null, IReadOnlyCollection<ShinyInterest> shinies = null,
            VisualElement conversationPanel = null)
        {
            var replicas = world ? world.Replicas : null;
            if (lastWorld != world || replicaSet != replicas || world && mapNumber != world.MapNumber)
            {
                if (lastWorld)
                {
                    ClearDamage();
                    ClearBubbles();
                }
                lastWorld = world;
                replicaSet = replicas;
                mapNumber = world ? world.MapNumber : 0;
            }

            bool ready = world && world.LocalReady && world.View && replicaSet;
            overlay.EnableInClassList("world-annotations--hidden", !ready || blocked && !showNames && !speakingNpc.HasValue);
            float now = Time.unscaledTime;
            if (ready && showNames)
                TickNames(world, localId, localName, blocked && !debugIds ? null : nameRole, self, language, debugIds, locations, target, shinies);
            else ClearNames();

            for (int i = damage.Count - 1; i >= 0; i--)
            {
                var mark = damage[i];
                if (now >= mark.Expiry)
                {
                    RemoveDamage(i);
                    continue;
                }
                if (!ready) continue;
                var actor = FindActor(mark.Kind, mark.ActorId);
                if (mark.ActorId == localId && mark.Kind == WorldEntityKind.Player)
                {
                    mark.LastPoint = world.Player.position + Vector3.up * PlayerHeight;
                    mark.HasPoint = true;
                }
                else if (VisibleActor(actor))
                {
                    mark.LastPoint = Head(actor, 1);
                    mark.HasPoint = true;
                }
                float age = Mathf.Clamp01((now - mark.Start) / DamageLifetime);
                Draw(mark.View, mark.HasPoint && !blocked, world.View, mark.LastPoint, 28 * age);
                mark.View.style.opacity = 1 - age * age;
            }
            removed.Clear();
            float speechTime = Time.time;
            foreach (var item in bubbles)
            {
                var mark = item.Value;
                bool conversation = mark.Kind == WorldEntityKind.Npc && mark.ActorId == speakingNpc;
                if (speechTime < mark.Start) continue;
                // PrintName times the padded text box, excluding the artwork below it.
                float boxHeight = (mark.Kind == WorldEntityKind.Npc ? mark.Text : mark.View).resolvedStyle.height;
                mark.Expiry = mark.ReplyAt > 0 ? mark.ReplyAt : mark.Start + SpeechLifetime(boxHeight);
                if (speechTime > mark.Expiry && mark.PendingQuestLines?.Count > 0)
                {
                    SetSpeech(mark, mark.PendingQuestLines.Dequeue(), true, speechTime);
                }
                else if (speechTime > mark.Expiry && mark.Greeting != null)
                {
                    if (mark.Quest) SetSpeech(mark, mark.Greeting, false, speechTime);
                }
                else if (speechTime > mark.Expiry)
                {
                    removed.Add(item.Key);
                    continue;
                }
                if (!ready) continue;
                if (blocked && !conversation)
                {
                    mark.View.RemoveFromClassList("world-annotation--visible");
                    continue;
                }
                bool selfSpeech = mark.Kind == WorldEntityKind.Player && mark.ActorId == localId;
                var actor = selfSpeech ? null : FindActor(mark.Kind, mark.ActorId);
                bool visible = selfSpeech || VisibleActor(actor) && (mark.Kind != WorldEntityKind.Npc || actor.Entity.NpcType == mark.NpcType);
                Vector3 point = selfSpeech ? world.Player.position + Vector3.up * (PlayerHeight * .9f)
                    : visible ? Head(actor, mark.Kind == WorldEntityKind.Npc ? .8f : .9f) : default;
                // The menu can open before LateUpdate has cut to the speaker.
                // Projecting with the previous camera puts the greeting behind the menu.
                if (visible && conversation)
                {
                    point.y = world.ConversationHeadTop;
                    visible = float.IsFinite(point.y);
                }
                if (visible && actor && actor.NpcAnimator)
                    point.y += actor.NpcAnimator.SpeechClearance;
                string role = actor && !blocked ? nameRole(actor) : null;
                if (!conversation && mark.Kind == WorldEntityKind.Npc)
                {
                    float limit = NpcDistance + (mark.NpcWasClose ? 1 : 0);
                    mark.NpcWasClose = visible && (point - world.Player.position).sqrMagnitude <= limit * limit;
                    visible &= mark.NpcWasClose;
                }
                if (visible && !selfSpeech && !conversation &&
                    Physics.Linecast(world.View.transform.position, point, out var obstruction, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    visible = obstruction.transform.IsChildOf(actor.transform) || obstruction.transform.IsChildOf(world.Player);
                if (mark.DeliveryText != null && mark.NpcWasClose && !conversation)
                {
                    // The hand-off happens automatically, with no conversation
                    // camera. Keep the line readable when its speaker is at our side.
                    bool inFrame = TryProject(world.View, point, out _) && visible;
                    string line = inFrame ? mark.DeliveryText : mark.DeliveryCaption;
                    if (mark.Text.text != line) SetNpcSpeech(mark.Text, line);
                    mark.SpeechTail.style.visibility = inFrame ? Visibility.Visible : Visibility.Hidden;
                    if (!inFrame)
                    {
                        float side = Vector3.Dot(point - world.View.transform.position, world.View.transform.right);
                        mark.View.AddToClassList("world-annotation--visible");
                        PlaceAnnotation(mark.View, overlay, new Vector3(side < 0 ? .27f : .73f, .43f, 1), 0, mark.SpeechTail,
                            objective: objective);
                        continue;
                    }
                }
                float gap = conversation ? 38 : 20;
                if (!conversation && visible && locations?.HasLabels == true)
                {
                    string subject = selfSpeech ? "self" : ChatLocation.ActorSubject(actor);
                    if (names.TryGetValue((subject, mark.ActorId), out var plate) && plate.View.ClassListContains("world-nameplate--location"))
                    {
                        point.y = Mathf.Max(point.y, plate.LastPoint.y);
                        gap += 23;
                    }
                }
                if (role != null || selfSpeech && self) gap += debugIds ? 23 : 15;
                Draw(mark.View, visible, world.View, point, gap,
                    mark.SpeechTail, conversation, conversation ? conversationPanel : mark.DeliveryText != null ? objective : null);
            }
            foreach (var key in removed) RemoveBubble(key);
        }

        void TickNames(NetworkWorldController world, int localId, string localName, Func<NetworkEntityView, string> nameRole,
            bool self, string language, bool debugIds, ChatLocations locations, NetworkEntityView target,
            IReadOnlyCollection<ShinyInterest> shinies)
        {
            active.Clear();
            nameLayer.EnableInClassList("world-nameplates--ids", debugIds);
            var own = locations?.For("self", localId);
            var player = world.Player;
            if (self || own.HasValue)
            {
                string name = !self ? null : debugIds ? $"PC #{localId}" : localName;
                var point = player.position + Vector3.up * (own.HasValue ? PlayerHeight + .1f : PlayerHeight * .9f);
                AddName(("self", localId), name, "self", world.View, point, own, player.position, player.eulerAngles.y);
            }

            foreach (var actor in replicaSet.Actors)
            {
                if (!DiagnosticActor(actor)) continue;
                var entity = actor.Entity;
                if (entity.Kind == WorldEntityKind.Player && entity.Id == localId) continue;
                string subject = ChatLocation.ActorSubject(actor);
                var location = actor == target ? locations?.For("target") : null;
                location ??= locations?.For(subject, entity.Id);
                bool probe = !VisibleActor(actor);
                if (probe && !debugIds && !location.HasValue) continue;
                if (!probe && entity.Hp <= 0 && !(location.HasValue && entity.Kind == WorldEntityKind.Transportation)) continue;
                var position = actor.transform.position;
                if ((position - player.position).sqrMagnitude > NpcDistance * NpcDistance) continue;
                string role = probe && !debugIds ? null : nameRole?.Invoke(actor);
                if (role == null && !location.HasValue) continue;
                var point = probe ? position + Vector3.up * .6f
                    : location.HasValue ? Head(actor, 1) + Vector3.up * .1f
                    : Head(actor, entity.Kind == WorldEntityKind.Player ? .9f : .8f);
                if (!TryProject(world.View, point, out _)) continue;
                if (!probe && Physics.Linecast(world.View.transform.position, point, out var obstruction,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                    !obstruction.transform.IsChildOf(actor.transform) && !obstruction.transform.IsChildOf(player)) continue;
                string name = role == null ? null : debugIds ? DebugId(actor) : ActorName(entity, language, actor.Definition);
                AddName((subject, entity.Id), name, role, world.View, point, location, position, location.HasValue ? actor.transform.eulerAngles.y : 0,
                    new Vector3Int(entity.X, entity.Y, entity.Z), entity.Angle);
            }
            if (locations?.HasLabels == true) TickOtherLocations(world, locations, shinies);

            expiredNames.Clear();
            foreach (var item in names)
            {
                if (active.Contains(item.Key)) continue;
                expiredNames.Add(item.Key);
                ReturnMark(namePool, item.Value);
            }
            foreach (var key in expiredNames) names.Remove(key);
        }

        void TickOtherLocations(NetworkWorldController world, ChatLocations locations, IReadOnlyCollection<ShinyInterest> shinies)
        {
            var nano = world.LocalNano;
            if (locations.For("nano") is { } query && nano && nano.Model && nano.Model.activeInHierarchy)
            {
                var model = nano.Model.transform;
                AddName(("nano", nano.NanoId), null, null, world.View, model.position + Vector3.up * 1.2f,
                    query, model.position, model.eulerAngles.y);
            }

            if (shinies == null || !locations.Includes("shiny")) return;
            foreach (var shiny in shinies)
            {
                if (shiny.Removed || shiny.Map != world.MapNumber || locations.For("shiny", shiny.Id) is not { } location) continue;
                var position = WorldCoordinates.FromServer(shiny.X, shiny.Y, shiny.Z);
                if ((position - world.Player.position).sqrMagnitude > NpcDistance * NpcDistance) continue;
                var point = position + Vector3.up * .6f;
                if (!TryProject(world.View, point, out _)) continue;
                if (Physics.Linecast(world.View.transform.position, point, out var obstruction,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                    !obstruction.transform.IsChildOf(world.Player)) continue;
                AddName(("shiny", shiny.Id), null, null, world.View, point, location, position, 0,
                    new Vector3Int(shiny.X, shiny.Y, shiny.Z), 0);
            }
        }

        internal static string DebugId(NetworkEntityView actor) => actor.Entity.Kind switch
        {
            WorldEntityKind.Player => $"PC #{actor.Entity.Id}",
            WorldEntityKind.Transportation => $"Transport #{actor.Entity.Id} ({actor.Entity.TransportationType})",
            _ => $"{(actor.Definition?.Hostile == true ? "Mob" : "NPC")} #{actor.Entity.Id} ({actor.Entity.NpcType})"
        };

        void AddName((string Subject, int Id) key, string name, string role, Camera camera, Vector3 point,
            ChatLocation? location, Vector3 position, float yaw, Vector3Int? server = null, int? heading = null)
        {
            bool hasName = !string.IsNullOrWhiteSpace(name);
            if (!hasName && !location.HasValue) return;
            active.Add(key);
            if (!names.TryGetValue(key, out var nameplate))
            {
                nameplate = RentMark(namePool, nameLayer, nameTemplate, "world-nameplate-copy");
                nameplate.Coordinates ??= FFView.RequireClass<Label>(nameplate.View, "world-nameplate-location");
                nameplate.NextReading = 0;
                names.Add(key, nameplate);
            }
            nameplate.View.EnableInClassList("world-nameplate--unnamed", !hasName);
            if (nameplate.Text.text != (name ?? "")) nameplate.Text.text = name ?? "";
            nameplate.View.EnableInClassList("world-nameplate--location", location.HasValue);
            // Follow movement every frame, but avoid formatting coordinates at render frequency.
            if (location.HasValue)
            {
                nameplate.LastPoint = point;
                if (Time.unscaledTime >= nameplate.NextReading)
                {
                    nameplate.Coordinates.text = location.Value.Position(position, yaw, server, heading);
                    nameplate.NextReading = Time.unscaledTime + .1f;
                }
            }
            else nameplate.NextReading = 0;
            nameplate.View.EnableInClassList("world-nameplate--group", role == "group");
            nameplate.View.EnableInClassList("world-nameplate--hostile", role == "hostile");
            Draw(nameplate.View, true, camera, point, 0);
        }

        internal static string ActorName(WorldEntity entity, string language, WorldNpcDefinition definition = null)
        {
            if (entity == null) return null;
            if (entity.Kind == WorldEntityKind.Player) return entity.Character?.DisplayName;
            if (entity.Kind != WorldEntityKind.Npc) return null;
            return NpcName(entity.NpcType, language, definition);
        }

        internal static string NpcName(int npc, string language, WorldNpcDefinition definition = null)
        {
            string key = "content.npc." + npc + ".name";
            string name = LocalizationCatalog.Lookup(key, language);
            return name == key ? (definition ?? WorldNpcCatalog.Load().Find(npc))?.Name ?? "" : name;
        }

        static bool TryProject(Camera camera, Vector3 point, out Vector3 screen, bool conversation = false)
        {
            screen = camera.WorldToViewportPoint(point);
            // A tall speaker can extend above the fixed conversation shot.
            // PlaceAnnotation keeps the bubble below the upper letterbox bar.
            return screen.z > 0 && screen.x >= 0 && screen.x <= 1 && screen.y >= 0 && (conversation || screen.y <= 1);
        }

        void Draw(VisualElement view, bool visible, Camera camera, Vector3 position, float lift, VisualElement tail = null,
            bool conversation = false, VisualElement objective = null)
        {
            Vector3 screen = default;
            visible = visible && TryProject(camera, position, out screen, conversation);
            view.EnableInClassList("world-annotation--visible", visible);
            if (visible)
            {
                PlaceAnnotation(view, overlay, screen, lift, tail, conversation, objective);
            }
        }

        internal static void PlaceAnnotation(VisualElement view, VisualElement host, Vector3 viewport, float lift, VisualElement tail,
            bool conversation = false, VisualElement objective = null)
        {
            float width = host.resolvedStyle.width, height = host.resolvedStyle.height;
            if (!(width > 0 && height > 0)) return;
            float scale = conversation ? RetrobutionLayout.MissionScale(width, height) : RetrobutionLayout.HudScale(height);
            float x = viewport.x * width;
            float y = (1 - viewport.y) * height - lift * scale;
            if (tail != null && view.layout.width > 0 && view.layout.height > 0)
            {
                float halfWidth = Mathf.Min(width, view.layout.width * scale) * .5f;
                float speakerX = x;
                // Fixed cameras can leave the speaker directly under the mission
                // menu. Shift the balloon and keep its tail pointing to the speaker.
                float right = width;
                if (objective != null && objective.resolvedStyle.display != DisplayStyle.None)
                {
                    var bounds = objective.worldBound;
                    var corner = host.WorldToLocal(bounds.min);
                    float edge = corner.x - 6 * scale;
                    if (edge >= 2 * halfWidth && y > corner.y && y - view.layout.height * scale < host.WorldToLocal(bounds.max).y)
                        right = Mathf.Min(right, edge);
                }
                x = Mathf.Clamp(x, halfWidth, right - halfWidth);
                // At a screen edge only the frame slides away from the speaker.
                float limit = Mathf.Max(0, view.layout.width * .5f - 10);
                tail.style.translate = new Translate(Mathf.Clamp((speakerX - x) / scale, -limit, limit), 0);
                // Keep the speaker's greeting inside the unobscured part of the frame.
                float top = conversation ? height * .16f : 0;
                float minY = top + view.layout.height * scale;
                y = Mathf.Max(minY, y);
            }
            view.style.scale = new Scale(new Vector3(scale, scale, 1));
            view.style.left = x;
            view.style.top = y;
        }

        void ClearNames()
        {
            foreach (var mark in names.Values) ReturnMark(namePool, mark);
            names.Clear();
        }

        void ClearBubbles(bool keepGreetings = false)
        {
            removed.Clear();
            foreach (var item in bubbles)
            {
                if (keepGreetings && item.Value.Greeting != null) continue;
                removed.Add(item.Key);
            }
            foreach (var key in removed) RemoveBubble(key);
        }

        void ClearDamage()
        {
            foreach (var mark in damage) ReturnMark(damagePool, mark);
            damage.Clear();
        }

        public void Dispose() => overlay.RemoveFromHierarchy();
    }
}
