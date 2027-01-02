using System;
using System.Reflection;
using FFOne.Content;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;
namespace FFOne.Tests
{
    public sealed class BuffEffectsTests
    {
        static void I(byte[] p, int o, int v) => Buffer.BlockCopy(BitConverter.GetBytes(v), 0, p, o, 4);
        static void S(byte[] p, int o, short v) => Buffer.BlockCopy(BitConverter.GetBytes(v), 0, p, o, 2);
        static void L(byte[] p, int o, long v) => Buffer.BlockCopy(BitConverter.GetBytes(v), 0, p, o, 8);

        [Test]
        public void RadarAcceptsOnlyACompleteTargetOrAnExplicitReset()
        {
            var session = new GameplayUiSession(_ => null);
            var entry = new WorldEntry { RawLoadData = new byte[2688], PlayerId = 1, Level = 1 };
            session.SetWorld(entry);
            ProtocolFrame Target(params int[] words) => new(ProtocolBuff.RadarTarget, ProtocolTravel.Words(words));
            var frame = Target(72, 300, 500, -100);
            Assert.IsTrue(session.ApplyFrame(frame));
            Assert.That(session.Snapshot.RadarTarget.Value, Is.EqualTo((72, new Vector3(3, -1, 5))));
            var before = session.Snapshot;
            Assert.Throws<ProtocolException>(() => session.ApplyFrame(Target(72, 300, 500)));
            Assert.Throws<ProtocolException>(() => session.ApplyFrame(Target(72, 300, 500, -100, 1)));
            Assert.Throws<ProtocolException>(() => session.ApplyFrame(Target(-1, 300, 500, -100)));
            Assert.Throws<ProtocolException>(() => session.ApplyFrame(Target(0, 0, 0, 1)));
            Assert.AreSame(before, session.Snapshot);
            session.ApplyFrame(Target(72, 700, 500, -100));
            Assert.That(session.Snapshot.RadarTarget.Value.Position.x, Is.EqualTo(7));
            session.ApplyFrame(Target(0, 0, 0, 0));
            Assert.IsNull(session.Snapshot.RadarTarget);
            session.ApplyFrame(frame);
            session.Relocate(7, 300, 500, -100);
            Assert.IsNull(session.Snapshot.RadarTarget);
            session.ApplyFrame(frame);
            session.Clear();
            Assert.IsNull(session.Snapshot.RadarTarget);
            Assert.IsFalse(session.ApplyFrame(frame));
        }

