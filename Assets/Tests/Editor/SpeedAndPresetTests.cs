using FFOne.Gameplay;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine.InputSystem;

namespace FFOne.Tests
{
    public sealed class SpeedAndPresetTests
    {
        [Test]
        public void SpeedCurveMatchesTheGroundSpeedometerInServerUnits()
        {
            Assert.That(SpeedEffects.SpeedClass(new UnityEngine.Vector3(3, 10, 4)), Is.EqualTo(500));
            Assert.That(SpeedEffects.SpeedClass(UnityEngine.Vector3.up * 12), Is.Zero);
        }

        [Test]
        public void OnlyEastIsGuardedForOneUnscaledSecondAfterLeavingUi()
        {
            var pad = InputSystem.AddDevice<Gamepad>();
            try
            {
                var guard = new NanoSummonGuard();
                Assert.That(guard.Blocks(pad.buttonEast, 0), Is.False);
                guard.Observe(true, 5);
                guard.Observe(false, 10);
                guard.Observe(false, 10.9);
                Assert.That(guard.Blocks(pad.buttonEast, 10.999), Is.True);
                Assert.That(guard.Blocks(pad.buttonWest, 10.999), Is.False);
                Assert.That(guard.Blocks(pad.buttonEast, 11), Is.False);
                guard.Observe(true, 11);
                guard.Observe(false, 11.5);
                Assert.That(guard.Blocks(pad.buttonEast, 12), Is.True);
            }
            finally { InputSystem.RemoveDevice(pad); }
        }

        [Test]
        public void SummonerValidatesBothSidesOfTheInventoryTransaction()
        {
            var ids = new[] { 3, 0, 2 };
            CollectionAssert.AreEqual(ProtocolTravel.Words(49, 3, 0, 2), ProtocolItemUse.PresetPayload(49, ids));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => ProtocolItemUse.PresetPayload(50, ids));
            Assert.Throws<System.ArgumentException>(() => ProtocolItemUse.PresetPayload(0, new[] { 1, 0, 1 }));
            var session = GameplayUiValidationData.Session();
            var entry = GameplayUiValidationData.Entry();
            Protocol0104.Write16(entry.RawLoadData, 244, 7);
            Protocol0104.Write16(entry.RawLoadData, 246, 183);
            session.SetWorld(entry);
            var previous = session.Snapshot;
            Assert.That(session.ApplyFrame(new ProtocolFrame(ProtocolItemUse.PresetFailed, ProtocolTravel.Words(1))), Is.True);
            Assert.That(session.Snapshot, Is.SameAs(previous));
            var reply = ProtocolTravel.Words(0, 0, 0, 0, 3, 0, 2, 1);
            Assert.Throws<ProtocolException>(() => session.ApplyFrame(new ProtocolFrame(ProtocolItemUse.PresetApplied, reply)));
            Assert.That(session.Snapshot, Is.SameAs(previous));
            Protocol0104.Write32(reply, 28, -1);
            Assert.That(session.ApplyFrame(new ProtocolFrame(ProtocolItemUse.PresetApplied, reply)), Is.True);
            Assert.That(session.Snapshot.Inventory[0].IsEmpty, Is.True);
            CollectionAssert.AreEqual(ids, session.Snapshot.NanoSlots);
            Assert.That(session.Snapshot.ActiveNanoSlot, Is.EqualTo(-1));
        }

        [Test]
        public void SpeedEffectsInterpolateAgainstOriginalAndClampAtLastClass()
        {
            var options = SettingsPreferences.Defaults();
            options["movement"]["speed_curve"] = JArray.Parse(
                "[{speed:500,fov:-10,blur:20},{speed:1500,fov:20,blur:100}]");
            var effects = new SpeedEffects();
            effects.Configure(options);
            Assert.AreEqual((45f, 0f), effects.Evaluate(0, 45));
            Assert.That(effects.Evaluate(250, 45).fov, Is.EqualTo(40));
            Assert.That(effects.Evaluate(1000, 55).fov, Is.EqualTo(60));
            Assert.That(effects.Evaluate(1000, 55).blur, Is.EqualTo(.6f).Within(.0001f));
            Assert.AreEqual((65f, 1f), effects.Evaluate(1800, 45));
            options["graphics"]["speed_effect"] = false;
            effects.Configure(options);
            Assert.AreEqual((65f, 0f), effects.Evaluate(1800, 45));
        }

        [Test]
        public void PresetRotationNeverEquipsTheSameNanoTwice()
        {
            var target = NanoPresets.Read("2,3,1");
            var current = new[] { 1, 2, 3 };
            for (int step = 0; step < 6; step++)
            {
                var (slot, id) = NanoPresets.NextChange(current, target);
                if (slot < 0) break;
                if (id > 0) CollectionAssert.DoesNotContain(current, id);
                current[slot] = id;
            }
            CollectionAssert.AreEqual(target, current);
            Assert.That(NanoPresets.Read("2,2,1"), Is.Null);
            Assert.That(NanoPresets.Read("2,0,0"), Is.EqualTo(new[] { 2, 0, 0 }));
            Assert.That(NanoPresets.Read("1,-1,0"), Is.Null);
        }

        [TestCase("ru")]
        [TestCase("en")]
        public void ArchiveUsesDifferentTextForTheTaskAndThePlayersNotes(string locale)
        {
            var mission = GameplayUiCatalog.Load().Mission(2, locale);
            Assert.That(mission.MissionSummary, Is.Not.Empty.And.Not.EqualTo(mission.Objective));
            Assert.That(mission.CompletedSummary, Is.Not.Empty.And.Not.EqualTo(mission.CompletionDescription));
            Assert.That(mission.MissionSummary, Is.Not.EqualTo(mission.CompletedSummary));
        }
    }
}
