using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FFOne.Content;

namespace FFOne.World
{
    public enum GameplayMissionEdge { Start, Success, Failure, Complete }
    public sealed class WorldMissionDialogue
    {
        public int MessageNpc, MessageType, MessageString, BubbleNpc, BubbleString;
    }
    public sealed class WorldMissionDefinition
    {
        public int TaskId, MissionId, Type, MissionType, Difficulty, GiverNpc, EndNpc, NextTask, FailureTask, EscortNpc, MinimumLevel, MapNumber, RequiredGuide;
        public int RewardId, GrantTimer, CompletionTimer, WaypointNpc, JournalNpc, JournalRow, MissionNameString, GrantedNanoId;
        public int MaximumLevel, StartLevel, StartTrigger, RepeatFlag;
        internal int HandInLetterTask, DeliveredEscort;
        public WorldMissionDialogue StartDialogue, SuccessDialogue, FailureDialogue;
        public bool IsFinal, IsFirst;

        // m_iHMissionType is shared with RustyFusion. Keep the three original XDT values.
        public const int Guide = 1, Nano = 2, World = 3, WorldEvent = 4, Temporary = 5, Secret = 6, Technical = 7;
        public bool IsTechnical => MissionType == Technical;
        // A waypoint can remain on the same invisible marker through a fight or delivery.
        internal int TalkNpc => Type == 1 ? EndNpc : 0;
        public bool HasMapMarker => MissionType is not (WorldEvent or Secret or Technical);
        public bool HasNpcIcon => MissionType is not (Secret or Technical);
        public static int? Capacity(int type) => type switch
        {
            Guide or Nano => 1,
            WorldEvent => 12,
            Technical => null,
            _ => 4
        };

        public int[] BarkerTextIds, KillTypes, KillCounts, ItemIds, ItemCounts, RequiredMissions, RequiredNanos, MentorEmailIds, StartItemIds, StartItemCounts;
    }
    public sealed class WorldMissionCatalog
    {
        readonly Dictionary<int, WorldMissionDefinition> tasks = new();
        readonly Dictionary<int, List<WorldMissionDefinition>> offers = new();

        internal IEnumerable<WorldMissionDefinition> OffersForNpc(int npc) =>
            offers.TryGetValue(npc, out var rows) ? rows : System.Array.Empty<WorldMissionDefinition>();
        static WorldMissionCatalog cached;
        public static WorldMissionCatalog Load() => cached ??= ContentAssets.Read<NativeDataDocument, WorldMissionCatalog>(NativeData.Resource("data/tables/xdt"), Read);
        public WorldMissionDefinition Find(int task) => tasks.TryGetValue(task, out var definition) ? definition : null;
        public IEnumerable<WorldMissionDefinition> Tasks => tasks.Values;
        public static WorldMissionCatalog Read(NativeDataDocument d) => ReadRows(new NativeDataDocument.RowReader(d));