        [Test]
        public void EggAcknowledgementReplaysOnlyItsAlreadyVisibleBuff()
        {
            var root = new GameObject("Nano and E.G.G. buffs");
            try
            {
                var presentation = root.AddComponent<NativeBuffPresentation>();
                var tick = typeof(NativeBuffPresentation).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
                var payload = new byte[8];
                S(payload, 0, 155); // Run
                S(payload, 2, 123); // pack(4) alignment bytes
                I(payload, 4, 1);
                var response = new ProtocolFrame(ProtocolShiny.PickupOk, payload);
                var (skill, id) = ProtocolShiny.PickupReward(response);
                Assert.That(skill, Is.EqualTo(155));
                Assert.That(id, Is.EqualTo(1));

                // An unsolicited success cannot consume an egg or replay a buff.
                var eggs = root.AddComponent<NativeWorldShinies>();
                eggs.Acknowledged(response, _ => Assert.Fail("No outstanding pickup."), (_, _) => Assert.Fail("No outstanding pickup."));
                presentation.ReplayActiveInstant(id);
                Assert.That(root.transform.childCount, Is.Zero);
                const int runAndJump = 1 | (1 << 2);
                presentation.SetCondition(runAndJump, null);
                presentation.ReplayActiveInstant(id);
                tick.Invoke(presentation, null);
                Assert.That(Count(368), Is.EqualTo(1));
                Assert.That(Count(429), Is.EqualTo(1));

                // A pickup matching an active Nano power has no rising condition bit.
                presentation.ReplayActiveInstant(id);
                presentation.SetCondition(runAndJump, null);
                tick.Invoke(presentation, null);
                Assert.That(Count(368), Is.EqualTo(2));
                Assert.That(Count(429), Is.EqualTo(1));
                presentation.SetCondition(1 << 2, null);
                presentation.ReplayActiveInstant(id);
                tick.Invoke(presentation, null);
                Assert.That(Count(368), Is.EqualTo(2));

                int Count(int effect) => Array.FindAll(root.GetComponentsInChildren<NativeCombatEffect>(true),
                    instance => instance.name == "Native combat ES" + effect).Length;
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [Test]
        public void EggPickupWithoutABuffNeverReplaysANanoPower()
        {
            var payload = new byte[8];
            Assert.Zero(ProtocolShiny.PickupReward(new ProtocolFrame(ProtocolShiny.PickupFail, new byte[1])).buff);
            Assert.Zero(ProtocolShiny.PickupReward(new ProtocolFrame(ProtocolShiny.PickupOk, payload)).buff);
            S(payload, 0, 183);
            Assert.That(ProtocolShiny.PickupReward(new ProtocolFrame(ProtocolShiny.PickupOk, payload)), Is.EqualTo((183, 0)));
            I(payload, 4, 26);
            Assert.Throws<ProtocolException>(() => ProtocolShiny.PickupReward(new ProtocolFrame(ProtocolShiny.PickupOk, payload)));
            Assert.Throws<ProtocolException>(() => ProtocolShiny.PickupReward(new ProtocolFrame(ProtocolShiny.PickupOk, new byte[7])));
        }

        [Test]
        public void BuffPresentationSleepsOnlyAfterItsLastConditionIsCleared()
        {
            var root = new GameObject("Buff lifetime");
            try
            {
                var presentation = root.AddComponent<NativeBuffPresentation>();
                var tick = typeof(NativeBuffPresentation).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
                presentation.SetCondition(0, null);
                Assert.IsFalse(presentation.enabled);
                const int condition = 1 << 20; // XDT slot 21 has no visual prefab.
                presentation.SetCondition(condition, null);
                Assert.IsTrue(presentation.enabled);
                tick.Invoke(presentation, null);
                presentation.SetCondition(0, null);
                Assert.IsTrue(presentation.enabled, "The final cleanup tick must run.");
                tick.Invoke(presentation, null);
                Assert.IsFalse(presentation.enabled);
                presentation.SetCondition(condition, null);
                Assert.IsTrue(presentation.enabled);
                presentation.SetCondition(0, null);
                Assert.IsFalse(presentation.enabled, "A condition cancelled before presentation needs no cleanup.");
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [Test]
        public void BuffUpdateUsesNativeOffsetsAndRetainsAuthoritativeFlagsAfterDisplayTimerEnds()
        {
            var p = new byte[44]; I(p, 0, 1); I(p, 4, 1); I(p, 8, 2); L(p, 12, 2000); L(p, 20, 6000); I(p, 32, 230); I(p, 40, 1);
            Assert.That(ProtocolBuff.TryUpdate(new ProtocolFrame(ProtocolBuff.Update, p), out var update), Is.True);
            var state = new BuffState(); state.Apply(update, 10);
            Assert.That(state.Value(1), Is.EqualTo(230)); Assert.That(state.RemainingSeconds(1, 11), Is.EqualTo(1));
            Assert.That(state.RemainingSeconds(1, 13), Is.Zero); Assert.That(state.Has(1), Is.True);
            I(p, 4, 2); I(p, 40, 0); ProtocolBuff.TryUpdate(new ProtocolFrame(ProtocolBuff.Update, p), out update); state.Apply(update, 14);
            Assert.That(state.Has(1), Is.False); Assert.That(state.Value(1), Is.Zero);
        }
        [Test]
        public void MalformedBuffDoesNotMutateLiveState()
        {
            var state = new BuffState(); state.SetCondition(1);
            var p = new byte[44]; I(p, 0, 26); I(p, 4, 1); I(p, 8, 1);
            Assert.Throws<ProtocolException>(() => { ProtocolBuff.TryUpdate(new ProtocolFrame(ProtocolBuff.Update, p), out var update); state.Apply(update, 0); });
            Assert.That(state.Condition, Is.EqualTo(1));
            Assert.Throws<ProtocolException>(() => ProtocolBuff.TryUpdate(new ProtocolFrame(ProtocolBuff.Update, new byte[45]), out _));
        }
        [Test]
        public void ActiveNanoConditionAppliesOnlyToTheNamedPlayer()
        {
            var payload = new byte[20];
            I(payload, 0, 9);
            I(payload, 12, 1 << 7);
            I(payload, 16, 1);
            var frame = new ProtocolFrame(ProtocolGameplay.NanoActiveBroadcast, payload);
            Assert.That(ProtocolBuff.TryNanoCondition(frame, 8, out _), Is.False);
            Assert.That(ProtocolBuff.TryNanoCondition(frame, 9, out int condition), Is.True);
            Assert.That(condition, Is.EqualTo(1 << 7));
        }
        [TestCase(1)]
        [TestCase(BuffState.EggSource)]
        public void RunPowerOnlyAcceleratesTheRunningPartOfMovement(int source)
        {
            var player = new GameObject("Run power");
            try
            {
                var world = player.AddComponent<NetworkWorldController>();
                world.Buffs.Apply(new BuffUpdate { Id = 1, Source = source, Operation = 1, Condition = 1, Value = 230 }, 0);

                float Speed(float forward, bool alt = false)
                {
                    var gait = NativePlayerMotor.Gait(0, forward, alt);
                    return world.GroundSpeed(forward, gait.runBlend) * gait.walkScale;
                }

                float walk = NativePlayerMotor.WalkSpeed;
                Assert.That(Speed(1, true), Is.EqualTo(walk));
                Assert.That(Speed(-1, true), Is.EqualTo(walk));
                Assert.That(Speed(.25f), Is.EqualTo(walk * .5f).Within(.0001f));
                Assert.That(Speed(.6f), Is.EqualTo(walk));
                Assert.That(Speed(.7f), Is.EqualTo(walk));
                Assert.That(Speed(.85f), Is.EqualTo((walk + 10.3f) * .5f).Within(.0001f));
                Assert.That(Speed(1), Is.EqualTo(10.3f).Within(.0001f));
                Assert.That(Speed(-1), Is.EqualTo(6.3f).Within(.0001f));

                world.ApplyChatMovementValue(6, 1200);
                Assert.That(Speed(1, true), Is.EqualTo(walk));
                Assert.That(Speed(1), Is.EqualTo(14.3f).Within(.0001f));
                world.Buffs.Apply(new BuffUpdate { Id = 8, Operation = 1, Condition = 1 | (1 << 7), Value = 50 }, 0);
                Assert.That(Speed(1, true), Is.EqualTo(walk - .5f).Within(.0001f));
                Assert.That(Speed(1), Is.EqualTo(13.8f).Within(.0001f));
                world.Buffs.SetCondition(1 | (1 << 9));
                Assert.Zero(Speed(1, true));
                Assert.Zero(Speed(1));
            }
            finally { UnityEngine.Object.DestroyImmediate(player); }
        }

        [Test]
        public void MountedStunStillBlocksMovementWithoutTakingOverTheRiderPose()
        {
            var root = new GameObject("Mounted stun");
            try
            {
                var world = root.AddComponent<NetworkWorldController>();
                const int stun = 1 << 9, sleep = 1 << 10;
                world.Buffs.SetCondition(stun);
                Assert.True(world.BuffMovementBlocked);
                Assert.Zero(world.GroundSpeed(1));
                Assert.False(NativeBuffPresentation.OverridesLocomotion(stun, true));
                Assert.True(NativeBuffPresentation.OverridesLocomotion(stun, false));
                Assert.True(NativeBuffPresentation.OverridesLocomotion(stun | sleep, true));
                world.Buffs.SetCondition(0);
                Assert.False(world.BuffMovementBlocked);
                Assert.That(world.GroundSpeed(1), Is.GreaterThan(0));
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [Test]
        public void SnareConditionSlowsImmediatelyThenUsesExplicitValueAndClears()
        {
            var player = new GameObject("Snare test");
            try
            {
                var world = player.AddComponent<NetworkWorldController>();
                var buffs = new BuffState();
                world.SetBuffState(buffs);
                Assert.That(world.BuffGroundSpeed(6), Is.EqualTo(6));
                buffs.SetCondition(1 << 7);
                Assert.That(world.BuffGroundSpeed(6), Is.EqualTo(3));
                buffs.Apply(new BuffUpdate { Id = 8, Operation = 1, Condition = 1 << 7, Value = 250 }, 0);
                Assert.That(world.BuffGroundSpeed(6), Is.EqualTo(3.5f));
                buffs.SetCondition(0);
                Assert.That(world.BuffGroundSpeed(6), Is.EqualTo(6));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(player);
            }
        }
        [Test]
        public void InfectionTickCarriesProtectedNegativeDamageAndAuthoritativeHpStaminaCondition()
        {
            var p = new byte[44]; I(p, 0, 1); I(p, 4, 9); S(p, 8, 17); I(p, 12, 1); I(p, 16, 9); I(p, 20, 1); I(p, 24, -2); I(p, 28, 123); S(p, 32, 0); I(p, 36, 1); I(p, 40, 1 << 16);
            var tick = new ProtocolFrame(ProtocolBuff.Tick, p);
            Assert.That(ProtocolBuff.TryEffects(tick, out var effects), Is.True);
            Assert.That(ProtocolBuff.IsInfectionTick(tick, 9), Is.True);
            Assert.That(ProtocolBuff.IsInfectionTick(tick, 10), Is.False);
            Assert.That(ProtocolBuff.IsInfectionTick(new ProtocolFrame(ProtocolBuff.Timeout, new byte[12]), 9), Is.False);
            Assert.That(effects[0].Hp, Is.EqualTo(123)); Assert.That(effects[0].NanoStamina, Is.Zero);
            Assert.That(effects[0].NanoDeactivated, Is.True); Assert.That(effects[0].Condition, Is.EqualTo(1 << 16));
            I(p, 16, 10); Assert.Throws<ProtocolException>(() => ProtocolBuff.TryEffects(new ProtocolFrame(ProtocolBuff.Tick, p), out _));
        }
        [Test]
        public void NpcConditionRoundTripsEntryAndAuthoritativeTimeout()
        {
            var session = new WorldEntitySession(1); var entry = new byte[36]; I(entry, 0, 77); I(entry, 4, 59); I(entry, 8, 100); I(entry, 12, 1 << 9);
            session.Apply(new ProtocolFrame(ProtocolWorld.NpcEnter, entry)); Assert.That(session.TryGet(WorldEntityKind.Npc, 77, out var npc), Is.True);
            Assert.That(npc.ConditionFlags, Is.EqualTo(1 << 9));
            var timeout = new byte[12]; I(timeout, 0, 4); I(timeout, 4, 77); session.Apply(new ProtocolFrame(ProtocolBuff.Timeout, timeout));
            session.TryGet(WorldEntityKind.Npc, 77, out npc); Assert.That(npc.ConditionFlags, Is.Zero);
        }
        [Test]
        public void LeechDecodesDistinctCasterHealAndTargetDamage()
        {
            var p = new byte[72]; I(p, 0, 1); S(p, 6, 24); S(p, 24, 8); S(p, 26, 150); I(p, 28, 30); I(p, 32, 1);
            I(p, 36, 1); I(p, 40, 1); I(p, 44, 4); I(p, 48, 200);
            I(p, 52, 4); I(p, 56, 77); I(p, 64, 8); I(p, 68, 100);
            ProtocolNanoSkill.TryDecode(new ProtocolFrame(ProtocolNanoSkill.Success, p), out var result);
            Assert.That(result.Effects.Count, Is.EqualTo(2)); Assert.That(result.Effects[0].Id, Is.EqualTo(1)); Assert.That(result.Effects[0].Hp, Is.EqualTo(200));
            Assert.That(result.Effects[1].Kind, Is.EqualTo(WorldEntityKind.Npc)); Assert.That(result.Effects[1].Id, Is.EqualTo(77)); Assert.That(result.Effects[1].Hp, Is.EqualTo(100));
        }
        [Test]
        public void TreasureDetectorReadsActualShinyInterestAndRejectsPartialOrRepeatedPages()
        {
            var p = new byte[28]; I(p, 0, 1); I(p, 4, 81); I(p, 8, 45); I(p, 12, 149); I(p, 16, 1000); I(p, 20, 2000); I(p, 24, 3000);
            Assert.That(ProtocolShiny.TryDecode(new ProtocolFrame(ProtocolShiny.Around, p), out var values), Is.True);
            Assert.That(values.Count, Is.EqualTo(1)); Assert.That(values[0].Id, Is.EqualTo(81)); Assert.That(values[0].Map, Is.EqualTo(149));
            Assert.That((values[0].X, values[0].Y, values[0].Z), Is.EqualTo((1000, 2000, 3000)));
            Assert.False(GameplayUiController.TryShinyMarker(values[0], 149, Vector3.zero, out _));
            Assert.True(GameplayUiController.TryDetectorMarker(values[0], 149, Vector3.zero, 8, out var offset));
            Assert.AreEqual(new Vector2(10, -20) * (148f / 256), offset);
            Assert.False(GameplayUiController.TryDetectorMarker(values[0], 149, new Vector3(138, 0, 20), 8, out _));
            Assert.False(GameplayUiController.TryDetectorMarker(values[0], 0, Vector3.zero, 8, out _));
            var leave = new byte[4]; I(leave, 0, 81); ProtocolShiny.TryDecode(new ProtocolFrame(ProtocolShiny.Leave, leave), out values);
            Assert.That(values[0].Removed, Is.True); Assert.That(values[0].Id, Is.EqualTo(81));
            Assert.False(GameplayUiController.TryShinyMarker(values[0], 0, Vector3.zero, out _));
            Assert.False(GameplayUiController.TryDetectorMarker(values[0], 0, Vector3.zero, 8, out _));
            I(p, 0, 2); Assert.Throws<ProtocolException>(() => ProtocolShiny.TryDecode(new ProtocolFrame(ProtocolShiny.Around, p), out _));
            var duplicate = new byte[52]; Buffer.BlockCopy(p, 0, duplicate, 0, 28); Buffer.BlockCopy(p, 4, duplicate, 28, 24);
            Assert.Throws<ProtocolException>(() => ProtocolShiny.TryDecode(new ProtocolFrame(ProtocolShiny.Around, duplicate), out _));
        }

        [Test]
        public void WhiteCocoEggUsesTheAuthoredSkinnedMeshAndBilingualAdminEntry()
        {
            var definition = NativeWorldShinies.Find(141);
            Assert.IsNotNull(definition);
            Assert.IsTrue(definition.TreasureOnly);
            Assert.AreEqual(NativeWorldShinies.Find(139).Resource, definition.Resource);
            var prefab = NativeModelAssets.Load(definition.Resource);
            Assert.IsNotNull(prefab);
            var instance = UnityEngine.Object.Instantiate(prefab);
            try
            {
                var renderer = instance.GetComponentInChildren<SkinnedMeshRenderer>(true);
                Assert.IsNotNull(renderer.sharedMesh);
                Assert.IsNotNull(instance.GetComponent<WorldTrigger>());
                var material = renderer.sharedMaterial;
                var green = material.GetTexture("_MainTex");
                Assert.AreEqual("shineni_d", green.name);
                NativeWorldShinies.ApplyShell(instance, 141);
                var shell = new MaterialPropertyBlock();
                renderer.GetPropertyBlock(shell);
                Assert.AreSame(Texture2D.whiteTexture, shell.GetTexture("_MainTex"));
                Assert.AreSame(green, renderer.sharedMaterial.GetTexture("_MainTex"));
                Assert.AreEqual(Color.white, instance.GetComponentInChildren<Light>(true).color);
                Assert.AreNotEqual(Color.white, prefab.GetComponentInChildren<Light>(true).color);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(instance);
            }
            var ru = new GameplayUiController.AdminNpcEntry(141, "ru");
            var en = new GameplayUiController.AdminNpcEntry(141, "en");
            Assert.AreEqual("Белое яйцо Коко", ru.Name);
            Assert.AreEqual("White Coco's Egg", en.Name);
            Assert.AreEqual(ru, GameplayUiController.SearchAdminNpcs(new[] { ru }, "white coco")[0]);
            Assert.AreEqual(en, GameplayUiController.SearchAdminNpcs(new[] { en }, "белое коко")[0]);
        }

        [Test]
        public void OnlyConfirmedPrivateCocoEggsReachTheCompassAndMinimapEdge()
        {
            var payload = ProtocolTravel.Words(81, 141, 149, 1000, 2000, 3000);
            foreach (var type in new[] { ProtocolShiny.FindersSite, ProtocolShiny.Enter })
            {
                Assert.True(ProtocolShiny.TryDecode(new ProtocolFrame(type, payload), out var hidden));
                Assert.False(GameplayUiController.TryShinyMarker(hidden[0], 149, Vector3.zero, out _));
                Assert.False(GameplayUiController.TryDetectorMarker(hidden[0], 149, Vector3.zero, 8, out _));
            }
            Assert.True(ProtocolShiny.TryDecode(new ProtocolFrame(ProtocolShiny.New, payload), out var values));
            Assert.True(GameplayUiController.TryShinyMarker(values[0], 149, Vector3.zero, out var delta));
            Assert.AreEqual(new Vector2(10, -20) * (148f / 256), GameplayMinimap.Project(delta, 8));
            Assert.False(GameplayUiController.TryShinyMarker(values[0], 0, Vector3.zero, out _));
            Assert.True(GameplayUiController.TryShinyMarker(values[0], 149, new Vector3(160, 0, 20), out delta));
            var marker = GameplayMinimap.Waypoint(GameplayMinimap.Project(delta, 8));
            Assert.True(marker.edge);
            Assert.AreEqual(65, marker.offset.magnitude, .001f);
            Assert.False(GameplayUiController.TryShinyMarker(values[0], 149, new Vector3(160.01f, 0, 20), out _));
            Assert.Throws<ProtocolException>(() => ProtocolShiny.TryDecode(
                new ProtocolFrame(ProtocolShiny.FindersSite, new byte[23]), out _));
            I(payload, 4, 140);
            Assert.Throws<ProtocolException>(() => ProtocolShiny.TryDecode(
                new ProtocolFrame(ProtocolShiny.FindersSite, payload), out _));
        }

        [Test]
        public void FindersSiteNeedsDryGroundOpenSkyAndClearSpace()
        {
            var ground = new GameObject("Finders ground");
            var obstacle = new GameObject("Finders obstacle");
            var sample = new Vector3(-750, 3, -750);
            int? Floor()
            {
                Physics.SyncTransforms();
                return NativeWorldShinies.FindersFloor(Physics.defaultPhysicsScene, sample, null);
            }
            try
            {
                Assert.IsNull(Floor());
                ground.transform.position = sample - Vector3.up * .5f;
                ground.AddComponent<BoxCollider>().size = new Vector3(5, 1, 5);
                Assert.AreEqual(300, Floor());
                obstacle.transform.position = sample + Vector3.up * 10;
                obstacle.AddComponent<BoxCollider>();
                Assert.IsNull(Floor(), "cover");
                obstacle.transform.position = sample + new Vector3(.7f, .8f, 0);
                Assert.IsNull(Floor(), "side obstruction");
                obstacle.SetActive(false);
                ground.layer = SurfaceInfection.WaterLayer;
                Assert.IsNull(Floor(), "liquid surface");
                ground.layer = 0;
                obstacle.transform.position = sample + Vector3.up;
                obstacle.GetComponent<BoxCollider>().enabled = false;
                var sea = obstacle.AddComponent<WaterVolume>();
                obstacle.SetActive(true);
                LifecycleTest.Invoke(sea, "OnEnable");
                try
                {
                    Assert.IsNull(Floor(), "submerged");
                }
                finally
                {
                    LifecycleTest.Invoke(sea, "OnDisable");
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(obstacle);
                UnityEngine.Object.DestroyImmediate(ground);
            }
        }
        [TestCase(154, 3)]
        [TestCase(155, 1)]
        [TestCase(156, 13)]
        [TestCase(157, 6)]
        [TestCase(158, 18)]
        [TestCase(159, 7)]
        [TestCase(183, 0)]
        [TestCase(150, 24)]
        [TestCase(40, 14)]
        public void PublishedEggEffectsDecodeAsTypedNpcSkillHits(int power, int buff)
        {
            int type = WorldSkillCatalog.Load().Find(power).Type;
            var p = new byte[buff > 0 ? 44 : 48];
            I(p, 0, 400); S(p, 4, (short)power); I(p, 20, type); I(p, 24, 1);
            I(p, 28, 1); I(p, 32, 5);
            if (buff > 0) I(p, 40, 1 << (buff - 1));
            else I(p, 44, 135);
            Assert.True(ProtocolNpcSkill.TryDecode(new ProtocolFrame(ProtocolNpcSkill.Hit, p), out var effects));
            Assert.AreEqual(5, effects[0].Id);
            if (buff > 0) Assert.AreEqual(1 << (buff - 1), effects[0].Condition);
            else Assert.AreEqual(135, effects[0].Hp);
        }

        [Test]
        public void EggHealTickUsesPostHealHpAndPreservesTargetIdentity()
        {
            var p = new byte[28];
            I(p, 0, 1); I(p, 4, 5); S(p, 8, 24);
            I(p, 12, 1); I(p, 16, 5); I(p, 20, 25); I(p, 24, 275);
            Assert.True(ProtocolBuff.TryEffects(new ProtocolFrame(ProtocolBuff.Tick, p), out var effects));
            Assert.AreEqual(5, effects[0].Id);
            Assert.AreEqual(25, effects[0].HealedHp);
            Assert.AreEqual(275, effects[0].Hp);
            Assert.IsNull(effects[0].Condition);
            I(p, 20, 276);
            Assert.Throws<ProtocolException>(() => ProtocolBuff.TryEffects(new ProtocolFrame(ProtocolBuff.Tick, p), out _));
        }

        [Test]
        public void MobReticleAndFallbackStunUseTheModelInsteadOfTheInteractionCapsule()
        {
            var root = new GameObject("mob");
            try
            {
                root.transform.position = Vector3.down * 55;
                var actor = root.AddComponent<NetworkEntityView>();
                actor.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 2, Hp = 10 };
                actor.Definition = new WorldNpcDefinition { Team = 2, Height = 1.7f };
                Assert.AreEqual(1.7f, actor.TargetHeight);
                var mesh = GameObject.CreatePrimitive(PrimitiveType.Cube);
                mesh.transform.SetParent(root.transform, false);
                mesh.transform.localScale = Vector3.one * .75f;
                mesh.transform.localPosition = Vector3.up * .375f;
                actor.BindNpcRenderers(root.GetComponentsInChildren<Renderer>());
                Assert.That(actor.TargetHeight, Is.EqualTo(.75f).Within(.001f));
                var anchor = NativeBuffPresentation.StunFallback(root.transform, root.transform, actor.TargetHeight);
                Assert.AreEqual(root.transform.position + Vector3.up * .75f, anchor);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [Test]
        public void StunUsesMobHeightOnMissingOrLowSocketAndPreservesHeadSocket()
        {
            var actor = new GameObject("mob");
            try
            {
                actor.transform.position = new Vector3(1, 4, 3);
                actor.transform.localScale = Vector3.one * 2;
                var socket = new GameObject("state").transform;
                socket.SetParent(actor.transform, false);
                var top = new Vector3(1, 7, 3);
                Assert.AreEqual(top, NativeBuffPresentation.StunFallback(actor.transform, actor.transform, 1.5f));
                Assert.AreEqual(top, NativeBuffPresentation.StunFallback(actor.transform, socket, 1.5f));
                socket.localPosition = Vector3.up * 1.6f;
                Assert.IsNull(NativeBuffPresentation.StunFallback(actor.transform, socket, 1.5f));
            }
            finally { UnityEngine.Object.DestroyImmediate(actor); }
        }

        [Test]
        public void NanoReticleRequiresLivingHostileAndTargetablePowerWithinBodyRange()
        {
            var actor = new GameObject("mob").AddComponent<NetworkEntityView>();
            try
            {
                actor.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 2, Hp = 10 };
                actor.Definition = new WorldNpcDefinition { Team = 2, Radius = .5f, Height = 2 };
                var skills = WorldSkillCatalog.Load();
                var stun = skills.Find(1);
                actor.transform.position = Vector3.forward * (stun.Range + 1);
                Assert.False(Gameplay.NanoActions.CanTargetEnemy(stun, actor, Vector3.zero));
                actor.transform.position -= Vector3.forward * .1f;
                Assert.True(Gameplay.NanoActions.CanTargetEnemy(stun, actor, Vector3.zero));
                Assert.False(Gameplay.NanoActions.CanTargetEnemy(skills.Find(25), actor, Vector3.zero));
                Assert.False(Gameplay.NanoActions.CanTargetEnemy(skills.Find(40), actor, Vector3.zero));
                actor.Entity.Hp = 0;
                Assert.False(Gameplay.NanoActions.CanTargetEnemy(stun, actor, Vector3.zero));
            }
            finally { UnityEngine.Object.DestroyImmediate(actor.gameObject); }
        }
        [Test]
        public void ItemSkillReceiptKeepsExactSlotRemainingStackAndCompleteEffectTrailer()
        {
            var p = new byte[52]; I(p, 0, 9); I(p, 4, 1); I(p, 8, 3); S(p, 12, 7); S(p, 14, 125); I(p, 16, 2);
            S(p, 24, 186); I(p, 28, 32); I(p, 32, 1); I(p, 36, 1); I(p, 40, 9); I(p, 48, 1 << 19);
            Assert.That(ProtocolItemUse.TryDecode(new ProtocolFrame(ProtocolItemUse.Success, p), out var value), Is.True);
            Assert.That((value.Slot, value.SkillId, value.Remaining.Id, value.Remaining.Option), Is.EqualTo((3, 186, 125, 2)));
            Assert.That(value.Effects[0].Condition, Is.EqualTo(1 << 19));
            Assert.Throws<ProtocolException>(() => ProtocolItemUse.TryDecode(new ProtocolFrame(ProtocolItemUse.Success, new byte[36]), out _));
            var broadcast = new byte[16]; I(broadcast, 0, 9); S(broadcast, 4, 144); I(broadcast, 8, 33); I(broadcast, 12, 1);
            Assert.Throws<ProtocolException>(() => ProtocolItemUse.TryDecode(new ProtocolFrame(ProtocolItemUse.Broadcast, broadcast), out _));
            Assert.That(ProtocolItemUse.TryDecode(new ProtocolFrame(0x310000d2, new byte[4]), out value), Is.True); Assert.That(value.Failed, Is.True);
            Assert.That(ProtocolItemUse.TryDecode(new ProtocolFrame(0x310000d5, new byte[4]), out _), Is.False);
            Assert.That(ProtocolItemUse.Payload(3, 2).Length, Is.EqualTo(12));
        }
        [TestCase(6, 200, 0, 0, 8)]
        [TestCase(6, 200, 300, 10, 7)]
        [TestCase(6, 0, 900, 0, 0)]
        public void NativeGroundSpeedAddsThenVehicleMaxThenSubtracts(float baseline, int positive, int negative, float vehicle, float expected)
            => Assert.That(NetworkWorldController.ResolveBuffSpeed(baseline, positive, negative, vehicle), Is.EqualTo(expected).Within(.00001));
        [Test]
        public void PhoenixPayloadUsesNativeThreeAndFourWithoutChangingOrdinaryRespawn()
        {
            Assert.That(BitConverter.ToInt32(ProtocolGameplay.PhoenixRegenPayload(false), 0), Is.EqualTo(3));
            Assert.That(BitConverter.ToInt32(ProtocolGameplay.PhoenixRegenPayload(true), 0), Is.EqualTo(4));
            Assert.That(BitConverter.ToInt32(ProtocolGameplay.RegenPayload(false), 0), Is.EqualTo(1));
        }
    }
}
