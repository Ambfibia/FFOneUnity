using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class ProjectileAttackInputTests
    {
        [Test]
        public void ShortPressFiresOnceOnReleaseWithoutShowingThePreview()
        {
            var input = new ProjectileAttackInput();
            Assert.That(input.Tick(true, true, false, 0), Is.EqualTo(ProjectileAttackPhase.Idle));
            Assert.That(input.Tick(false, true, false, .09), Is.EqualTo(ProjectileAttackPhase.Idle));
            Assert.That(input.Tick(false, false, true, .1), Is.EqualTo(ProjectileAttackPhase.Fire));
            Assert.That(input.Tick(false, false, true, .11), Is.EqualTo(ProjectileAttackPhase.Idle));
            Assert.That(input.Tick(true, false, true, .12), Is.EqualTo(ProjectileAttackPhase.Fire));
        }

        [Test]
        public void HoldKeepsAimAndFiresOnlyOnRelease()
        {
            var input = new ProjectileAttackInput();
            Assert.That(input.Tick(true, true, false, 0), Is.EqualTo(ProjectileAttackPhase.Idle));
            Assert.That(input.Tick(false, true, false, .149), Is.EqualTo(ProjectileAttackPhase.Idle));
            Assert.That(input.Tick(false, true, false, .15), Is.EqualTo(ProjectileAttackPhase.Aiming));
            Assert.That(input.Tick(false, true, false, .8), Is.EqualTo(ProjectileAttackPhase.Aiming));
            Assert.That(input.Tick(false, false, true, .81), Is.EqualTo(ProjectileAttackPhase.Fire));
            Assert.That(input.Tick(false, false, false, .82), Is.EqualTo(ProjectileAttackPhase.Idle));
            Assert.That(input.Tick(true, false, true, .9), Is.EqualTo(ProjectileAttackPhase.Fire));
        }

        [TestCase(.05)]
        [TestCase(.2)]
        public void CanceledPressCannotFireWhenInputIsUnblocked(double cancelAt)
        {
            var input = new ProjectileAttackInput();
            input.Tick(true, true, false, 0);
            input.Tick(false, true, false, cancelAt);
            input.Cancel();
            Assert.That(input.Tick(false, true, false, .5), Is.EqualTo(ProjectileAttackPhase.Idle));
            Assert.That(input.Tick(false, false, true, .6), Is.EqualTo(ProjectileAttackPhase.Idle));
            Assert.That(input.Tick(true, false, true, .7), Is.EqualTo(ProjectileAttackPhase.Fire));
        }

        [Test]
        public void RocketBracketsCloseSymmetricallyAndResetOnRelease()
        {
            using var hud = new GameplayHudController(new VisualElement());
            var reticle = FFView.RequireClass<VisualElement>(hud.View, "hud-projectile-crosshair");
            var left = FFView.RequireClass<VisualElement>(reticle, "hud-rocket-bracket-left");
            var right = FFView.RequireClass<VisualElement>(reticle, "hud-rocket-bracket-right");
            hud.SetRocketAim(true);
            Assert.False(reticle.ClassListContains("ui-suppressed"));
            Assert.AreEqual(24, right.style.translate.value.x.value);
            hud.SetRocketAim(true, 24, true);
            Assert.True(reticle.ClassListContains("hud-projectile-crosshair--reloading"));
            Assert.That(right.style.translate.value.x.value, Is.InRange(3f, 23.99f));
            Assert.AreEqual(-right.style.translate.value.x.value, left.style.translate.value.x.value);
            hud.SetRocketAim(false);
            Assert.True(reticle.ClassListContains("ui-suppressed"));
            hud.SetRocketAim(true);
            Assert.False(reticle.ClassListContains("hud-projectile-crosshair--reloading"));
            Assert.AreEqual(24, right.style.translate.value.x.value);
        }

        [TestCase(1)]
        [TestCase(781)]
        public void NextProjectileCanBeAimedWhileWeaponReloads(int itemId)
        {
            var weapon = WorldWeaponCatalog.Load().Find(itemId);
            Assert.That(weapon.Delay, Is.EqualTo(1.5f));
            var input = new ProjectileAttackInput();
            var cooldown = new WeaponAttackCooldown();
            Assert.AreEqual(ProjectileAttackPhase.Fire, input.Tick(true, false, true, 0));
            cooldown.StartWrite(System.Threading.Tasks.Task.CompletedTask, 0, weapon.Delay).GetAwaiter().GetResult();
            Assert.AreEqual(ProjectileAttackPhase.Idle, input.Tick(true, true, false, .1));
            Assert.AreEqual(ProjectileAttackPhase.Aiming, input.Tick(false, true, false, .3));
            Assert.False(cooldown.IsReady(1.4999));
            Assert.AreEqual(ProjectileAttackPhase.Fire, input.Tick(false, false, true, 1.5));
            Assert.True(cooldown.IsReady(1.5));
        }

        [Test]
        public void GrenadeAimVerticalSpeedContributesToLaunch()
        {
            var weapon = new WorldWeaponDefinition { Range = 8, GrenadeVerticalSpeed = 6 };
            var level = NetworkProjectileMotor.InitialVelocity(Vector3.zero, Vector3.forward, 6, weapon);
            var down = NetworkProjectileMotor.InitialVelocity(Vector3.zero, Vector3.forward + Vector3.down, 6, weapon);
            Assert.That(down.y, Is.LessThan(level.y));
            Assert.That(NetworkProjectileMotor.GrenadePosition(Vector3.zero, down, .5f).y,
                Is.LessThan(NetworkProjectileMotor.GrenadePosition(Vector3.zero, level, .5f).y));
        }

        [Test]
        public void GrenadeSweepIgnoresWorldTriggerAndStopsAtSolidFloor()
        {
            var origin = new Vector3(732, 814, -432);
            var floor = new GameObject("Projectile test floor");
            var trigger = new GameObject("Projectile test trigger");
            try
            {
                floor.transform.position = origin;
                var solid = floor.AddComponent<BoxCollider>();
                solid.size = new Vector3(4, .1f, 4);
                trigger.transform.position = origin + Vector3.up;
                trigger.AddComponent<BoxCollider>().isTrigger = true;
                Physics.SyncTransforms();
                Assert.That(NetworkProjectileMotor.Trace(origin + Vector3.up * 2, origin + Vector3.down * 2, new RaycastHit[8],
                    out var hit, NetworkProjectileMotor.GrenadeCollisionRadius), Is.True);
                Assert.That(hit.collider, Is.EqualTo(solid));
                Assert.That(hit.distance, Is.EqualTo(1.75f).Within(.001f));
            }
            finally
            {
                Object.DestroyImmediate(trigger);
                Object.DestroyImmediate(floor);
            }
        }
    }
}
