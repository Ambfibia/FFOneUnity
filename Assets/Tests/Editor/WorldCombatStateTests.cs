using System.Linq;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class WorldCombatStateTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public void DisposingGrenadeAimReleasesTheCopiedStripAndMaterial(bool destroyParent)
        {
            var owner = new GameObject("Grenade aim fixture");
            try
            {
                if (destroyParent) owner.SetActive(false);
                Material paint;
                Texture strip;
                using (var arc = new GrenadeAimArc(owner.transform))
                {
                    var line = owner.GetComponentInChildren<LineRenderer>(true);
                    paint = line.sharedMaterial;
                    strip = paint.mainTexture;
                    Assert.True(paint && strip);
                    if (destroyParent)
                    {
                        Object.DestroyImmediate(owner);
                        Assert.False(paint);
                        Assert.False(strip);
                    }
                }
                Assert.False(paint);
                Assert.False(strip);
                if (owner) Assert.Zero(owner.transform.childCount);
            }
            finally { if (owner) Object.DestroyImmediate(owner); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DestroyingAThrownGrenadeReleasesOnlyItsClonedPaint(bool inactive)
        {
            var item = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var shot = new GameObject("Grenade fixture");
            try
            {
                var renderer = item.GetComponent<Renderer>();
                var original = Content.GeneratedRenderResources.For(item).Own(new Material(renderer.sharedMaterial));
                renderer.sharedMaterial = original;
                var mesh = item.GetComponent<MeshFilter>().sharedMesh;
                var motor = shot.AddComponent<NetworkProjectileMotor>();
                var weapon = WorldWeaponCatalog.Load().Find(23);
                motor.Initialize(Vector3.zero, Vector3.forward, 6, weapon, weapon.Bullet(false), null, null, null);
                if (inactive) shot.SetActive(false);
                motor.SetThrownModel(item);
                motor.SetThrownModel(item);
                var copy = shot.GetComponentsInChildren<MeshFilter>(true).Single(f => f.sharedMesh == mesh);
                var paint = copy.GetComponent<Renderer>().sharedMaterial;
                Assert.True(paint && paint != original);

                shot.SetActive(false);
                if (inactive) Object.DestroyImmediate(copy.gameObject);
                else Object.DestroyImmediate(shot);
                Assert.False(paint);
                Assert.True(original);
                Assert.AreSame(original, item.GetComponent<Renderer>().sharedMaterial);
            }
            finally
            {
                if (shot) Object.DestroyImmediate(shot);
                Object.DestroyImmediate(item);
            }
        }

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
