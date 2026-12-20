using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class ParityHudTests
    {
        [TestCase(0, 200, 0)]
        [TestCase(200, 0, 90)]
        [TestCase(-200, 0, -90)]
        public void MissionArrowPointsOutwards(float x, float z, float angle)
        {
            var offset = GameplayMinimap.Project(new Vector3(x, 200, z), 8);
            var point = GameplayMinimap.Waypoint(offset);
            Assert.That(point.edge, Is.True);
            Assert.That(point.offset.magnitude, Is.EqualTo(65).Within(.001f));
            Assert.That(point.angle, Is.EqualTo(angle).Within(.001f));
        }

        [Test]
        public void NearbyGoalKeepsPositionWhenZoomChanges()
        {
            var delta = new Vector3(32, -60, -16);
            var near = GameplayMinimap.Waypoint(GameplayMinimap.Project(delta, 8));
            Assert.That(near.edge, Is.False);
            Assert.That(near.offset, Is.EqualTo(new Vector2(18.5f, 9.25f)));
            Assert.That(GameplayMinimap.Project(delta, 4), Is.EqualTo(near.offset * 2));
        }

        [Test]
        public void CooldownsBelongToEquippedSlotAndSkill()
        {
            var slots = new NanoCooldown[3];
            slots[0].Start(1, 1, 8, 10);
            slots[1].Start(2, 7, 2, 13);
            Assert.That(slots[0].Remaining(1, 1, 14), Is.EqualTo(.5f));
            Assert.That(slots[1].Remaining(2, 7, 15), Is.Zero);
            Assert.That(slots[0].Remaining(1, 2, 15), Is.Zero);
            Assert.That(slots[0].Remaining(1, 1, 16), Is.Zero);
            Assert.That(slots[2].Remaining(1, 1, 16), Is.Zero);
        }

        [Test]
        public void TimeLabUsesDedicated0104RequestWithEmptyContainers()
        {
            var payload = ProtocolTravel.TimeToGoPayload();
            Assert.That(ProtocolTravel.TimeToGo, Is.EqualTo(0x13000088u));
            Assert.That(payload.Length, Is.EqualTo(32));
            for (int i = 0; i < 8; i++)
                Assert.That(Protocol0104.Read32(payload, i * 4), Is.EqualTo(i == 2 || i == 4 ? 4 : 0));
        }

        [TestCase(0, 1, "LEVEL 0 NORMAL")]
        [TestCase(8, 2, "LEVEL 8 HARD")]
        [TestCase(1, 0, "LEVEL 1 EASY")]
        public void JournalIncludesDifficulty(int level, int difficulty, string text)
        {
            var rule = new WorldMissionDefinition { MinimumLevel = level, Difficulty = difficulty };
            Assert.That(GameplayJournalView.LevelText(rule, "en"), Is.EqualTo(text));
        }

        [Test]
        public void GameplayHorizonPreservesDefaultAndLoadedCoverage()
        {
            Assert.That(WorldStreamer.GameplayHorizon(5), Is.EqualTo(340));
            Assert.That(WorldStreamer.GameplayHorizon(0), Is.LessThan(340));
            Assert.That(WorldStreamer.GameplayHorizon(10), Is.LessThan(WorldStreamer.LoadDistance));
        }
    }
}
