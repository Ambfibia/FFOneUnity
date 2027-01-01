using FFOne.Gameplay;
using FFOne.Network;
using FFOne.UI;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class PlayerEffectsTests
    {
        [Test]
        public void EntryAndLaterConditionsShareTheWorldBuffsAndDiscardExpiredValues()
        {
            var entry = GameplayUiValidationData.Entry();
            var session = new GameplayUiSession(_ => null);
            var buff = new byte[44];
            Protocol0104.Write32(buff, 0, 1);
            Protocol0104.Write32(buff, 4, 1);
            Protocol0104.Write32(buff, 8, BuffState.EggSource);
            Protocol0104.Write64(buff, 12, 2000);
            Protocol0104.Write32(buff, 32, 230);
            Protocol0104.Write32(buff, 40, 1);
            entry.BootstrapPackets = new[] { new ProtocolFrame(ProtocolBuff.Update, buff) };
            session.ContentChanged += state => Assert.AreEqual(state.ConditionFlags, session.Buffs.Condition);
            session.SetWorld(entry);
            var world = session.Buffs;
            Assert.AreEqual(230, world.Value(1));
            Assert.True(world.FromEgg(1));
            var reset = new byte[20];
            Protocol0104.Write32(reset, 0, entry.PlayerId + 1);
            session.ApplyFrame(new ProtocolFrame(ProtocolGameplay.NanoActiveBroadcast, reset));
            Assert.True(world.Has(1));
            Protocol0104.Write32(reset, 0, entry.PlayerId);
            session.ApplyFrame(new ProtocolFrame(ProtocolGameplay.NanoActiveBroadcast, reset));
            Assert.False(world.Has(1));
            Assert.IsNull(world.RemainingSeconds(1, Time.unscaledTimeAsDouble));
            session.Clear();
            Assert.AreNotSame(world, session.Buffs);
        }

        [Test]
        public void BootstrapGroupReviveRequestsOnceForTheDeadLocalPlayerAndLeavesHpToTheServer()
        {
            var entry = GameplayUiValidationData.Entry();
            entry.Hp = 0;
            var session = new GameplayUiSession(_ => null);
            int calls = 0;
            session.GroupRevivalRequested += () => calls++;
            var revive = Skill(26, 12, entry.PlayerId, entry.PlayerId);
            entry.BootstrapPackets = new[] { revive };
            session.SetWorld(entry);
            Assert.AreEqual(1, calls);
            Assert.Zero(session.Snapshot.Hp);
            session.ApplyFrame(Skill(26, 12, entry.PlayerId + 1));
            session.SetTutorialHealth(100, 1000);
            session.ApplyFrame(revive);
            Assert.AreEqual(1, calls);
            Assert.AreEqual(100, session.Snapshot.Hp);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void GroupRevivalChecksFinalEntryHealthAndTakesPriorityOverTheAutomaticRequest(bool healed)
        {
            var entry = GameplayUiValidationData.Entry();
            entry.Hp = 0;
            var session = new GameplayUiSession(_ => null);
            var choices = new System.Collections.Generic.List<RevivalChoice>();
            var revival = new RevivalActions((choice, _) =>
            {
                choices.Add(choice);
                return System.Threading.Tasks.Task.CompletedTask;
            });
            session.ContentChanged += revival.Observe;
            session.GroupRevivalRequested += revival.GrantGroupRevival;
            var revive = Skill(26, 12, entry.PlayerId);
            var heal = new ProtocolFrame(ProtocolBuff.Tick,
                ProtocolTravel.Words(1, entry.PlayerId, ProtocolBuff.Heal, 1, entry.PlayerId, 100, 100));
            entry.BootstrapPackets = healed ? new[] { revive, heal } : new[] { revive, revive };
            session.SetWorld(entry);
            Assert.AreEqual(healed ? 100 : 0, session.Snapshot.Hp);
            revival.Advance(true, 60, 60);
            revival.Advance(true, 1, 61);
            if (healed) Assert.IsEmpty(choices);
            else CollectionAssert.AreEqual(new[] { RevivalChoice.Group }, choices);
        }

        [Test]
        public void LocalRecallNotifiesAfterTheAcceptedPositionIsVisible()
        {
            var session = GameplayUiValidationData.Session();
            int calls = 0;
            session.NanoRelocation += (map, x, y, z) =>
            {
                calls++;
                Assert.AreEqual((7, 100, 200, 300), (map, x, y, z));
                Assert.AreEqual(map, session.Snapshot.MapNumber);
                Assert.AreEqual(new Vector3(1, 3, 2), session.Snapshot.WorldPosition);
            };
            int player = session.Snapshot.PlayerId;
            session.ApplyFrame(Skill(27, 24, player + 1, player));
            Assert.AreEqual(1, calls);
        }

        [Test]
        public void PeriodicHealingReportsOnlyTheConfirmedLocalGain()
        {
            var session = GameplayUiValidationData.Session();
            int player = session.Snapshot.PlayerId;
            int total = 0;
            session.PeriodicHealing += amount =>
            {
                Assert.AreEqual(713, session.Snapshot.Hp);
                total += amount;
            };
            foreach (int id in new[] { player + 1, player })
            {
                var tick = ProtocolTravel.Words(1, id, ProtocolBuff.Heal, 1, id, 13, 713);
                session.ApplyFrame(new ProtocolFrame(ProtocolBuff.Tick, tick));
            }
            Assert.AreEqual(13, total);
        }

        static ProtocolFrame Skill(int type, int stride, params int[] targets)
        {
            var data = new byte[36 + stride * targets.Length];
            Protocol0104.Write32(data, 0, 91);
            Protocol0104.Write16(data, 6, 20);
            Protocol0104.Write16(data, 24, 1);
            Protocol0104.Write32(data, 28, type);
            Protocol0104.Write32(data, 32, targets.Length);
            for (int i = 0; i < targets.Length; i++)
            {
                int offset = 36 + stride * i;
                Protocol0104.Write32(data, offset, 1);
                Protocol0104.Write32(data, offset + 4, targets[i]);
                Protocol0104.Write32(data, offset + 8, 7);
                if (type != 27) continue;
                Protocol0104.Write32(data, offset + 12, 100);
                Protocol0104.Write32(data, offset + 16, 200);
                Protocol0104.Write32(data, offset + 20, 300);
            }
            return new ProtocolFrame(ProtocolNanoSkill.Broadcast, data);
        }
    }
}
