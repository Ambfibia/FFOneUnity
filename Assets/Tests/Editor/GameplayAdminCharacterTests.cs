using System;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class GameplayAdminCharacterTests
    {
        [Test]
        public void AdminCharacterAddsToTheLatestBalanceWithinTheServerLimit()
        {
            foreach (string key in new[] { "taro", "fm" })
            {
                int Target(int current, int amount) => GameplayUiController.AdminCharacterTarget(key, current, amount, true);
                int first = Target(1250, 250);
                Assert.AreEqual(1500, first);
                Assert.AreEqual(1530, Target(first, 30));
                Assert.AreEqual(999_999_999, Target(999_999_990, 9));
                Assert.Throws<ArgumentException>(() => Target(1250, -50));
                Assert.Throws<ArgumentException>(() => Target(1250, 0));
                Assert.Throws<ArgumentException>(() => Target(999_999_990, 10));
                Assert.Throws<ArgumentException>(() => Target(1250, int.MaxValue));
                Assert.Throws<InvalidOperationException>(() => Target(999_999_999, 1));
            }
        }

        [TestCase("batteryW")]
        [TestCase("batteryN")]
        public void AdminBatteriesRespectRemainingCapacity(string key)
        {
            int Target(int current, int amount) => GameplayUiController.AdminCharacterTarget(key, current, amount, true);
            Assert.AreEqual(9999, Target(9899, 100));
            Assert.Throws<ArgumentException>(() => Target(9900, 100));
            Assert.Throws<InvalidOperationException>(() => Target(9999, 1));
        }

        [Test]
        public void AdminCharacterUsesAbsoluteLevelMovementAndFlightValues()
        {
            int Target(string key, int amount) => GameplayUiController.AdminCharacterTarget(key, 9, amount, false);
            Assert.AreEqual(1, Target("level", 1));
            Assert.AreEqual(36, Target("level", 36));
            Assert.Throws<ArgumentException>(() => Target("level", 0));
            Assert.Throws<ArgumentException>(() => Target("level", 37));
            foreach (string key in new[] { "speed", "jump" })
            {
                Assert.AreEqual(0, Target(key, 0));
                Assert.AreEqual(16000, Target(key, 16000));
                Assert.Throws<ArgumentException>(() => Target(key, -1));
                Assert.Throws<ArgumentException>(() => Target(key, 16001));
            }
            Assert.AreEqual(0, Target("fly", 0));
            Assert.AreEqual(1, Target("fly", 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => Target("fly", 2));
            Assert.Throws<ArgumentOutOfRangeException>(() => Target("item", 1));
        }

        [Test]
        public void MobInvisibilityUsesOwnServerMaskAndResetsOnWorldEntry()
        {
            var session = GameplayUiValidationData.Session();
            int player = session.Snapshot.PlayerId;
            var request = ProtocolAdministration.Request("invisible", Array.Empty<string>(), player);
            Assert.That(request.PacketType, Is.EqualTo(0x1300006au));
            CollectionAssert.AreEqual(ProtocolTravel.Words(player, 2), request.Payload);
            bool Matches(int target, ProtocolFrame frame) =>
                GameplayUiController.MatchesAdminValueReply("invisible", player, target, frame.Payload);
            ProtocolFrame Reply(int id, int flag, int mask) =>
                new(ProtocolWorld.SpecialStateSuccess, ProtocolTravel.Words(id, flag | mask << 8));
            foreach (var wrong in new[] { Reply(player + 1, 2, 2), Reply(player, 16, 18) })
            {
                Assert.False(Matches(1, wrong));
                Assert.False(session.ApplyFrame(wrong));
                Assert.False(session.Snapshot.InvisibleToMobs);
            }
            var on = Reply(player, 2, 18);
            var off = Reply(player, 2, 16);
            Assert.True(Matches(1, on));
            Assert.False(Matches(0, on));
            Assert.True(Matches(0, off));
            Assert.True(session.ApplyFrame(on));
            Assert.True(session.Snapshot.InvisibleToMobs);
            Assert.True(session.ApplyFrame(off));
            Assert.False(session.Snapshot.InvisibleToMobs);
            session.ApplyFrame(on);
            session.SetWorld(GameplayUiValidationData.Entry());
            Assert.False(session.Snapshot.InvisibleToMobs);
        }

        [Test]
        public void AdminCharacterConfirmsOnlyTheRequestedPlayerKindAndTarget()
        {
            bool Matches(string key, byte[] payload) => GameplayUiController.MatchesAdminValueReply(key, 37, 12, payload);
            byte[] level = ProtocolTravel.Words(37, 12);
            level[6] = 45; // The level is Int16 followed by two padding bytes.
            Assert.True(Matches("level", level));
            Assert.False(Matches("level", ProtocolTravel.Words(38, 12)));
            Assert.False(Matches("level", ProtocolTravel.Words(37, 11)));
            Assert.False(Matches("level", ProtocolTravel.Words(37, 12, 0)));
            foreach (var (key, kind) in new[] { ("batteryW", 2), ("batteryN", 3), ("fm", 4), ("taro", 5), ("speed", 6), ("jump", 7) })
            {
                Assert.True(Matches(key, ProtocolTravel.Words(37, kind, 12)));
                Assert.False(Matches(key, ProtocolTravel.Words(38, kind, 12)));
                Assert.False(Matches(key, ProtocolTravel.Words(37, kind + 1, 12)));
                Assert.False(Matches(key, ProtocolTravel.Words(37, kind, 13)));
                Assert.False(Matches(key, level));
            }
            Assert.False(Matches("fly", ProtocolTravel.Words(37, 0, 12)));
        }

        [Test]
        public void AdminCharacterReadsBaseMovementInServerUnits()
        {
            var player = new GameObject("Admin character movement");
            try
            {
                var world = player.AddComponent<NetworkWorldController>();
                Assert.AreEqual(800, world.ChatRunSpeed);
                Assert.AreEqual(568, world.ChatJumpSpeed);
                Assert.False(world.ChatFlight);
                world.ApplyChatMovementValue(6, 811);
                world.ApplyChatMovementValue(7, 673);
                Assert.AreEqual(811, world.ChatRunSpeed);
                Assert.AreEqual(673, world.ChatJumpSpeed);
                world.SetChatFlight(true);
                Assert.True(world.ChatFlight);
                world.SetChatFlight(false);
                Assert.False(world.ChatFlight);
            }
            finally { UnityEngine.Object.DestroyImmediate(player); }
        }
    }
}