        static WorldMissionCatalog ReadRows(NativeDataDocument.RowReader d)
        {
            var result = new WorldMissionCatalog(); var final = new Dictionary<int, WorldMissionDefinition>();
            var first = new Dictionary<int, WorldMissionDefinition>();
            int table = Child(d, Child(d, 0, "m_pMissionTable"), "m_pMissionData");
            if (table < 0) return result;
            foreach (int row in d.Children(table))
            {
                int id = Number(d, row, "m_iHTaskID"); if (id <= 0) continue;
                var value = new WorldMissionDefinition { TaskId = id, JournalNpc = Number(d, row, "m_iHJournalNPCID"), MissionId = Number(d, row, "m_iHMissionID"),
                    Difficulty = Number(d, row, "m_iHDifficultyType"),
                    Type = Number(d, row, "m_iHTaskType"), MissionType = Number(d, row, "m_iHMissionType"), GiverNpc = Number(d, row, "m_iHNPCID"), EndNpc = Number(d, row, "m_iHTerminatorNPCID"),
                    NextTask = Number(d, row, "m_iSUOutgoingTask"), FailureTask = Number(d, row, "m_iFOutgoingTask"),
                    EscortNpc = Number(d, row, "m_iCSUDEFNPCID"), MinimumLevel = Number(d, row, "m_iCTRReqLvMin"),
                    RewardId = Number(d, row, "m_iSUReward"), GrantTimer = Number(d, row, "m_iSTGrantTimer"),
                    CompletionTimer = Number(d, row, "m_iCSUCheckTimer"), WaypointNpc = Number(d, row, "m_iSTGrantWayPoint"),
                    JournalRow = Number(d, row, "m_iSTJournalIDAdd"), MissionNameString = Number(d, row, "m_iHMissionName"),
                    GrantedNanoId = Number(d, row, "m_iSTNanoID"),
                    MentorEmailIds = Array(d, row, "m_iMentorEmailID", 5), StartDialogue = Dialogue(d, row, "m_iSTMessageSendNPC", "m_iSTMessageType",
                        "m_iSTMessageTextID", "m_iSTDialogBubbleNPCID", "m_iSTDialogBubble"),
                    MaximumLevel = Number(d, row, "m_iCTRReqLvMax"), StartLevel = Number(d, row, "m_iKorStReqLvlMin"),
                    StartTrigger = Number(d, row, "m_iCSTTrigger"), RepeatFlag = Number(d, row, "m_iRepeatflag"),
                    StartItemIds = Array(d, row, "m_iCSTItemID", 3), StartItemCounts = Array(d, row, "m_iCSTItemNumNeeded", 3),
                    SuccessDialogue = Dialogue(d, row, "m_iSUMessageSendNPC", "m_iSUMessageType",
                        "m_iSUMessagetextID", "m_iSUDialogBubbleNPCID", "m_iSUDialogBubble"), FailureDialogue = Dialogue(d, row, "m_iFMessageSendNPC", "m_iFMessageType",
                        "m_iFMessageTextID", "m_iFDialogBubbleNPCID", "m_iFDialogBubble"),
                    MapNumber = Number(d, row, "m_iRequireInstanceID"), RequiredGuide = Number(d, row, "m_iCSTReqGuide"),
                    BarkerTextIds = Array(d, row, "m_iHBarkerTextID", 4), KillTypes = Array(d, row, "m_iCSUEnemyID", 3), KillCounts = Array(d, row, "m_iCSUNumToKill", 3),
                    ItemIds = Array(d, row, "m_iCSUItemID", 3), ItemCounts = Array(d, row, "m_iCSUItemNumNeeded", 3),
                    RequiredMissions = Array(d, row, "m_iCSTReqMission", 2), RequiredNanos = Array(d, row, "m_iCSTRReqNano", 5) };
                // Vacant XDT slots can retain an item count (2705) or kill count (5260).
                for (int i = 0; i < value.ItemIds.Length; i++)
                {
                    if (value.ItemIds[i] <= 0) value.ItemCounts[i] = 0;
                    if (value.KillTypes[i] <= 0) value.KillCounts[i] = 0;
                }
                // Guide missions can serialize a retry stage before the actual giver.
                if (!first.TryGetValue(value.MissionId, out var start) ||
                    start.MissionType == 1 && start.GiverNpc == 0 && value.GiverNpc > 0)
                    first[value.MissionId] = value;
                result.tasks.Add(id, value); final[value.MissionId] = value;
            }
            foreach (var value in first.Values)
            {
                value.IsFirst = true;
                if (value.GiverNpc <= 0) continue;
                if (!result.offers.TryGetValue(value.GiverNpc, out var rows))
                    result.offers.Add(value.GiverNpc, rows = new List<WorldMissionDefinition>());
                rows.Add(value);
            }
            // After reconnect the server only reports the current task. Recover a hand-in
            // letter only when every possible path into this stage actually sent it.
            foreach (var previous in result.Tasks)
            {
                bool letter = previous.SuccessDialogue.MessageType is 4 or 6;
                bool delivery = previous.EscortNpc > 0 && previous.EndNpc > 0;
                if ((!letter && !delivery) || previous.NextTask <= 0) continue;
                var next = result.Find(previous.NextTask);
                if (next == null || next.MissionId != previous.MissionId || next.IsFirst) continue;
                if (!result.Tasks.Any(other => other.FailureTask == next.TaskId ||
                    other != previous && other.NextTask == next.TaskId))
                {
                    if (letter) next.HandInLetterTask = previous.TaskId;
                    if (delivery) next.DeliveredEscort = previous.EscortNpc;
                }
            }
            // Retrobution IsFinalTask follows serialized row order, not numeric task ordering.
            foreach (var value in final.Values) value.IsFinal = true;
            return result;
        }
        static WorldMissionDialogue Dialogue(NativeDataDocument.RowReader d, int row, string sender, string type,
            string message, string bubbleNpc, string bubble)
            => new() { MessageNpc = Number(d, row, sender), MessageType = Number(d, row, type),
                MessageString = Number(d, row, message), BubbleNpc = Number(d, row, bubbleNpc), BubbleString = Number(d, row, bubble) };
        static int Child(NativeDataDocument.RowReader d, int p, string key) => d.Child(p, key);
        static int Number(NativeDataDocument.RowReader d, int p, string key)
        { int i = Child(d, p, key); return i >= 0 && int.TryParse(d.Nodes[i].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0; }
        internal static int[] Array(NativeDataDocument.RowReader d, int p, string key, int count)
        {
            var values = new int[count]; int node = Child(d, p, key), at = 0;
            if (node >= 0) for (int i = node + 1; i <= d.Nodes[node].End; i = d.Nodes[i].End + 1)
            { if (at >= count || !int.TryParse(d.Nodes[i].Value, out values[at++])) throw new InvalidOperationException("Invalid mission objective array: " + key); }
            return values;
        }
    }
}
