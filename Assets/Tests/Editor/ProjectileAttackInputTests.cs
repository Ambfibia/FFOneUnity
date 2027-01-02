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
        public void RunningGrenadePreviewFiltersSmallJitterWithoutDelayingTargetChanges()
        {
            var start = Vector3.forward;
            var jitter = new Vector3(.003f, 0, 1).normalized;
            var turn = Quaternion.Euler(0, 20, 0) * start;
            Assert.AreEqual(jitter, GrenadeAimArc.SteadyDirection(default, jitter, 1f / 60));
            var first = GrenadeAimArc.SteadyDirection(start, jitter, 1f / 60);
            Assert.That(first.x, Is.GreaterThan(0).And.LessThan(jitter.x * .5f));
            Assert.That(first.magnitude, Is.EqualTo(1).Within(.00001f));
            Assert.AreEqual(turn, GrenadeAimArc.SteadyDirection(first, turn, 1f / 60));
            var second = GrenadeAimArc.SteadyDirection(first, jitter, 1f / 60);
            Assert.That(Vector3.Distance(second, GrenadeAimArc.SteadyDirection(start, jitter, 1f / 30)), Is.LessThan(.00001f));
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

        [TestCase(0f)]
        [TestCase(.2f)]
        public void ProjectileTraceGrowsPastFullBufferAndReusesItForShorterCasts(float radius)
        {
            var origin = new Vector3(732, 814, -432);
            var obstacles = new GameObject("Projectile trace");
            try
            {
                obstacles.transform.position = origin;
                BoxCollider Add(float distance, bool trigger)
                {
                    var obstacle = obstacles.AddComponent<BoxCollider>();
                    obstacle.center = Vector3.forward * distance;
                    obstacle.isTrigger = trigger;
                    return obstacle;
                }

                for (int i = 1; i <= 32; i++) Add(i, true);
                Add(38, false);
                var first = Add(34, false);
                Physics.SyncTransforms();

                var hits = new WorldCastBuffer();
                Assert.True(NetworkProjectileMotor.Trace(origin, origin + Vector3.forward * 40, hits, out var hit, radius));
                Assert.AreEqual(first, hit.collider);
                Assert.That(hit.distance, Is.EqualTo(33.5f - radius).Within(.001f));
                Assert.False(NetworkProjectileMotor.Trace(origin, origin + Vector3.forward * 10, hits, out _, radius));
            }
            finally
            {
                Object.DestroyImmediate(obstacles);
            }
        }

        [Test]
        public void CastBufferRespectsPerQueryLayerMasks()
        {
            var origin = new Vector3(732, 814, -432);
            var obstacle = new GameObject("Layer filter") { layer = 31 };
            try
            {
                obstacle.transform.position = origin + Vector3.forward * 2;
                obstacle.AddComponent<BoxCollider>();
                Physics.SyncTransforms();
                var hits = new WorldCastBuffer();
                var ray = new Ray(origin, Vector3.forward);
                Assert.Zero(hits.Ray(ray, 4, QueryTriggerInteraction.Ignore).Length);
                Assert.Zero(hits.Sphere(origin, .1f, Vector3.forward, 4).Length);
                Assert.AreEqual(1, hits.Ray(ray, 4, QueryTriggerInteraction.Ignore, layers: ~0).Length);
                Assert.AreEqual(1, hits.Sphere(origin, .1f, Vector3.forward, 4, layers: ~0).Length);

                obstacle.layer = LayerMask.NameToLayer("Ignore Raycast");
                Physics.SyncTransforms();
                Assert.AreEqual(1, hits.Ray(ray, 4, QueryTriggerInteraction.Ignore).Length);
                Assert.Zero(hits.Ray(ray, 4, QueryTriggerInteraction.Ignore, layers: Physics.DefaultRaycastLayers).Length);
            }
            finally
            {
                Object.DestroyImmediate(obstacle);
            }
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
                Assert.That(NetworkProjectileMotor.Trace(origin + Vector3.up * 2, origin + Vector3.down * 2, new WorldCastBuffer(),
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
