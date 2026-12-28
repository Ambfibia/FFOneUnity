using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;

namespace FFOne.Tests
{
    public sealed class WorldCombatStateTests
    {
        [Test]
        public void OutgoingAttacksKeepTheStanceWithoutStartingOrExtendingTheDangerWarning()
        {
            var state = new WorldCombatState();
            const int player = 90;
            var shot = new CombatUpdate { WeaponBattery = 1, Hits = new[] { new CombatHit(WorldEntityKind.Npc, 7, 2, 8) } };
            state.Observe(shot, player, 1);
            Assert.True(state.Active);
            Assert.False(state.InDanger(1));
            var attack = new CombatUpdate { AttackerKind = WorldEntityKind.Npc, AttackerId = 7,
                Hits = new[] { new CombatHit(WorldEntityKind.Player, player, 3, 697) } };
            state.Observe(attack, player, 2);
            state.Observe(shot, player, 6);
            Assert.True(state.InDanger(7));
            state.Advance(7.01f, false);
            Assert.True(state.Active);
            Assert.False(state.InDanger(7.01f));
            state.Observe(attack, player, 8);
            state.Advance(8, true);
            state.Observe(shot, player, 9);
            Assert.False(state.InDanger(9));
        }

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
            Assert.False(session.Combat.InDanger(UnityEngine.Time.realtimeSinceStartup));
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
            Assert.True(session.Combat.InDanger(UnityEngine.Time.realtimeSinceStartup));
            session.Clear();
            Assert.False(session.Combat.Active);
        }
    }
}
