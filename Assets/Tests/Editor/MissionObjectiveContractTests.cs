using System.Linq;
using FFOne.Content;
using FFOne.Gameplay;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class MissionObjectiveContractTests
    {
        [Test]
        public void BurgerFrenzyCanBeTargetedForBothConversationsButNotDuringTheFight()
        {
            var rules = WorldMissionCatalog.Load();
            Assert.True(WorldNpcCatalog.Load().Find(3492).HiddenMarker);
            Assert.True(MissionRules.CanInteractWithMarker(rules.Find(5257), 3492));
            Assert.False(MissionRules.CanInteractWithMarker(rules.Find(5257), 3491));
            Assert.False(MissionRules.CanInteractWithMarker(rules.Find(5258), 3492));
            Assert.True(MissionRules.CanInteractWithMarker(rules.Find(5259), 3492));
        }

        static GameplayUiSession TrackedJournal(int worldTask, int guideTask = 0, int otherWorldTask = 0)
        {
            var entry = GameplayUiValidationData.Entry();
            var load = entry.RawLoadData;
            Protocol0104.Write32(load, 2032, 0);
            Protocol0104.Write32(load, 2032 + 52, guideTask);
            Protocol0104.Write32(load, 2032 + 2 * 52, worldTask);
            Protocol0104.Write32(load, 2032 + 3 * 52, otherWorldTask);
            Protocol0104.Write32(load, 2500, WorldMissionCatalog.Load().Find(worldTask).MissionId);
            var session = new GameplayUiSession(_ => new GameplayLevelLimits(1000, 10000));
            session.SetWorld(entry);
            return session;
        }

        static void Apply(GameplayUiSession session, uint type, params int[] words) =>
            Assert.True(session.ApplyFrame(new ProtocolFrame(type, ProtocolTravel.Words(words))));

        [TestCase(1, 1, true, true)]
        [TestCase(2, 1, true, true)]
        [TestCase(3, 4, true, true)]
        [TestCase(4, 12, false, true)]
        [TestCase(5, 4, true, true)]
        [TestCase(6, 4, false, false)]
        [TestCase(7, null, false, false)]
        public void MissionTypesKeepIndependentMarkerAndCapacityPolicies(int type, int? limit, bool map, bool icon)
        {
            var rule = new WorldMissionDefinition { MissionType = type };
            Assert.AreEqual(limit, WorldMissionDefinition.Capacity(type));
            Assert.AreEqual(map, rule.HasMapMarker);
            Assert.AreEqual(icon, rule.HasNpcIcon);
        }

        [Test]
        public void MissionPagesRestoreProgressWithoutReplayingStartsAndRejectMalformedOrDuplicateRows()
        {
            var session = TrackedJournal(586);
            int edges = 0;
            session.MissionEdge += (_, _) => edges++;
            const uint page = 0x31000148;
            Apply(session, page, 9, 1, 587, 255, 0, 0, 3, 0, 0, 85, 0, 0, 9, 0, 0);
            var row = session.Snapshot.RunningQuests[9];
            Assert.AreEqual(587, row.TaskId);
            Assert.AreEqual(3, row.RemainingKillCounts[0]);
            Assert.AreEqual(85, row.NeededItemIds[0]);
            Assert.AreEqual(9, row.NeededItemCounts[0]);
            Assert.AreEqual(0, edges);
            var previous = session.Snapshot;
            Assert.Throws<ProtocolException>(() => Apply(session, page, 9, 1));
            Assert.Throws<ProtocolException>(() => Apply(session, page, 10, 1, 587));
            Assert.Throws<ProtocolException>(() => Apply(session, page, 10, 1, 587, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
            Assert.AreSame(previous, session.Snapshot);
        }

        [Test]
        public void WorldEntryValidatesAllMissionPagesBeforePublishingOrResumingBranches()
        {
            var entry = GameplayUiValidationData.Entry();
            Protocol0104.Write32(entry.RawLoadData, 2032, 0);
            for (int slot = 6; slot < 9; slot++)
                Protocol0104.Write32(entry.RawLoadData, 2032 + slot * 52, 100 + slot);
            Protocol0104.Write32(entry.RawLoadData, 2500, 173);
            ProtocolFrame Page(int offset, int count)
            {
                var bytes = new byte[8 + 52 * count];
                Protocol0104.Write32(bytes, 0, offset);
                Protocol0104.Write32(bytes, 4, count);
                for (int i = 0; i < count; i++)
                    Protocol0104.Write32(bytes, 8 + 52 * i, 100 + offset + i);
                return new ProtocolFrame(0x31000148, bytes);
            }
            var session = TrackedJournal(586);
            session.MissionDefinition = task => new WorldMissionDefinition {
                TaskId = task, MissionId = task, MissionType = task == 173 ?
                    WorldMissionDefinition.WorldEvent : WorldMissionDefinition.Technical
            };
            var previous = session.Snapshot;
            int firstCount = 0, followUp = 0;
            session.Changed += snapshot => firstCount = firstCount == 0 ? snapshot.RunningQuests.Count : firstCount;
            session.FollowUpTask += (task, _) => followUp = task;

            entry.BootstrapPackets = new[] { Page(9, 64), Page(74, 1) };
            Assert.Throws<ProtocolException>(() => session.SetWorld(entry));
            Assert.AreSame(previous, session.Snapshot);
            Assert.AreEqual(0, firstCount);

            entry.BootstrapPackets = new[] {
                Page(9, 64), Page(73, 2),
                new ProtocolFrame(0x3100013f, ProtocolTravel.Words(174, 1, 200, 175)),
                new ProtocolFrame(0x3100001e, ProtocolTravel.Words(174))
            };
            session.SetWorld(entry);
            Assert.AreEqual(75, firstCount);
            Assert.AreEqual(175, followUp);
            Assert.AreEqual(173, session.Snapshot.CurrentMissionId);
            Assert.False(session.Snapshot.RunningQuests.Any(q => q.TaskId == 174));
            Apply(session, 0x3100002d, 173);
            Assert.AreEqual(0, session.Snapshot.CurrentMissionId, "Technical stages cannot become primary.");
        }

        [Test]
        public void ActiveSelfCompletingTechnicalStageUsesTheGiverWithoutPromptingForAReward()
        {
            var task = new WorldMissionDefinition {
                TaskId = 20, Type = 7, MissionType = WorldMissionDefinition.Technical,
                GiverNpc = 80, RewardId = 1, KillCounts = new[] { 1, 0, 0 }, ItemCounts = new int[3]
            };
            var quest = new GameplayQuestState(9, task.TaskId, new int[3], new int[3], new int[3], new int[3]);
            Assert.True(MissionRules.CanInteractWithMarker(task, 80));
            Assert.False(MissionRules.CanInteractWithMarker(task, 81));
            Assert.IsNull(MissionRules.Automatic(task, quest, System.Array.Empty<GameplayItemState>(),
                default, System.Array.Empty<WorldEntity>(), _ => 0));
            task.Type = 3;
            var automatic = MissionRules.Automatic(task, quest, System.Array.Empty<GameplayItemState>(),
                default, System.Array.Empty<WorldEntity>(), _ => 0);
            Assert.NotNull(automatic);
            Assert.False(automatic.RequiresRewardConfirmation);
        }

        [Test]
        public void LiveGrantsCanExceedTheEntryPrefixAndAnAcceptedRestartClearsCompletion()
        {
            var session = TrackedJournal(586);
            session.MissionDefinition = task => new WorldMissionDefinition {
                TaskId = task, MissionId = task, MissionType = WorldMissionDefinition.Technical,
                KillTypes = new int[3], KillCounts = new int[3], ItemIds = new int[3], ItemCounts = new int[3]
            };
            Apply(session, 0x310000de, 12);
            Assert.Contains(12, session.Snapshot.CompletedMissions.ToArray());
            for (int i = 1; i <= 25; i++) Apply(session, 0x3100001c, i, 0);
            Assert.AreEqual(26, session.Snapshot.RunningQuests.Select(q => q.Slot).Distinct().Count());
            Assert.False(session.Snapshot.CompletedMissions.Contains(12));
            Apply(session, 0x3100002d, 15);
            Assert.False(session.Snapshot.RunningQuests.Any(q => q.TaskId == 15));
        }

        [Test]
        public void QuestCounterDeletionLeavesTheInventorySlotIntact()
        {
            var session = new GameplayUiSession(_ => new GameplayLevelLimits(1000, 10000));
            var entry = GameplayUiValidationData.Entry();
            Protocol0104.Write16(entry.RawLoadData, 844, 8);
            Protocol0104.Write16(entry.RawLoadData, 846, 17);
            Protocol0104.Write32(entry.RawLoadData, 848, 1);
            session.SetWorld(entry);
            var previous = session.Snapshot.Inventory;
            Assert.AreEqual(17, session.Snapshot.QuestInventory[0].ItemId);
            session.ApplyFrame(new ProtocolFrame(ProtocolInventory.DeleteSuccess, ProtocolTravel.Words(2, 0)));
            Assert.True(session.Snapshot.QuestInventory[0].IsEmpty);
            Assert.AreSame(previous, session.Snapshot.Inventory);
            Assert.Throws<ProtocolException>(() => session.ApplyFrame(
                new ProtocolFrame(ProtocolInventory.DeleteSuccess, ProtocolTravel.Words(2, 50))));
            Assert.Throws<ProtocolException>(() => session.ApplyFrame(
                new ProtocolFrame(ProtocolInventory.DeleteSuccess, ProtocolTravel.Words(1, 0))));
        }

        [Test]
        public void CompletedWorldMissionTracksAnotherWorldQuestThenGuideAndNextGrant()
        {
            var session = TrackedJournal(586, 621, 587);
            var root = new VisualElement();
            using var ui = new GameplayUiController(root, session, "ru", null, null);
            var panel = root.Q(className: "ff-current-objective");
            void Check(int mission)
            {
                Assert.AreEqual(mission, session.Snapshot.CurrentMissionId);
                ui.PresentMap(0);
                Assert.AreEqual(mission == 0 ? DisplayStyle.None : DisplayStyle.Flex, panel.style.display.value);
            }

            Check(517);
            Apply(session, 0x3100001e, 586);
            Check(518);
            foreach (var (task, next) in new[] { (621, 623), (587, 588), (623, 625), (588, 589) })
            {
                Apply(session, 0x3100001e, task);
                Assert.AreEqual(518, session.Snapshot.CurrentMissionId);
                Apply(session, 0x3100001c, next, 0);
                Check(518);
            }
            Apply(session, 0x3100001e, 589);
            Check(523);
            Apply(session, 0x3100001e, 625);
            Check(0);
            Apply(session, 0x3100001c, 590, 0);
            Check(519);
        }

        [Test]
        public void AutomaticTrackerChangesAreSentOnceWithoutEchoingServerSelection()
        {
            var session = TrackedJournal(586, 621, 587);
            var sent = new System.Collections.Generic.List<int>();
            using (var ui = new GameplayUiController(new VisualElement(), session, "ru", null, null))
            {
                ui.ConfigureMissions(null, null, null, id =>
                {
                    sent.Add(id);
                    return System.Threading.Tasks.Task.CompletedTask;
                });
                ui.SetInteractionSuspended(true);
                Apply(session, 0x3100001e, 586);
                ui.SetInteractionSuspended(false);
                Apply(session, 0x310000ef, 518);
                Apply(session, 0x3100001e, 587);
                Apply(session, 0x3100001c, 588, 0);
                CollectionAssert.AreEqual(new[] { 518 }, sent);
            }
            Apply(session, 0x3100001e, 588);
            Apply(session, 0x3100001c, 589, 0);
            Apply(session, 0x3100001e, 589);
            Assert.AreEqual(523, session.Snapshot.CurrentMissionId);
            CollectionAssert.AreEqual(new[] { 518 }, sent);
        }

        [Test]
        public void MissionCycleSkipsTechnicalTasksAndFollowsPendingSelection()
        {
            var entry = GameplayUiValidationData.Entry();
            var kinds = new[] { WorldMissionDefinition.Guide, WorldMissionDefinition.Secret,
                WorldMissionDefinition.Technical, WorldMissionDefinition.Nano };
            for (int i = 0; i < kinds.Length; i++)
                Protocol0104.Write32(entry.RawLoadData, 2032 + i * 52, i + 1);
            Protocol0104.Write32(entry.RawLoadData, 2500, 0);
            var session = new GameplayUiSession(_ => new GameplayLevelLimits(1000, 10000));
            session.MissionDefinition = task => new WorldMissionDefinition {
                TaskId = task, MissionId = 100 + task, MissionType = kinds[task - 1]
            };
            session.SetWorld(entry);

            Assert.AreEqual(104, session.NextJournalMission(), "The Nano row comes first when nothing is tracked.");
            session.SelectMissionAsync(104, _ => System.Threading.Tasks.Task.CompletedTask, false).GetAwaiter().GetResult();
            Assert.AreEqual(0, session.Snapshot.CurrentMissionId);
            Assert.AreEqual(101, session.NextJournalMission());
            Apply(session, 0x310000ef, 0);
            Assert.AreEqual(104, session.NextJournalMission(), "A rejected selection must not advance the cycle.");
            Apply(session, 0x310000ef, 101);
            Assert.AreEqual(102, session.NextJournalMission());
            Apply(session, 0x310000ef, 102);
            Assert.AreEqual(104, session.NextJournalMission(), "Wrap past technical tasks.");
            Apply(session, 0x3100002d, 4);
            Apply(session, 0x3100002d, 1);
            Assert.AreEqual(0, session.NextJournalMission(), "The only selectable mission is already tracked.");
            Apply(session, 0x3100002d, 2);
            Assert.AreEqual(0, session.NextJournalMission(), "Only a technical mission remains.");
        }

        [Test]
        public void PendingManualChoiceWinsOverAutomaticFallbackAndStaleAcknowledgments()
        {
            var session = TrackedJournal(586, 621, 587);
            var sent = new System.Collections.Generic.List<int>();
            System.Threading.Tasks.Task Send(int id)
            {
                sent.Add(id);
                return System.Threading.Tasks.Task.CompletedTask;
            }
            using var ui = new GameplayUiController(new VisualElement(), session, "ru", null, null);
            ui.ConfigureMissions(null, null, null, Send);
            session.SelectMissionAsync(523, Send, false).GetAwaiter().GetResult();
            Apply(session, 0x3100001e, 586);
            CollectionAssert.AreEqual(new[] { 523 }, sent);
            Apply(session, 0x310000ef, 523);
            Assert.AreEqual(523, session.Snapshot.CurrentMissionId);
            session.SelectMissionAsync(518, Send, false).GetAwaiter().GetResult();
            Apply(session, 0x310000ef, 0);
            Apply(session, 0x310000ef, 517);
            Assert.AreEqual(523, session.Snapshot.CurrentMissionId);
        }

        [Test]
        public void RemovingAnotherWorldQuestRebindsTheCurrentServerSlot()
        {
            var session = TrackedJournal(586, 621, 587);
            var sent = new System.Collections.Generic.List<int>();
            session.AutomaticMissionSelection += sent.Add;
            Apply(session, 0x310000ef, 518);
            Apply(session, 0x3100001e, 586);
            Assert.AreEqual(518, session.Snapshot.CurrentMissionId);
            CollectionAssert.AreEqual(new[] { 518 }, sent);
        }

        [Test]
        public void ExplicitTrackerSelectionSurvivesOtherHandInsAndGrants()
        {
            var session = TrackedJournal(586, 621, 587);
            Apply(session, 0x310000ef, 523);
            Apply(session, 0x3100001e, 586);
            Apply(session, 0x3100001c, 590, 0);
            Assert.AreEqual(523, session.Snapshot.CurrentMissionId);
        }

        [Test]
        public void FirstVisibleGrantAfterAnEmptyJournalRestoresTracking()
        {
            var session = TrackedJournal(586);
            Apply(session, 0x3100001e, 586);
            Apply(session, 0x310000ef, 0);
            var sent = new System.Collections.Generic.List<int>();
            session.AutomaticMissionSelection += sent.Add;
            Apply(session, 0x3100001c, 587, 0);
            Assert.AreEqual(518, session.Snapshot.CurrentMissionId);
            CollectionAssert.AreEqual(new[] { 518 }, sent);
        }

        [Test]
        public void FailureBranchKeepsTrackingUntilMissionIsAbandoned()
        {
            var session = TrackedJournal(584, 621);
            Apply(session, 0x3100001f, 584, 1);
            Assert.AreEqual(517, session.Snapshot.CurrentMissionId);
            Apply(session, 0x3100001c, 585, 0);
            Assert.AreEqual(517, session.Snapshot.CurrentMissionId);
            Apply(session, 0x3100002d, 585);
            Assert.AreEqual(523, session.Snapshot.CurrentMissionId);
            Assert.False(session.Snapshot.CompletedMissions.Contains(517));
        }

        [TestCase(601, 360, "ru", "Оставшееся время")]
        [TestCase(542, 240, "en", "Remaining time")]
        [TestCase(584, 300, "en", "Remaining time")]
        public void TrackedObjectiveRefreshesOnlyTheSelectedServerCountdown(int task, int grant, string language, string label)
        {
            var entry = GameplayUiValidationData.Entry();
            Protocol0104.Write32(entry.RawLoadData, 2032, 0);
            Protocol0104.Write32(entry.RawLoadData, 2500, 0);
            var session = new GameplayUiSession(_ => new GameplayLevelLimits(1000, 10000));
            session.SetWorld(entry);
            var rules = WorldMissionCatalog.Load();
            int mission = rules.Find(task).MissionId;
            Assert.AreEqual(grant, rules.Find(task).GrantTimer);
            Assert.True(session.ApplyFrame(new ProtocolFrame(0x3100001c, ProtocolTravel.Words(task, grant))));
            var root = new VisualElement();
            using var ui = new GameplayUiController(root, session, language, null, null);
            int seconds = grant - 3;
            ui.MissionTimeRemaining = id => id == task ? seconds : (int?)null;
            var panel = root.Q(className: "ff-current-objective");
            var body = panel.Q<Label>(className: "ff-objective-body");
            ui.PresentMap(0);
            Assert.AreEqual(mission, session.Snapshot.CurrentMissionId);
            Assert.AreEqual(DisplayStyle.Flex, panel.style.display.value);
            StringAssert.Contains($"\n{label}: {seconds}", body.text);
            Assert.True(session.ApplyFrame(new ProtocolFrame(0x310000ef, ProtocolTravel.Words(0))));
            ui.PresentMap(0);
            Assert.AreEqual(DisplayStyle.None, panel.style.display.value);
            Assert.True(session.ApplyFrame(new ProtocolFrame(0x310000ef, ProtocolTravel.Words(mission))));
            Assert.AreEqual(DisplayStyle.Flex, panel.style.display.value);
            StringAssert.Contains($"\n{label}: {seconds}", body.text);
            seconds--;
            ui.PresentMap(0);
            StringAssert.Contains($"\n{label}: {seconds}", body.text);
            seconds = 0;
            ui.PresentMap(0);
            StringAssert.Contains($"\n{label}: 0", body.text);
            Assert.True(session.Snapshot.RunningQuests.Any(q => q.TaskId == task));

            // The entry snapshot restores the tracker but contains no remaining-time field.
            Protocol0104.Write32(entry.RawLoadData, 2032, task);
            Protocol0104.Write32(entry.RawLoadData, 2500, mission);
            session.SetWorld(entry);
            Assert.AreEqual(DisplayStyle.Flex, panel.style.display.value);
            StringAssert.Contains(GameplayUiCatalog.Load().Mission(task, language).Objective, body.text);
            StringAssert.DoesNotContain(label, body.text);
        }

        [Test]
        public void EmptyEnemySlotDoesNotBlockOhBrotherRewardOrNextOffer()
        {
            var entry = GameplayUiValidationData.Entry();
            entry.Level = 4;
            var session = new GameplayUiSession(_ => new GameplayLevelLimits(1000, 10000));
            session.SetWorld(entry);
            var rules = WorldMissionCatalog.Load();
            var rule = rules.Find(5260);
            Assert.AreEqual(921, rule.MissionId);
            Assert.AreEqual(116, rule.RewardId);
            Assert.AreEqual(2647, rule.EndNpc);
            Assert.True(session.ApplyFrame(new ProtocolFrame(0x3100001c, ProtocolTravel.Words(5260, 0))));
            var quest = session.Snapshot.RunningQuests.Single(q => q.TaskId == 5260);
            Assert.True(MissionRules.ObjectivesReady(quest, session.Snapshot.QuestInventory));
            Assert.False(MissionRules.CanHandInDirectly(rule, 2647, session.Snapshot));
            Assert.False(MissionRules.HasNpcMissions(1212, rules, session.Snapshot));
            Assert.True(session.ApplyFrame(new ProtocolFrame(0x3100001e, ProtocolTravel.Words(5260))));
            Assert.That(session.Snapshot.CompletedMissions, Does.Contain(921));
            Assert.True(MissionRules.HasNpcMissions(1212, rules, session.Snapshot));
        }

        [Test]
        public void GotoSuccessAllowsEduardoToJoinAtTriggerRange()
        {
            var session = GameplayUiValidationData.Session();
            var rules = WorldMissionCatalog.Load();
            Assert.True(session.ApplyFrame(new ProtocolFrame(0x3100001c, ProtocolTravel.Words(575, 0))));
            float range = 0;
            session.FollowUpTask += (task, completed) =>
            {
                Assert.AreEqual(576, task);
                Assert.AreSame(rules.Find(575), completed);
                range = MissionRules.FollowUpEscortRange(rules.Find(task), completed);
            };
            Assert.True(session.ApplyFrame(new ProtocolFrame(0x3100001e, ProtocolTravel.Words(575))));
            Assert.AreEqual(16f, range);
            var escort = rules.Find(576);
            Assert.AreEqual(1007, escort.EscortNpc);
            Assert.AreEqual(8f, MissionRules.FollowUpEscortRange(escort, null));
            Assert.AreEqual(8f, MissionRules.FollowUpEscortRange(escort, rules.Find(5233)));
            Assert.AreEqual(8f, MissionRules.FollowUpEscortRange(rules.Find(5237), rules.Find(5236)));
        }

        [TestCase("en")]
        [TestCase("ru")]
        public void JournalAndTrackerMatchReloggedCountsByNpcType(string language)
        {
            var entry = GameplayUiValidationData.Entry();
            const int offset = 2032;
            // The shard can enumerate Ice Titan before Frozen Fowl, opposite to the XDT.
            Protocol0104.Write32(entry.RawLoadData, offset, 5204);
            Protocol0104.Write32(entry.RawLoadData, offset + 4, 1158);
            Protocol0104.Write32(entry.RawLoadData, offset + 8, 150);
            Protocol0104.Write32(entry.RawLoadData, offset + 16, 1);
            Protocol0104.Write32(entry.RawLoadData, offset + 20, 147);
            var session = new GameplayUiSession(_ => new GameplayLevelLimits(1000, 10000));
            session.SetWorld(entry);
            var rule = WorldMissionCatalog.Load().Find(5204);
            var mission = GameplayUiCatalog.Load().Mission(5204, language);
            var quest = session.Snapshot.RunningQuests.Single(q => q.TaskId == 5204);
            string fowl = LocalizationCatalog.Lookup("content.npc.150.name", language);
            string titan = LocalizationCatalog.Lookup("content.npc.1158.name", language);
            string progress = $"\n{fowl}: 3/150\n{titan}: 0/1";
            Assert.AreEqual(progress, GameplayMissionProgression.KillProgressText(rule, quest, language));
            StringAssert.Contains(progress, GameplayMissionProgression.TrackerText(mission, language, quest));

            Assert.True(session.ApplyFrame(new ProtocolFrame(0x31000034, ProtocolTravel.Words(1158))));
            var updated = session.Snapshot.RunningQuests.Single(q => q.TaskId == 5204);
            Assert.AreEqual($"\n{fowl}: 3/150\n{titan}: 1/1", GameplayMissionProgression.KillProgressText(rule, updated, language));
            Assert.AreEqual(1158, updated.KillNpcIds[0]);
            Assert.AreEqual(147, updated.RemainingKillCounts[1]);
        }
    }
}
