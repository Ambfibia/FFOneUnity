using System;
using System.Threading.Tasks;
using FFOne.Gameplay;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;

namespace FFOne.Tests
{
    public sealed class MissionRulesTests
    {
        static GameplayUiSession Session()
        {
            var session = GameplayUiValidationData.Session();
            session.MissionDefinition = task => new WorldMissionDefinition
            {
                TaskId = task, MissionId = 2248, MissionType = WorldMissionDefinition.World,
                KillTypes = new int[3], KillCounts = new int[3], ItemIds = new int[3], ItemCounts = new int[3]
            };
            return session;
        }

        [Test]
        public void MissionOfferChecksCharacterPrerequisitesAndCompletedFlagsWithoutAView()
        {
            var session = Session();
            var catalog = new WorldMissionCatalog();
            var offer = new WorldMissionDefinition
            {
                MissionId = 12, IsFirst = true, MinimumLevel = 1, RequiredGuide = 5,
                RequiredNanos = new[] { 1, 2 }, RequiredMissions = new[] { 11 }
            };
            Assert.False(MissionRules.MissionOffered(offer, catalog, session.Snapshot));
            session.ApplyFrame(new ProtocolFrame(0x310000de, ProtocolTravel.Words(11)));
            Assert.True(MissionRules.MissionOffered(offer, catalog, session.Snapshot));
            offer.RequiredNanos[1] = 4;
            Assert.False(MissionRules.MissionOffered(offer, catalog, session.Snapshot));
            offer.RequiredNanos[1] = 2;
            offer.RequiredGuide = 4;
            Assert.False(MissionRules.MissionOffered(offer, catalog, session.Snapshot));
            offer.RequiredGuide = 5;
            session.ApplyFrame(new ProtocolFrame(0x310000de, ProtocolTravel.Words(12)));
            Assert.False(MissionRules.MissionOffered(offer, catalog, session.Snapshot));
        }

        [Test]
        public void TrackedStageAndAbandonmentFollowTheCurrentServerTask()
        {
            var session = Session();
            var previous = session.MissionDefinition(2248);
            Assert.AreEqual(2248, session.TrackedQuest().TaskId);
            Assert.True(MissionRules.CanAbandon(previous, session.Snapshot));
            session.ApplyFrame(new ProtocolFrame(0x3100001c, ProtocolTravel.Words(2249, 0)));
            Assert.AreEqual(2249, session.TrackedQuest().TaskId);
            Assert.False(MissionRules.CanAbandon(previous, session.Snapshot));
            var current = session.MissionDefinition(2249);
            current.MissionType = WorldMissionDefinition.Nano;
            Assert.False(MissionRules.CanAbandon(current, session.Snapshot));
            Assert.True(MissionRules.CanAbandon(current, session.Snapshot, administrator: true));
            session.ApplyFrame(new ProtocolFrame(0x3100002d, ProtocolTravel.Words(2249)));
            Assert.IsNull(session.TrackedQuest());
            Assert.False(MissionRules.CanAbandon(current, session.Snapshot, administrator: true));
        }

        [Test]
        public void ManualHandInWaitsForFinalStageOrTheCorrectNpc()
        {
            var session = Session();
            var rule = session.MissionDefinition(2248);
            var quest = session.TrackedQuest();
            rule.NextTask = 2249;
            Assert.False(MissionRules.CanTurnIn(rule, 0, quest, session.Snapshot));
            rule.EndNpc = 6;
            Assert.False(MissionRules.CanTurnIn(rule, 5, quest, session.Snapshot));
            Assert.True(MissionRules.CanTurnIn(rule, 6, quest, session.Snapshot));
            rule.EndNpc = rule.NextTask = 0;
            Assert.True(MissionRules.CanTurnIn(rule, 0, quest, session.Snapshot));
        }

        [Test]
        public void AutomaticHandInUsesNearestLivingContactAndAllStacksOfQuestItems()
        {
            var rule = new WorldMissionDefinition { TaskId = 1, Type = 2, EndNpc = 6, RewardId = 5 };
            var quest = new GameplayQuestState(0, 1, new int[3], new int[3], new[] { 9, 0, 0 }, new[] { 3, 0, 0 });
            var items = new[] { new GameplayItemState(0, 8, 9, 1, 0), new GameplayItemState(1, 8, 9, 2, 0) };
            var entities = new[]
            {
                new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = 6, Id = 1, Hp = 1, X = 500 },
                new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = 6, Id = 2, Hp = 1, X = 300 },
                new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = 6, Id = 3, Hp = 0, X = 100 },
                new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = 6, Id = 4, Hp = 1, Hidden = true }
            };
            var intent = MissionRules.Automatic(rule, quest, items, default, entities, _ => 1000);
            Assert.AreEqual(2, intent.Npc);
            Assert.True(intent.RequiresRewardConfirmation);
            Assert.False(MissionRules.ObjectivesReady(quest, new[] { items[1] }));
        }

        [Test]
        public void FailedWriteCanRetryButSuccessfulWriteMustWaitForTheShard()
        {
            var session = Session();
            int sent = 0;
            Task Send()
            {
                sent++;
                return Task.CompletedTask;
            }
            Assert.Throws<InvalidOperationException>(() => session.SubmitMissionEndAsync(2248, true,
                () => Task.FromException(new InvalidOperationException())).GetAwaiter().GetResult());
            session.SubmitMissionEndAsync(2248, false, Send).GetAwaiter().GetResult();
            session.SubmitMissionEndAsync(2248, true, Send).GetAwaiter().GetResult();
            Assert.AreEqual(1, sent);
            session.ApplyFrame(new ProtocolFrame(0x3100001f, ProtocolTravel.Words(2248, 13)));
            session.SubmitMissionEndAsync(2248, true, Send).GetAwaiter().GetResult();
            Assert.AreEqual(2, sent);
        }
    }
}
