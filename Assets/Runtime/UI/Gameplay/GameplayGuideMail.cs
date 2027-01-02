using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        internal sealed class GuideMailEntry
        {
            public long Index;
            public int Npc, BodyId, Mission;
            public bool Offer;
            public string Sender, Subject, Body;
        }

        int guideMailPage;
        IReadOnlyList<GuideMailEntry> guideMails = Array.Empty<GuideMailEntry>();
        readonly HashSet<int> announcedGuideMail = new();
        readonly HashSet<int> readGuideMail = new();
        readonly Queue<int> pendingGuideMail = new();
        readonly GameplayMissionCard guideMailNotice = new();
        string guideReceiptKey;
        bool UnreadGuideMail
        {
            get
            {
                for (int i = 0; i < guideMails.Count; i++)
                    if (!readGuideMail.Contains(guideMails[i].BodyId)) return true;
                return false;
            }
        }

        void LoadGuideReceipts(long uid)
        {
            guideReceiptKey = uid > 0 ? "FFOne.GuideMail.Read." + uid : null;
            readGuideMail.Clear();
            if (guideReceiptKey == null) return;
            foreach (string value in PlayerPrefs.GetString(guideReceiptKey, "").Split(','))
                if (int.TryParse(value, out int body)) readGuideMail.Add(body);
        }

        void ReadGuideLetter(int body)
        {
            if (!readGuideMail.Add(body) || guideReceiptKey == null) return;
            PlayerPrefs.SetString(guideReceiptKey, string.Join(",", readGuideMail.OrderBy(id => id)));
            PlayerPrefs.Save();
        }

        readonly Dictionary<int, WorldMissionDefinition> handInLetters = new();

        void UpdateGuideMailNotices(bool initial = false)
        {
            guideMails = BuildGuideMail();
            // Restored unread letters still light the badge, but are not new deliveries.
            foreach (var mail in guideMails)
            {
                if (!announcedGuideMail.Add(mail.BodyId) || initial || readGuideMail.Contains(mail.BodyId)) continue;
                pendingGuideMail.Enqueue(mail.BodyId);
            }
        }

        void TickGuideMailNotice(VisualElement parent, float delta, bool visible, VisualElement above, VisualElement below)
        {
            if (pendingGuideMail.Count == 0) return;
            guideMailNotice.SetVisible(visible);
            if (!visible) return;
            while (pendingGuideMail.TryPeek(out int body))
            {
                // A letter can be read or withdrawn during an earlier call or journal entry.
                int index = GuideLetterIndex(body);
                if (index < 0 || readGuideMail.Contains(body))
                {
                    DismissGuideMailNotice();
                    continue;
                }
                if (!guideMailNotice.Bound(language))
                {
                    var mail = guideMails[index];
                    var portrait = FFWidgets.Texture(GameplayUiCatalog.Load().NpcPortrait(mail.Npc, language));
                    bool arriving = !guideMailNotice.Visible;
                    guideMailNotice.Bind(parent, language, mail.Sender, mail.Body,
                        portrait ? portrait : FFWidgets.Texture(GameplayMinimap.Art + "new-mail"), mail: true);
                    if (arriving) playSound?.Invoke("email_arrived");
                }
                if (guideMailNotice.Tick(delta, above, below)) DismissGuideMailNotice();
                return;
            }
        }

        int GuideLetterIndex(int body)
        {
            for (int i = 0; i < guideMails.Count; i++)
                if (guideMails[i].BodyId == body) return i;
            return -1;
        }

        void DismissGuideMailNotice()
        {
            pendingGuideMail.Dequeue();
            guideMailNotice.Clear();
        }

        void ClearGuideMailNotices()
        {
            pendingGuideMail.Clear();
            guideMailNotice.Clear();
        }

        void ReceiveMissionLetter(WorldMissionDefinition rule, GameplayMissionEdge edge, WorldMissionDialogue dialogue)
        {
            if (edge != GameplayMissionEdge.Start) handInLetters.Remove(rule.TaskId);
            // A retry can reach the same stage via a branch that sends no letter.
            if (edge == GameplayMissionEdge.Success) handInLetters.Remove(rule.NextTask);
            if (dialogue.MessageType is not (4 or 6) || dialogue.MessageString <= 0 || dialogue.MessageNpc <= 0) return;
            // Some transitions deliver the letter on the successful hand-in
            // rather than START. Only the actual predecessor knows which branch won.
            if (edge == GameplayMissionEdge.Success && rule.NextTask > 0)
            {
                handInLetters[rule.NextTask] = rule;
                UpdateGuideMailNotices();
                RefreshMail();
            }
        }

        IReadOnlyList<GuideMailEntry> BuildGuideMail() => GuideLetters(session.Snapshot, language, handInLetters);

        internal static IReadOnlyList<GuideMailEntry> GuideLetters(GameplayUiState state, string language,
            IReadOnlyDictionary<int, WorldMissionDefinition> handIns = null)
        {
            if (!state.IsActive || state.IsTutorial) return Array.Empty<GuideMailEntry>();
            var rules = WorldMissionCatalog.Load();
            var text = GameplayUiCatalog.Load();
            var result = new List<GuideMailEntry>();
            var active = state.RunningQuests.Select(quest => rules.Find(quest.TaskId)).Where(rule => rule != null && !rule.IsTechnical).ToArray();
            int mentorIndex = state.Guide - 1;
            foreach (var rule in active)
            {
                if (handIns == null || !handIns.TryGetValue(rule.TaskId, out var previous))
                    previous = rules.Find(rule.HandInLetterTask);
                if (previous != null && previous.MissionId == rule.MissionId && previous.NextTask == rule.TaskId)
                    Add(previous, previous.SuccessDialogue.MessageNpc, previous.SuccessDialogue.MessageString);
                // cnEmailSystemManager.AddEmail(MissionElement), 0x06000249:
                // the email is a mission message of type4/6, independent of player mail packets.
                if (rule.StartDialogue == null || (rule.StartDialogue.MessageType != 4 && rule.StartDialogue.MessageType != 6)) continue;
                int body = rule.StartDialogue.MessageString;
                // ClickComEmail's active-message fallback is restricted to guides1..4.
                if (body <= 0 && mentorIndex >= 0 && mentorIndex < 4 && mentorIndex < (rule.MentorEmailIds?.Length ?? 0)) body = rule.MentorEmailIds[mentorIndex];
                Add(rule, rule.StartDialogue.MessageNpc, body);
            }
            AddAvailableGuideMail();
            return result;

            void Add(WorldMissionDefinition rule, int npc, int body, bool offer = false)
            {
                if (npc <= 0 || body <= 0 || result.Any(mail => mail.Index == -rule.TaskId ||
                    mail.Npc == npc && mail.BodyId == body || offer && mail.Mission == rule.MissionId)) return;
                string message = body == rule.StartDialogue?.MessageString
                    ? text.DialogueLine(rule, GameplayMissionEdge.Start, false, language)
                    : body == rule.SuccessDialogue?.MessageString
                        ? text.DialogueLine(rule, GameplayMissionEdge.Success, false, language)
                        : text.MissionLine(body, language);
                if (string.IsNullOrWhiteSpace(message)) return;
                result.Add(new GuideMailEntry { Index = -rule.TaskId, Npc = npc, Offer = offer,
                    Mission = rule.MissionId, BodyId = body, Sender = GameplayWorldAnnotations.NpcName(npc, language),
                    Subject = text.MissionEdits.TryGetValue((-rule.MissionId, "title", language), out var title)
                        ? title : text.MissionLine(rule.MissionNameString, language), Body = message });
            }

            void AddAvailableGuideMail()
            {
                int guideNpc = GuideMailNpc(state.Guide);
                if (guideNpc <= 0 || mentorIndex < 0 || mentorIndex >= 5) return;
                // ReceiveRefreshEmailInfo resets both counters before the offer
                // pass (IL_00cd). Running missions only exclude their own offers.
                bool guideOffer = false, nanoOffer = false;
                foreach (var rule in rules.Tasks)
                {
                    // CheckToStartTaskCondition chooses either the Korean expansion
                    // or the normal level table (IL_017c). Both shards use CTRReqLvMin.
                    // A later task can carry the mission's only invitation (1627).
                    if (rule.IsTechnical || mentorIndex >= (rule.MentorEmailIds?.Length ?? 0) || rule.MentorEmailIds[mentorIndex] <= 0 ||
                        rule.RepeatFlag != 0 || rule.MinimumLevel > state.Level ||
                        // Primary IL_0221 is clt for m_iCTRReqLvMax as well.
                        rule.MaximumLevel > 0 && state.Level < rule.MaximumLevel ||
                        rule.MapNumber != 0 && rule.MapNumber != state.MapNumber ||
                        rule.RequiredGuide != 0 && rule.RequiredGuide != state.Guide ||
                        state.CompletedMissions.Contains(rule.MissionId) || active.Any(running => running.MissionId == rule.MissionId) ||
                        rule.RequiredMissions.Any(id => id > 0 && !state.CompletedMissions.Contains(id)) ||
                        rule.RequiredNanos.Any(id => id > 0 && !state.Nanos.Any(nano => nano.Id == id)) ||
                        rule.StartTrigger > 0 && !active.Any(running => running.TaskId == rule.StartTrigger)) continue;
                    if (Enumerable.Range(0, rule.StartItemIds?.Length ?? 0).Any(i => rule.StartItemIds[i] > 0 &&
                        state.QuestInventory.Where(item => item.ItemId == rule.StartItemIds[i]).Sum(item => item.Quantity) < rule.StartItemCounts[i])) continue;
                    if (rule.MissionType == 1 && guideOffer || rule.MissionType == 2 && nanoOffer) continue;
                    int body = rule.MentorEmailIds[mentorIndex];
                    int previousCount = result.Count;
                    Add(rule, guideNpc, body, offer: true);
                    if (previousCount == result.Count) continue;
                    if (rule.MissionType == 1) guideOffer = true;
                    if (rule.MissionType == 2) nanoOffer = true;
                }
            }
        }

        // Panel_EmailList::.ctor0x06000a84 loads FieldRVA0x04002116:
        // [707,728,731,732,1171]. Guide identity and NPC identity remain separate.
        internal static int GuideMailNpc(int guide) => guide switch { 1 => 707, 2 => 728, 3 => 731, 4 => 732, 5 => 1171, _ => 0 };
    }
}
