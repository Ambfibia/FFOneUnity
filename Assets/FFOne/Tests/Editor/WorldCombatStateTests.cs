using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;

namespace FFOne.Tests
{
    public sealed class WorldCombatStateTests
    {
        [Test]
        public void OnlyLocalCombatRenewsTheFiveSecondInterval()
        {
            var session = GameplayUiValidationData.Session();
            int player = session.Snapshot.PlayerId;
            var state = session.Combat;
            var hit = ProtocolTravel.Words(7, 1, 2, player, 0, 3, 640, 0);
            session.ApplyFrame(new ProtocolFrame(ProtocolGameplay.NpcAttack, hit));
            Assert.False(state.Active, "An NPC with the player's ID is still an NPC.");
            ProtocolGameplay.I(hit, 8, 1);
            session.ApplyFrame(new ProtocolFrame(ProtocolGameplay.NpcAttack, hit));
            Assert.True(state.Active);
            Assert.True(state.TryBeginSend(0, out bool begin));
            Assert.True(begin);
            state.FinishSend(begin, true, 0);
            state.Record(4);
            state.Advance(9, false);
            Assert.True(state.Active);
            Assert.False(state.TryBeginSend(9, out _));
            state.Advance(9.01f, false);
            Assert.True(state.TryBeginSend(9.01f, out bool end));
            Assert.False(end);
            state.FinishSend(end, true, 9.01f);
            Assert.False(state.TryBeginSend(12, out _));
        }

        [Test]
        public void DeathDuringSendEndsOnceAndRespawnDoesNotRestoreCombat()
        {
            var state = new WorldCombatState();
            state.Record(1);
            Assert.True(state.TryBeginSend(1, out bool begin));
            state.Advance(2, true);
            Assert.False(state.Active);
            Assert.False(state.TryBeginSend(2, out _));
            state.FinishSend(begin, true, 2);
            Assert.True(state.TryBeginSend(2, out bool end));
            Assert.False(end);
            state.FinishSend(end, false, 2);
            Assert.False(state.TryBeginSend(2.01f, out _));
            state.Advance(3, false);
            Assert.True(state.TryBeginSend(3, out end));
            Assert.False(end);
            state.FinishSend(end, true, 3);
            Assert.False(state.TryBeginSend(4, out _));
        }

        [Test]
        public void AcceptedAttackAndInfectionAreScopedToTheCurrentWorld()
        {
            var session = GameplayUiValidationData.Session();
            session.ApplyFrame(new ProtocolFrame(ProtocolGameplay.AttackSuccess, ProtocolTravel.Words(0, 0)));
            Assert.True(session.Combat.Active);
            session.SetWorld(GameplayUiValidationData.Entry());
            int player = session.Snapshot.PlayerId;
            var tick = ProtocolTravel.Words(1, player + 1, 17, 1, player + 1, 0, -2, 700, 20, 0, 0);
            session.ApplyFrame(new ProtocolFrame(ProtocolBuff.Tick, tick));
            Assert.False(session.Combat.Active);
            ProtocolGameplay.I(tick, 4, player);
            Assert.Throws<ProtocolException>(() => session.ApplyFrame(new ProtocolFrame(ProtocolBuff.Tick, tick)));
            Assert.False(session.Combat.Active);
            ProtocolGameplay.I(tick, 16, player);
            session.ApplyFrame(new ProtocolFrame(ProtocolBuff.Tick, tick));
            Assert.True(session.Combat.Active);
            session.Clear();
            Assert.False(session.Combat.Active);
        }
    }
}
