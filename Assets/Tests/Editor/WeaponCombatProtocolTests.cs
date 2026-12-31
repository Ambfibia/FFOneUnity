using System;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class WeaponCombatProtocolTests
    {
        [TestCase("mob_almonster", "melee1", .25f, "audio/sfx/creatures/almonster/melee1")]
        [TestCase("mob_anispingtus", "melee1", .1f, "audio/sfx/creatures/anispingtus_cc/melee1_1|audio/sfx/creatures/anispingtus_cc/melee1_2")]
        [TestCase("mob_anispingtus", "melee1 (Once)", .1f, "audio/sfx/creatures/anispingtus_cc/melee1_1|audio/sfx/creatures/anispingtus_cc/melee1_2")]
        [TestCase("fusion_bubbles", "stand1 (Loop)", .25f, "audio/voice/en/fusionbubbles/stand1")]
        [TestCase("mob_almonster", "death", .25f, "audio/sfx/creatures/almonster/death")]
        [TestCase("mob_almonster", "death (Once)", .25f, "audio/sfx/creatures/almonster/death")]
        [TestCase("mob_weeper", "corruptak", .1f, "audio/sfx/creatures/weeper/corruptak_1|audio/sfx/creatures/weeper/corruptak_2|audio/sfx/creatures/weeper/corruptak_3")]
        [TestCase("mob_weeper", "death", .1f, "audio/sfx/creatures/weeper/death")]
        public void MobSoundsUseOriginalClipTimeAndVariantBank(string controller, string motion, float at, string address)
        {
            var clip = new AnimationClip { name = motion };
            try
            {
                var catalog = ContentAssets.Load<NpcAnimationCues>(NpcAnimationCues.Catalog);
                var cues = catalog.ForMotion(controller, NativeNpcAnimator.MotionName(clip));
                var sound = cues.Single(e => e.functionName == nameof(NativeNpcAnimator.FFOneNpcSound));
                Assert.That(sound.time, Is.EqualTo(at).Within(.00001f));
                Assert.That(sound.stringParameter, Is.EqualTo(address));
                foreach (var cue in address.Split('|')) Assert.IsTrue(ContentAssets.Load<AudioClip>(cue), cue);
            }
            finally { UnityEngine.Object.DestroyImmediate(clip); }
        }

        [Test]
        public void FusionSkillRetainsBothItsVoiceAndParticleEvent()
        {
            var catalog = ContentAssets.Load<NpcAnimationCues>(NpcAnimationCues.Catalog);
            var events = catalog.ForMotion("fusion_bubbles", "corruptak");
            var effect = events.Single(e => e.functionName == nameof(NativeNpcAnimator.FFOneParticleEffect));
            Assert.That(effect.stringParameter, Is.EqualTo("545"));
            Assert.That(effect.time, Is.EqualTo(.25f));
            Assert.That(events.Single(e => e.functionName == nameof(NativeNpcAnimator.FFOneNpcSound)).time, Is.EqualTo(effect.time));
        }

        [Test]
        public void FuselordAttackRetainsBothEffectsAtTheSameAttachment()
        {
            var catalog = ContentAssets.Load<NpcAnimationCues>(NpcAnimationCues.Catalog);
            var attached = catalog.ForMotion("mob_fuselord", "corruptak")
                .Where(e => e.functionName == nameof(NativeNpcAnimator.FFOneAttachedEffect));
            Assert.That(attached.Select(e => (e.time, e.stringParameter)),
                Is.EqualTo(new[] { (.1f, "690:tag05"), (.1f, "692:tag05") }));
        }

        [TestCase(66, .3f, 17, 653)]
        [TestCase(106, .3f, 0, 653)]
        [TestCase(108, .2f, 17, 653)]
        [TestCase(118, .2f, 729, 503)]
        public void NpcAttackUsesOneWindUpThenTheOriginalFlightAndImpact(int id, float delay, int flight, int impact)
        {
            var bullet = WorldWeaponCatalog.Load().Bullet(id);
            Assert.That(bullet.NpcWindUp, Is.EqualTo(delay).Within(.00001f));
            Assert.That(bullet.Particle, Is.EqualTo(flight));
            Assert.That(bullet.Impact, Is.EqualTo(impact));
            if (flight > 0) Assert.IsTrue(EffectPrefabs.Load(EffectPrefabs.Resource(flight, true)));
            Assert.IsTrue(EffectPrefabs.Load(EffectPrefabs.Resource(impact)));
        }

        [Test]
        public void DirectAttackCarriesOnePrimaryAndTwoDistinctSecondaryNpcIds()
        {
            var request = ProtocolGameplay.AttackPayload(new[] { 55, 43, 18 });
            Assert.That(request.Length, Is.EqualTo(16));
            CollectionAssert.AreEqual(new[] { 3, 55, 43, 18 },
                Enumerable.Range(0, 4).Select(i => ProtocolGameplay.I(request, i * 4)));
            Assert.Throws<ArgumentException>(() => ProtocolGameplay.AttackPayload(new[] { 55, 43, 55 }));
            Assert.Throws<ArgumentException>(() => ProtocolGameplay.AttackPayload(new[] { 55, 43, 18, 79 }));
        }

        [Test]
        public void WeaponCooldownStartsAtDispatchAndKeepsTheLocalMissCycle()
        {
            var cooldown = new WeaponAttackCooldown();
            const double sent = 324.037;
            cooldown.StartWrite(Task.CompletedTask, sent, .8).GetAwaiter().GetResult();
            Assert.IsFalse(cooldown.IsReady(324.8));
            Assert.IsTrue(cooldown.IsReady(sent + .8));
            cooldown.Start(325, 1);
            Assert.IsFalse(cooldown.IsReady(325.999));
            Assert.IsTrue(cooldown.IsReady(326));
        }

        [Test]
        public async Task RetiredWeaponWriteCannotExtendTheNextWorldCooldown()
        {
            var cooldown = new WeaponAttackCooldown();
            var queued = new TaskCompletionSource<bool>();
            var writing = cooldown.StartWrite(queued.Task, 10, .8);
            Assert.IsFalse(cooldown.IsReady(12));
            cooldown.Reset();
            Assert.IsTrue(cooldown.IsReady(0));
            cooldown.Start(1, 1);
            queued.SetResult(true);
            await writing;
            Assert.AreEqual(2, cooldown.ReadyAt);
        }

        static void I(byte[] p, int offset, int value) => Protocol0104.Write32(p, offset, value);
        static ProtocolFrame Fire(bool rocket, bool own, bool charged = true)
        {
            var p = new byte[rocket ? (own ? 56 : 48) : (own ? 44 : 36)];
            I(p, 0, own ? 0 : 51); int slot = rocket ? 28 : 16, to = rocket ? 16 : 4;
            if (rocket) { I(p, 4, 100); I(p, 8, 200); I(p, 12, 300); }
            I(p, to, 400); I(p, to + 4, 500); I(p, to + 8, 600);
            p[slot] = 2; I(p, slot + 8, rocket ? 781 : 1); I(p, slot + 12, charged ? 1 : 0);
            if (own) I(p, slot + 16, 750);
            return new ProtocolFrame(rocket ? (own ? ProtocolProjectiles.RocketSuccess : ProtocolProjectiles.RocketPeer) : (own ? ProtocolProjectiles.GrenadeSuccess : ProtocolProjectiles.GrenadePeer), p);
        }
        [Test] public void RocketGrenadeAcknowledgementsAndInterestBroadcastsKeepNativeOffsetsAndCharge()
        {
            foreach (bool rocket in new[] { true, false }) foreach (bool own in new[] { true, false }) foreach (bool charged in new[] { true, false })
            {
                Assert.IsTrue(ProtocolProjectiles.TryDecode(Fire(rocket, own, charged), out var p));
                Assert.AreEqual(ProjectilePhase.Fire, p.Phase); Assert.AreEqual(rocket ? 5 : 6, p.Mode); Assert.AreEqual(2, p.Slot);
                Assert.AreEqual(own, p.Own); Assert.AreEqual(charged, p.Charged); Assert.AreEqual(own ? 0 : 51, p.PlayerId);
                Assert.AreEqual(400, p.ToX); Assert.AreEqual(500, p.ToY); Assert.AreEqual(600, p.ToZ);
                Assert.AreEqual(own ? 750 : (int?)null, p.WeaponBattery); Assert.AreEqual(rocket, p.HasStart);
            }
        }
        [TestCase(true, 1)]
        [TestCase(false, 22)]
        public void FireRejectsAnItemIdInPlaceOfTheNativeFamilyMarker(bool rocket, int invalidMarker)
        {
            var frame = Fire(rocket, true);
            I(frame.Payload, (rocket ? 28 : 16) + 8, invalidMarker);
            Assert.Throws<ProtocolException>(() => ProtocolProjectiles.TryDecode(frame, out _));
        }
        [TestCase(ProtocolProjectiles.RocketDetonate, 781, 5)]
        [TestCase(ProtocolProjectiles.GrenadeDetonate, 781, 5)]
        [TestCase(ProtocolProjectiles.GrenadeDetonate, 1, 6)]
        public void SharedNativeImpactPreservesTheBulletFamily(uint packet, int marker, int mode)
        {
            var payload = new byte[24]; I(payload, 0, 51); I(payload, 12, marker);
            Assert.IsTrue(ProtocolProjectiles.TryDecode(new ProtocolFrame(packet, payload), out var result));
            Assert.AreEqual(ProjectilePhase.Hit, result.Phase);
            Assert.AreEqual(marker, result.WeaponId); Assert.AreEqual(mode, result.Mode);
        }
        [Test] public void NativeImpactHasBulletPrefixAndAuthoritativeTwentyFourByteResults()
        {
            var p = new byte[48]; I(p, 0, 51); p[4] = 2; I(p, 12, 781); I(p, 16, 1); I(p, 20, 1);
            I(p, 24, 4); I(p, 28, 12); I(p, 36, 75); I(p, 40, 275);
            var frame = new ProtocolFrame(ProtocolProjectiles.RocketDetonate, p);
            Assert.IsTrue(ProtocolGameplay.TryCombat(frame, out var combat)); Assert.AreEqual(51, combat.AttackerId);
            Assert.AreEqual(1, combat.Hits.Count); Assert.AreEqual(WorldEntityKind.Npc, combat.Hits[0].Kind);
            Assert.AreEqual(12, combat.Hits[0].Id); Assert.AreEqual(75, combat.Hits[0].Damage); Assert.AreEqual(275, combat.Hits[0].Hp);
            Assert.IsNull(combat.WeaponBattery);
        }
        [Test] public void RequestsPreserveEightByteTargetsAndRejectMalformedCountsIdentitiesAndFrames()
        {
            var chars = ProtocolGameplay.CharacterAttackPayload(new[] { (WorldEntityKind.Player, 51), (WorldEntityKind.Npc, 51) });
            Assert.AreEqual(20, chars.Length); Assert.AreEqual(51, Protocol0104.Read32(chars, 4)); Assert.AreEqual(1, Protocol0104.Read32(chars, 8));
            Assert.AreEqual(51, Protocol0104.Read32(chars, 12)); Assert.AreEqual(4, Protocol0104.Read32(chars, 16));
            var hit = ProtocolProjectiles.Hit(2, 100, 200, 300, new[] { 51, 52 });
            Assert.AreEqual(36, hit.Length); Assert.AreEqual(51, Protocol0104.Read32(hit, 20)); Assert.AreEqual(0, Protocol0104.Read32(hit, 24));
            Assert.Throws<ArgumentException>(() => ProtocolProjectiles.Hit(3, 0, 0, 0, Array.Empty<int>()));
            Assert.Throws<ArgumentException>(() => ProtocolProjectiles.Hit(0, 0, 0, 0, new[] { 51, 51 }));
            Assert.Throws<ArgumentException>(() => ProtocolGameplay.CharacterAttackPayload(new[] { (WorldEntityKind.Player, 51), (WorldEntityKind.Player, 51) }));
            Assert.AreEqual(28, ProtocolProjectiles.Fire(5, 1, 2, 3, 4, 5, 6).Length); Assert.AreEqual(16, ProtocolProjectiles.Fire(6, 1, 2, 3, 4, 5, 6).Length);
            foreach (bool rocket in new[] { true, false }) foreach (bool own in new[] { true, false })
            {
                var original = Fire(rocket, own);
                Assert.Throws<ProtocolException>(() => ProtocolProjectiles.TryDecode(new ProtocolFrame(original.PacketType, original.Payload.Take(original.Payload.Length - 1).ToArray()), out _));
                Assert.Throws<ProtocolException>(() => ProtocolProjectiles.TryDecode(new ProtocolFrame(original.PacketType, original.Payload.Concat(new byte[4]).ToArray()), out _));
                var invalid = (byte[])original.Payload.Clone(); invalid[rocket ? 28 : 16] = 255;
                Assert.Throws<ProtocolException>(() => ProtocolProjectiles.TryDecode(new ProtocolFrame(original.PacketType, invalid), out _));
            }
        }
        [Test] public void AllAcceptedWeaponFamiliesAndProjectileEffectsResolveWithoutSubstitution()
        {
            var catalog = WorldWeaponCatalog.Load(); var weapons = catalog.Weapons.ToArray();
            Assert.AreEqual(839, weapons.Length); CollectionAssert.AreEqual(new[] { 215, 178, 239, 79, 74, 54 }, Enumerable.Range(1, 6).Select(mode => weapons.Count(w => w.Mode == mode)).ToArray());
            var projectiles = weapons.Where(w => w.Projectile).ToArray(); Assert.AreEqual(128, projectiles.Length);
            var ids = projectiles.SelectMany(w => new[] { w.Effect, w.BoostedEffect }).Distinct().OrderBy(id => id).ToArray();
            CollectionAssert.AreEqual(new[] { 68, 69, 72, 135, 149, 150, 160, 161, 162, 163, 164 }, ids);
            foreach (var weapon in projectiles) { Assert.Greater(weapon.Range, 0); Assert.Greater(weapon.Radius, 0); Assert.Greater(weapon.Duration, 0); Assert.IsNotNull(catalog.Bullet(weapon.Effect)); Assert.IsNotNull(catalog.Bullet(weapon.BoostedEffect)); }
            Assert.AreEqual(1.4f, catalog.Find(781).Duration, .00001f); Assert.AreEqual(2.5f, catalog.Find(1).Duration, .00001f); Assert.AreEqual(6, catalog.Find(1).GrenadeVerticalSpeed);
            foreach (int id in ids) foreach (bool impact in new[] { false, true })
            {
                var bullet = catalog.Bullet(id); int effect = impact ? bullet.Impact : bullet.Particle;
                string cue = bullet.ImpactSound.Trim(' ', '\'', '"');
                if (cue.Length > 0) Assert.IsTrue(ContentAssets.Load<AudioClip>("audio/sfx/combat/" + cue.Replace('-', '_').ToLowerInvariant()), "Original impact cue " + cue);
                var parent = new GameObject("Weapon effect contract " + id); GameObject spawned = null;
                try {
                    spawned = NativeCombatEffect.Spawn(parent.transform, effect, 1f, !impact, null, -1f);
                    Assert.IsTrue(spawned); Assert.Greater(spawned.GetComponentsInChildren<Renderer>(true).Length, 0, "Original bullet " + id + " effect " + effect);
                }
                finally { UnityEngine.Object.DestroyImmediate(parent); }
            }
        }
        [Test]
        public void MegaAttackImpactResolvesItsPublishedOggPath()
        {
            const string cue = "audio/sfx/combat/megaattackareahittype.ogg";
            Assert.IsTrue(ContentAssets.Load<AudioClip>(NativeCombatEffect.CombatAudioAddress(cue)));
        }

        [Test] public void AllWeaponAttackSoundVariantsResolveForBothChargeStates()
        {
            var catalog = WorldWeaponCatalog.Load();
            foreach (var weapon in catalog.Weapons)
            {
                Assert.IsNotEmpty(weapon.Sounds(false), "Normal attack cue for item " + weapon.Id);
                Assert.IsNotEmpty(weapon.Sounds(true), "Charged attack cue for item " + weapon.Id);
            }
            var cues = catalog.Weapons.SelectMany(weapon => weapon.Sounds(false).Concat(weapon.Sounds(true))).Distinct();
            foreach (string cue in cues)
                Assert.IsTrue(ContentAssets.Load<AudioClip>(NativeCombatEffect.CombatAudioAddress(cue)), "Published attack cue " + cue);

            var training = catalog.Find(328);
            var normal = catalog.Bullet(training.Effect);
            var boosted = catalog.Bullet(training.BoostedEffect);
            Assert.AreEqual("Gtag01", normal.FireLink);
            Assert.AreEqual(normal.FireLink, boosted.FireLink);
            Assert.AreEqual(809, normal.Fire);
            Assert.AreEqual(808, normal.Particle);
        }

        [Test]
        public void WeaponEffectsRetainTheirHiddenIntervalAndSourceRoute()
        {
            var catalog = WorldWeaponCatalog.Load();
            Assert.AreEqual(.4f, catalog.Bullet(5).HideTime, .00001f);
            Assert.AreEqual(0, catalog.Bullet(5).Lifetime);
            Assert.AreEqual(.3f, catalog.Bullet(113).HideTime, .00001f);
            Assert.AreEqual(.5f, catalog.Bullet(113).Lifetime, .00001f);
            foreach (int id in Enumerable.Range(357, 5).Append(712))
            {
                var weapon = catalog.Find(id);
                Assert.AreEqual(170, weapon.Effect);
                Assert.AreEqual(171, weapon.BoostedEffect);
                Assert.AreSame(catalog.Bullet(170), weapon.Bullet(false));
                Assert.AreSame(catalog.Bullet(171), weapon.Bullet(true));
            }
            Assert.AreSame(catalog.Bullet(172), catalog.Find(758).Bullet(false));
            Assert.AreSame(catalog.Bullet(172), catalog.Find(758).Bullet(true));
            Assert.AreSame(catalog.Bullet(173), catalog.Find(759).Bullet(false));
            Assert.AreSame(catalog.Bullet(174), catalog.Find(759).Bullet(true));
            Assert.AreSame(catalog.Bullet(191), catalog.Find(808).Bullet(false));
            Assert.AreSame(catalog.Bullet(190), catalog.Find(808).Bullet(true));
            for (int variant = 0; variant < 5; variant++)
            {
                var weapon = catalog.Find(816 + variant);
                Assert.AreSame(catalog.Bullet(197 + 2 * variant), weapon.Bullet(false));
                Assert.AreSame(catalog.Bullet(198 + 2 * variant), weapon.Bullet(true));
            }
        }

        [TestCase(170, 839, 837, 838, 1f, 1f, 1f, "LaserHvyTarget-05")]
        [TestCase(171, 842, 840, 841, 2f, 1f, 2f, "LaserLtTarget-04")]
        [TestCase(172, 849, 847, 848, .5f, .2f, 10f, "ExplosSlimeTarget-02")]
        [TestCase(173, -1, 847, 849, .5f, .2f, 10f, "ExplosSlimeTarget-02")]
        [TestCase(174, -1, 848, 850, .5f, .35f, 12f, "ExplosSlimeTarget-02")]
        [TestCase(190, 813, 873, 778, 1f, 1.65f, 1f, "SonicTarget-02")]
        [TestCase(191, 812, 874, 723, 1f, 1.5f, 1f, "SonicTarget-02")]
        [TestCase(197, 818, 883, 776, 1f, .7f, 1f, "FireTarget-05")]
        [TestCase(198, 818, 884, 504, 1f, .7f, 2f, "FireTarget-05")]
        [TestCase(199, 818, 885, 776, 1f, .7f, 1f, "FireTarget-05")]
        [TestCase(200, 818, 886, 504, 1f, .7f, 2f, "FireTarget-05")]
        [TestCase(201, 818, 887, 776, 1f, .7f, 1f, "FireTarget-05")]
        [TestCase(202, 818, 888, 504, 1f, .7f, 2f, "FireTarget-05")]
        [TestCase(203, 818, 889, 776, 1f, .7f, 1f, "FireTarget-05")]
        [TestCase(204, 818, 890, 504, 1f, .7f, 2f, "FireTarget-05")]
        [TestCase(205, 818, 891, 776, 1f, .7f, 1f, "FireTarget-05")]
        [TestCase(206, 818, 892, 504, 1f, .7f, 2f, "FireTarget-05")]
        public void EmbeddedBulletTableRetainsItsEffectsAndTimings(int id, int fire, int flight, int hit,
            float fireScale, float flightScale, float hitScale, string cue)
        {
            var row = WorldWeaponCatalog.Load().Bullet(id);
            Assert.IsNotNull(row);
            Assert.AreEqual(fire, row.Fire);
            Assert.AreEqual(flight, row.Particle);
            Assert.AreEqual(hit, row.Impact);
            Assert.AreEqual(fireScale, row.FireScale);
            Assert.AreEqual(flightScale, row.Scale);
            Assert.AreEqual(hitScale, row.ImpactScale);
            Assert.AreEqual(id < 172 ? 0f : .1f, row.HideTime);
            Assert.AreEqual(id < 172 ? .3f : .5f, row.Lifetime);
            Assert.AreEqual("Gtag01", row.FireLink);
            Assert.AreEqual("center", row.ImpactLink);
            Assert.AreEqual(cue, row.ImpactSound);
            if (fire > 0) CheckEffect(fire, false);
            CheckEffect(flight, true);
            CheckEffect(hit, false);
        }

        static void CheckEffect(int id, bool projectile)
        {
            string key = EffectPrefabs.Resource(id, projectile);
            var effect = EffectPrefabs.Load(key);
            Assert.IsTrue(effect, key);
            Assert.AreEqual(id, effect.Id);
            if (id is 837 or 840)
            {
                Assert.AreEqual(30, effect.TrailLength);
                Assert.IsTrue(effect.WorldTrailMaterial.mainTexture);
            }
            if (id is 847 or 848)
            {
                int count = id == 847 ? 1 : 3;
                Assert.AreEqual(count, effect.Model.GetComponentsInChildren<MeshRenderer>(true).Length);
                var players = effect.Model.GetComponentsInChildren<Animation>(true);
                Assert.AreEqual(count, players.Length);
                foreach (var player in players) Assert.Greater(player.clip.length, 0f);
            }
            if (id == 849) Assert.AreEqual(4, effect.Emitters.Length);
            if (id == 850) Assert.AreEqual(3, effect.Emitters.Length);
            if (id is 873 or 874)
            {
                Assert.AreEqual(5, effect.Emitters.Length);
                Assert.AreEqual(id == 873 ? 2 : 1, effect.Model.GetComponentsInChildren<MeshRenderer>(true).Length);
                Assert.Greater(effect.Model.GetComponentInChildren<Animation>(true).clip.length, 0f);
            }
            if (id is >= 883 and <= 892)
            {
                bool charged = id % 2 == 0;
                Assert.AreEqual(charged ? 2 : 1, effect.Emitters.Length);
                Assert.AreEqual(charged ? 3 : 1, effect.Model.GetComponentsInChildren<MeshRenderer>(true).Length);
            }
        }

        [Test] public void NativeGrenadeMarkerOneKeepsEveryAcceptedGrenadeVisualAndFlightParameter()
        {
            // OpenFusion Combat.cpp grenadeFire and addBullet preserve native
            // sPCBullet.iID=1, independently of the equipped grenade item ID.
            var catalog = WorldWeaponCatalog.Load(); var native = catalog.Find(1);
            var grenades = catalog.Weapons.Where(w => w.Mode == 6).ToArray();
            Assert.AreEqual(54, grenades.Length); Assert.AreEqual(72, native.Effect); Assert.AreEqual(163, native.BoostedEffect);
            foreach (var grenade in grenades)
            {
                Assert.AreEqual(1.5f, grenade.Delay, .00001f);
                Assert.AreEqual(native.Effect, grenade.Effect, "Original grenade item " + grenade.Id);
                Assert.AreEqual(native.BoostedEffect, grenade.BoostedEffect);
                Assert.AreEqual(native.Range, grenade.Range); Assert.AreEqual(native.Radius, grenade.Radius);
                Assert.AreEqual(native.Duration, grenade.Duration); Assert.AreEqual(native.GrenadeVerticalSpeed, grenade.GrenadeVerticalSpeed);
                Assert.AreEqual(native.Targets, grenade.Targets);
            }
            foreach (bool own in new[] { true, false })
            {
                Assert.IsTrue(ProtocolProjectiles.TryDecode(Fire(false, own), out var frame));
                Assert.AreEqual(6, frame.Mode); Assert.AreEqual(1, frame.WeaponId);
            }
        }
    }
}
