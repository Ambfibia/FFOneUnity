using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Gameplay;
using FFOne.Network;
using FFOne.UI;
using NUnit.Framework;

namespace FFOne.Tests
{
    public sealed class GameplayActionsTests
    {
        [Test]
        public async Task OverlappingWritesBlockUntilBothFinishAndOldErrorsStayInTheirWorld()
        {
            using var lifetime = new CancellationTokenSource();
            var errors = new List<string>();
            var commands = new GameplayCommands(lifetime.Token, errors.Add);
            var first = new TaskCompletionSource<bool>();
            var second = new TaskCompletionSource<bool>();
            var a = commands.SendAsync(() => first.Task);
            var b = commands.SendAsync(() => second.Task);
            first.SetResult(true);
            await a;
            Assert.True(commands.Sending);
            await commands.SendBackgroundAsync(() => throw new InvalidOperationException("current"));
            Assert.True(commands.Sending);
            lifetime.Cancel();
            second.SetException(new InvalidOperationException("retired"));
            await b;
            Assert.False(commands.Sending);
            bool called = false;
            await commands.SendAsync(() => { called = true; return Task.CompletedTask; });
            Assert.False(called);
            CollectionAssert.AreEqual(new[] { "current" }, errors);
        }

        [TestCase(1, 1, 20, 100, false)]
        [TestCase(1, 1, 21, 100, true)]
        [TestCase(1, 0, 100, 100, false)]
        [TestCase(0, 1, 100, 100, false)]
        [TestCase(1, 1, 100, 0, false)]
        public void SummonRequiresOwnedTunedNanoAboveOneFifthStamina(int id, int skill, int stamina, int max, bool expected)
        {
            Assert.AreEqual(expected, NanoActions.CanSummon(new GameplayNanoState(id, id, skill, stamina), max));
        }

        [Test]
        public async Task VehicleTimeoutReconcilesImpactAndOldWriteCannotClearANewRequest()
        {
            var session = GameplayUiValidationData.Session();
            var actions = session.Vehicle;
            var first = new TaskCompletionSource<bool>();
            int writes = 0;
            actions.Connect((mount, _) => ++writes == 1 ? first.Task : Task.CompletedTask, default, () => true);
            session.ApplyFrame(new ProtocolFrame(ProtocolVehicle.OnSuccess, new byte[1]));
            var request = actions.DismountOnImpactAsync();
            Assert.True(actions.DismountingOnImpact);
            actions.Advance(double.MaxValue);
            Assert.False(actions.Busy);
            Assert.False(actions.DismountingOnImpact);
            Assert.True(session.Snapshot.VehicleMounted);
            await actions.ToggleAsync();
            first.SetException(new InvalidOperationException("late"));
            await request;
            Assert.True(actions.Busy);
            Assert.AreEqual(2, writes);
            session.ApplyFrame(new ProtocolFrame(ProtocolVehicle.OffSuccess, new byte[1]));
            Assert.False(actions.Busy);
            Assert.Greater(actions.Remaining, 0);
            session.Clear();
            Assert.AreEqual(0, actions.Remaining);
            Assert.False(actions.WorldReady);
        }

        [Test]
        public async Task LateDismountUpdatesThePlayerWithoutResumingAnExpiredConversation()
        {
            var session = GameplayUiValidationData.Session();
            var actions = session.Vehicle;
            var results = new List<VehicleResult>();
            actions.Connect((mount, _) => Task.CompletedTask, default, () => true);
            actions.Resolved += (result, _, _) => results.Add(result);
            session.ApplyFrame(new ProtocolFrame(ProtocolVehicle.OnSuccess, new byte[1]));
            await actions.ToggleAsync();
            actions.Advance(double.MaxValue);
            session.ApplyFrame(new ProtocolFrame(ProtocolVehicle.OffSuccess, new byte[1]));
            Assert.False(session.Snapshot.VehicleMounted);
            Assert.Greater(actions.Remaining, 0);
            CollectionAssert.AreEqual(new[] { VehicleResult.TimedOut }, results);
        }

        [Test]
        public void RevivalClockPausesWithoutTheWorldAndUsesOneAutomaticAttemptPerDeath()
        {
            var alive = GameplayUiValidationData.Session().Snapshot;
            var defeated = alive.WithHealth(0);
            var sent = new List<RevivalChoice>();
            var actions = new RevivalActions((choice, _) => { sent.Add(choice); return Task.CompletedTask; });
            int timeouts = 0;
            actions.TimedOut += () => timeouts++;
            actions.Observe(defeated);
            actions.Advance(true, 59, 59);
            actions.Advance(false, 5, 64);
            Assert.AreEqual(1, actions.SecondsRemaining);
            Assert.False(actions.CanRequest);
            actions.Advance(true, 1, 65);
            Assert.False(actions.TryRequest(RevivalChoice.Nearest, 65));
            actions.Advance(true, 11, 76);
            actions.Advance(true, 1, 77);
            Assert.AreEqual(1, timeouts);
            Assert.True(actions.CanRequest);
            CollectionAssert.AreEqual(new[] { RevivalChoice.Nearest }, sent);
            actions.Observe(alive);
            Assert.False(actions.CanRequest);
            actions.Observe(defeated);
            actions.Advance(true, 60, 137);
            Assert.AreEqual(2, sent.Count);
        }

        [Test]
        public void RevivalRechecksPhoenixAndInventoryBeforeSending()
        {
            var defeated = GameplayUiValidationData.Session().Snapshot.WithHealth(0);
            var sent = new List<RevivalChoice>();
            var actions = new RevivalActions((choice, _) => { sent.Add(choice); return Task.CompletedTask; });
            actions.Observe(defeated);
            actions.Advance(true, 0, 0);
            Assert.False(actions.TryRequest(RevivalChoice.Item, 0));
            Assert.False(actions.TryRequest(RevivalChoice.Phoenix, 0));
            actions.Observe(defeated.WithCondition(1 << 4));
            Assert.True(actions.TryRequest(RevivalChoice.Phoenix, 0));
            actions.Advance(true, 61, 1);
            CollectionAssert.AreEqual(new[] { RevivalChoice.Phoenix }, sent);
        }
    }
}
