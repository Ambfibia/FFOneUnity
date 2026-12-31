using FFOne.UI;
using FFOne.World;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace FFOne.Tests
{
    public sealed class SpeedAndPresetTests
    {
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
            var target = GameplayUiController.ReadNanoPreset("2,3,1");
            var current = new[] { 1, 2, 3 };
            for (int step = 0; step < 6; step++)
            {
                var (slot, id) = GameplayUiController.NextNanoChange(current, target);
                if (slot < 0) break;
                if (id > 0) CollectionAssert.DoesNotContain(current, id);
                current[slot] = id;
            }
            CollectionAssert.AreEqual(target, current);
            Assert.That(GameplayUiController.ReadNanoPreset("2,2,1"), Is.Null);
            Assert.That(GameplayUiController.ReadNanoPreset("2,0,0"), Is.EqualTo(new[] { 2, 0, 0 }));
            Assert.That(GameplayUiController.ReadNanoPreset("1,-1,0"), Is.Null);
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
