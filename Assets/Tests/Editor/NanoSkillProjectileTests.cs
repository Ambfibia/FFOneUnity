using FFOne.World;
using NUnit.Framework;

namespace FFOne.Tests
{
    public sealed class NanoSkillProjectileTests
    {
        [TestCase(2, 827, 407, 3f)]
        [TestCase(20, 0, 431, 1f)]
        [TestCase(10, 814, 440, 1.5f)]
        [TestCase(12, 0, 407, 3f)]
        [TestCase(24, 828, 438, 1.5f)]
        [TestCase(21, 827, 430, 1f)]
        [TestCase(5, 0, 437, 1f)]
        public void NanoProjectilesUseBulletTableTimingAndScale(int skill, int particle, int impact, float authoredScale)
        {
            var row = NetworkWorldController.SkillProjectileFor(WorldSkillCatalog.Load().Find(skill), false);
            Assert.That(row.Particle, Is.EqualTo(particle));
            Assert.That(row.Impact, Is.EqualTo(impact));
            Assert.That(row.ImpactScale, Is.EqualTo(authoredScale * 1.3f).Within(.0001f));
            Assert.That(row.Delay, Is.EqualTo(.1f));
            Assert.That(row.Duration, Is.EqualTo(skill == 5 ? 0f : .5f));
            Assert.That(row.ImpactSound, Is.Null.Or.Empty);
        }

        [TestCase(430, 4)]
        [TestCase(437, 2)]
        [TestCase(440, 3)]
        [TestCase(814, 1)]
        [TestCase(802, 4)]
        public void OriginalNanoEffectsHaveAllEmittersAndTextures(int id, int emitterCount)
        {
            var effect = WorldCombatEffects.Find(id);
            Assert.That(effect, Is.Not.Null);
            Assert.That(effect.Id, Is.EqualTo(id));
            Assert.That(effect.Emitters.Length, Is.EqualTo(emitterCount));
            foreach (var emitter in effect.Emitters)
            {
                Assert.True(emitter.System, emitter.Id);
                var material = emitter.WorldMaterial;
                Assert.That(material, Is.Not.Null, emitter.System.name);
                Assert.That(material.mainTexture, Is.Not.Null, emitter.System.name);
            }
        }

        [TestCase(24)]
        [TestCase(51)]
        [TestCase(89)]
        [TestCase(243)]
        public void LeechReturnsHealthWithADifferentProjectile(int skillId)
        {
            var skill = WorldSkillCatalog.Load().Find(skillId);
            var heal = NetworkWorldController.SkillProjectileFor(skill, true);
            var damage = NetworkWorldController.SkillProjectileFor(skill, false);
            Assert.That(heal.Particle, Is.EqualTo(814));
            Assert.That(heal.Impact, Is.EqualTo(440));
            Assert.That(damage.Particle, Is.EqualTo(828));
            Assert.That(damage.Impact, Is.EqualTo(438));
        }
    }
}
