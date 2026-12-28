using System;
using System.Linq;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class MissionFailureContractTests
    {
        static ProtocolFrame Frame(uint type, int task, int value = 0)
        {
            var p = new byte[type == 0x3100001e ? 4 : 8]; Protocol0104.Write32(p, 0, task);
            if (p.Length == 8) Protocol0104.Write32(p, 4, value);
            return new ProtocolFrame(type, p);
        }
        static GameplayUiSession Session()
        {
            var p = new byte[2700]; Protocol0104.Write32(p, 0, 51); Protocol0104.Write64(p, 8, 123);
            Protocol0104.Write16(p, 1676, -1);
            var s = new GameplayUiSession(_ => new GameplayLevelLimits(200, 1000));
            s.MissionDefinition = task => new WorldMissionDefinition { TaskId = task, MissionId = 842, MapNumber = task == 5226 ? 145 : 146,
                FailureTask = task == 5226 ? 5227 : 0, NextTask = task == 5226 ? 5227 : 5228,
                KillTypes = new int[3], KillCounts = new int[3], ItemIds = new int[3], ItemCounts = new int[3] };
            s.SetWorld(Protocol0104.DecodeWorldEntry(p, 123)); s.ApplyFrame(Frame(0x3100001c, 5226)); return s;
        }
        [TestCase(657, 967, true)]
        [TestCase(658, 968, true)]
        [TestCase(660, 967, false)]
        [TestCase(5261, 2572, true)]
        [TestCase(5215, 3076, false)]
        [TestCase(44, 713, false)]
        public void ServiceNpcOffersRunningTasksButOnlyReadyRewardlessRowsSubmitImmediately(int task, int npc, bool direct)
        {
            var session = GameplayUiValidationData.Session();
            var catalog = WorldMissionCatalog.Load();
            var rule = catalog.Find(task);
            Assert.False(GameplayUiController.CanHandInDirectly(rule, npc, session.Snapshot));
            session.ApplyFrame(Frame(0x3100001c, task));
            Assert.True(GameplayUiController.HasNpcMissions(npc, catalog, session.Snapshot));
            Assert.AreEqual(direct, GameplayUiController.CanHandInDirectly(rule, npc, session.Snapshot));
            Assert.False(GameplayUiController.CanHandInDirectly(rule, npc + 1, session.Snapshot));
        }

        [Test]
        public void ManualAndProximityCompletionWaitForTheSameDecision()
        {
            var session = Session();
            Assert.True(session.BeginMissionEnd(5226, false));
            Assert.False(session.BeginAutomaticMissionEnd(5226));
            Assert.False(session.BeginMissionEnd(5226, false));
            session.ApplyFrame(Frame(0x3100001f, 5226, 13));
            Assert.True(session.BeginAutomaticMissionEnd(5226));
            Assert.False(session.BeginMissionEnd(5226, false));
            session.CancelMissionEnd(5226);
            Assert.True(session.BeginMissionEnd(5226, false));
            session.ApplyFrame(Frame(0x3100001e, 5226));
            Assert.False(session.BeginMissionEnd(5226, false));
        }

        [TestCase(1)] [TestCase(11)] [TestCase(12)]
        public void TerminalFailureFollowsAuthoredFailureWithoutCompletingMissionAndDeduplicatesTick(int reason)
        {
            var s = Session(); int followup = 0, calls = 0; s.FollowUpTask += (id, completed) => { Assert.IsNull(completed); followup = id; calls++; };
            s.ApplyFrame(Frame(0x3100001f, 5226, reason)); s.ApplyFrame(Frame(0x3100001f, 5226, reason));
            Assert.AreEqual(5227, followup); Assert.AreEqual(1, calls);
            Assert.False(s.Snapshot.RunningQuests.Any(q => q.TaskId == 5226));
            Assert.False(s.Snapshot.RunningQuests.Any(q => q.TaskId == 5227));
            Assert.False(s.Snapshot.CompletedMissions.Contains(842));
            s.ApplyFrame(Frame(0x3100001c, 5227)); Assert.AreEqual(5227, s.Snapshot.RunningQuests.Single(q => q.TaskId > 0).TaskId);
        }
        [TestCase(11, 5233)]
        [TestCase(12, 5222)]
        public void EscortRetryReturnsToThePickupOnlyForEscortLoss(int reason, int expected)
        {
            var session = Session();
            session.MissionDefinition = WorldMissionCatalog.Load().Find;
            session.ApplyFrame(Frame(0x3100001c, 5229));
            int calls = 0;
            session.FollowUpTask += (id, completed) =>
            {
                Assert.IsNull(completed);
                Assert.AreEqual(expected, id);
                calls++;
            };
            var branch = new byte[16];
            Protocol0104.Write32(branch, 0, 5229);
            Protocol0104.Write32(branch, 8, 3338);
            Protocol0104.Write32(branch, 12, 5233);
            session.ApplyFrame(new ProtocolFrame(0x3100013f, branch));
            session.ApplyFrame(Frame(0x3100001f, 5229, reason));
            session.ApplyFrame(Frame(0x3100001f, 5229, reason));
            Assert.AreEqual(1, calls);
            Assert.False(session.Snapshot.CompletedMissions.Contains(842));
            session.ApplyFrame(Frame(0x3100001c, expected));
            Assert.AreEqual(expected, session.Snapshot.RunningQuests.Single(q => q.TaskId > 0).TaskId);
        }

        [TestCase(0)] [TestCase(13)]
        public void RejectedHandInPreservesRunningTaskWithoutFollowingFailureEdge(int reason)
        {
            var s = Session(); var before = s.Snapshot; int calls = 0; string message = null;
            s.FollowUpTask += (_, _) => calls++; s.ServerError += error => message = error;
            s.ApplyFrame(Frame(0x3100001f, 5226, reason));
            Assert.AreSame(before, s.Snapshot); Assert.AreEqual(0, calls); Assert.IsNotNull(message);
        }

        [TestCase("ru", "место для награды")]
        [TestCase("en", "space for the reward")]
        public void FullInventoryExplainsHowToRetryWithoutLosingTheTask(string language, string expected)
        {
            var session = Session();
            var root = new VisualElement();
            using var ui = new GameplayUiController(root, session, language, null, null);
            ui.Windows.Open(GameplayWindow.Journal);
            session.ApplyFrame(Frame(0x3100001f, 5226, 13));
            StringAssert.Contains(expected, root.Q<Label>(className: "gameplay-prompt-body").text);
            Assert.True(session.BeginMissionEnd(5226, false));
        }
        [Test] public void PublishedMissionCatalogKeepsTheOriginalCrossMapAndEscortContracts()
        {
            var catalog = WorldMissionCatalog.Load();
            foreach (var edge in new[] { (5226, 5227, 145), (5228, 5233, 146), (5230, 5231, 147), (5231, 5222, 148) })
            { Assert.AreEqual(edge.Item2, catalog.Find(edge.Item1).FailureTask); Assert.AreEqual(edge.Item3, catalog.Find(edge.Item1).MapNumber); }
            Assert.AreEqual(3338, catalog.Find(5229).EscortNpc);
            Assert.AreEqual(3337, catalog.Find(5229).KillTypes[0]); Assert.AreEqual(1, catalog.Find(5229).KillCounts[0]);
        }
        [Test] public void LastSerializedRowWithOutgoingTaskDoesNotCompleteOrRewardTheNanoMission()
        {
            var s = Session();
            s.MissionDefinition = task => new WorldMissionDefinition { TaskId = task, MissionId = 842, IsFinal = task == 5233,
                NextTask = task == 5233 ? 5229 : 5230, KillTypes = new int[3], KillCounts = new int[3], ItemIds = new int[3], ItemCounts = new int[3] };
            s.ApplyFrame(Frame(0x3100001c, 5233)); int followup = 0; s.FollowUpTask += (id, _) => followup = id;
            s.ApplyFrame(Frame(0x3100001e, 5233));
            Assert.AreEqual(5229, followup); Assert.False(s.Snapshot.CompletedMissions.Contains(842));
        }
    }
}
