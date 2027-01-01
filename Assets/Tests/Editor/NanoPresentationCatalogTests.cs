using System.Linq;
using FFOne.Content;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class NanoPresentationCatalogTests
    {
        [Test]
        public void NanoConeUsesCasterFacingAndTheAuthoredAngleOnEachSide()
        {
            var actor = new GameObject("Nano target").AddComponent<NetworkEntityView>();
            try
            {
                actor.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 2, Hp = 10 };
                actor.Definition = new WorldNpcDefinition { Team = 2, Radius = .5f, Height = 2 };
                var skill = WorldSkillCatalog.Load().Find(1);
                Assert.AreEqual(90, skill.Angle);
                bool InCone() => Gameplay.NanoActions.CanTargetEnemy(skill, actor, Vector3.zero, Vector3.forward);
                actor.transform.position = Quaternion.Euler(0, 70, 0) * Vector3.forward * 5;
                Assert.True(InCone());
                actor.transform.position = Quaternion.Euler(0, -70, 0) * Vector3.forward * 5;
                Assert.True(InCone());
                actor.transform.position = Quaternion.Euler(0, 95, 0) * Vector3.forward * 5;
                Assert.False(InCone());
                actor.transform.position = Vector3.forward * (skill.Range + .9f) + Vector3.up * 4;
                Assert.False(InCone());
            }
            finally { Object.DestroyImmediate(actor.gameObject); }
        }

        [Test]
        public void DischargeUsesStrictOneFifthAndOnlyTheCurrentReplica()
        {
            Assert.False(WorldNanoCompanion.IsLowStamina(30, 150));
            Assert.True(WorldNanoCompanion.IsLowStamina(29, 150));
            Assert.False(WorldNanoCompanion.IsLowStamina(-1, 150));
            Assert.False(WorldNanoCompanion.IsLowStamina(0, 0));
            var session = new WorldEntitySession(1);
            var enter = new byte[232];
            Protocol0104.Write32(enter, 0, 7);
            Protocol0104.Write16(enter, 220, 1);
            Protocol0104.Write16(enter, 222, 1);
            Protocol0104.Write16(enter, 224, (3 << 8) | 55);
            session.Apply(new ProtocolFrame(ProtocolWorld.PlayerEnter, enter));
            Assert.True(session.TryGet(WorldEntityKind.Player, 7, out var initial));
            Assert.AreEqual(55, initial.NanoStamina);
            Assert.AreEqual(2, initial.NanoStyleOverride);
            var converted = new byte[20];
            Protocol0104.Write32(converted, 0, 7);
            Protocol0104.Write16(converted, 4, 1);
            Protocol0104.Write16(converted, 6, 1);
            Protocol0104.Write16(converted, 8, (1 << 8) | 55);
            session.Apply(new ProtocolFrame(ProtocolGameplay.NanoActiveBroadcast, converted));
            var cast = new byte[68];
            Protocol0104.Write32(cast, 0, 7);
            Protocol0104.Write16(cast, 6, 1);
            Protocol0104.Write16(cast, 24, 1);
            Protocol0104.Write16(cast, 26, 29);
            Protocol0104.Write32(cast, 28, 8);
            Protocol0104.Write32(cast, 32, 1);
            Protocol0104.Write32(cast, 36, 4);
            Protocol0104.Write32(cast, 40, 99);
            session.Apply(new ProtocolFrame(ProtocolNanoSkill.Broadcast, cast));
            Assert.True(session.TryGet(WorldEntityKind.Player, 7, out var actor));
            Assert.AreEqual(29, actor.NanoStamina);
            Assert.AreEqual(0, actor.NanoStyleOverride);
            Protocol0104.Write16(cast, 24, 9);
            Protocol0104.Write16(cast, 26, 85);
            session.Apply(new ProtocolFrame(ProtocolNanoSkill.Broadcast, cast));
            Assert.True(session.TryGet(WorldEntityKind.Player, 7, out actor));
            Assert.AreEqual(1, actor.NanoId);
            Assert.AreEqual(29, actor.NanoStamina);

            var tick = new byte[44];
            Protocol0104.Write32(tick, 0, 1);
            Protocol0104.Write32(tick, 4, 7);
            Protocol0104.Write16(tick, 8, ProtocolBuff.Infection);
            Protocol0104.Write32(tick, 12, 1);
            Protocol0104.Write32(tick, 16, 7);
            Protocol0104.Write32(tick, 28, 10);
            Protocol0104.Write16(tick, 32, 26);
            session.Apply(new ProtocolFrame(ProtocolBuff.Tick, tick));
            Assert.True(session.TryGet(WorldEntityKind.Player, 7, out actor));
            Assert.AreEqual(26, actor.NanoStamina);
            bool exhausted = false;
            session.Changed += update => exhausted |= update.NanoExhausted;
            Protocol0104.Write16(tick, 32, 0);
            Protocol0104.Write32(tick, 36, 1);
            session.Apply(new ProtocolFrame(ProtocolBuff.Tick, tick));
            Assert.True(exhausted);
            Assert.True(session.TryGet(WorldEntityKind.Player, 7, out actor));
            Assert.AreEqual(0, actor.NanoId);
            Assert.AreEqual(0, actor.NanoSkill);

            session.Apply(new ProtocolFrame(ProtocolWorld.PlayerEnter, enter));
            exhausted = false;
            Protocol0104.Write32(cast, 20, 1);
            Protocol0104.Write16(cast, 24, 1);
            Protocol0104.Write16(cast, 26, 0);
            session.Apply(new ProtocolFrame(ProtocolNanoSkill.Broadcast, cast));
            Assert.True(exhausted);
            Assert.True(session.TryGet(WorldEntityKind.Player, 7, out actor));
            Assert.AreEqual(0, actor.NanoId);
            Assert.AreEqual(0, actor.NanoStamina);
        }

        [Test]
        public void EmotesUseNanoAnimationIndicesFromTheTable()
        {
            var catalog = GameplayUiCatalog.Load();
            var names = new[] { "sad", "angry", "shocked", "hello", "thanks", "dance1", "kiss", "agree",
                "laugh", "no", "flex", "tease", "yes", "happy", "happy", "happy", "dance2", "dance3",
                "dance4", "dance5", "goodbye", "stand1", "stand1", "stand1" };
            CollectionAssert.AreEqual(names, Enumerable.Range(1, names.Length).Select(catalog.NanoEmote));
            Assert.IsNull(catalog.NanoEmote(0));
            Assert.IsNull(catalog.NanoEmote(31));
        }

        [Test]
        public void ReactionSoundsAndDistinctVoiceTakesArePublished()
        {
            foreach (var clip in new[] { "win", "lose", "tie" })
                Assert.NotNull(ContentAssets.Load<AudioClip>("audio/sfx/ui/" + clip + "effect"), clip);
            var model = NanoPresentationCatalog.Find("nano_deedee");
            Assert.AreEqual(1, model.FindCues("skill2").Count(cue => cue.voices?.Length > 0));
            foreach (int id in GameplayUiCatalog.Load().NanoIds)
            {
                var resource = GameplayUiCatalog.Load().Nano(id).NanoModelResource;
                var presentation = NanoPresentationCatalog.Find(resource);
                Assert.NotNull(presentation, resource);
                Assert.LessOrEqual(presentation.dismiss?.Length ?? 0, 3, resource);
            }
        }

        [Test]
        public void BenAndAlienPowersUseTheirActualTuneEffects()
        {
            string[] actions = { "call", "skill1", "skill2", "skill3" };
            string[] sounds = { "nano_ability_06", "rewardmoney_root_generic", "rewardfusion_root_generic", "stun_root_generic" };
            foreach (int id in new[] { 64, 65, 66 })
            {
                var resource = GameplayUiCatalog.Load().Nano(id).NanoModelResource;
                var model = NanoPresentationCatalog.Find(resource);
                for (int i = 0; i < actions.Length; ++i)
                {
                    var effect = model.FindCues(actions[i]).SelectMany(cue => cue.sfx).Single();
                    Assert.That(effect, Does.EndWith(sounds[i]), resource + " " + actions[i]);
                    Assert.NotNull(ContentAssets.Load<AudioClip>(effect), effect);
                }
            }
        }

        [Test]
        public void AcademySummonsAndPowersPlayEffectsAlongsideTheirVoiceTakes()
        {
            var catalog = GameplayUiCatalog.Load();
            // These are current gameplay IDs. Academy bundle numbers belong to a different roster.
            foreach (int id in new[] { 41, 42, 67, 68 }.Concat(Enumerable.Range(45, 18)))
            {
                string resource = catalog.Nano(id).NanoModelResource;
                var model = NanoPresentationCatalog.Find(resource);
                bool incubator = id is 67 or 68;
                foreach (string action in incubator ? new[] { "call" } : new[] { "call", "skill1", "skill2", "skill3" })
                {
                    string context = resource + " " + action;
                    var sounds = model.FindCues(NanoClipNames.Resolve(resource, action)).Where(cue => cue.function == "sound").ToArray();
                    var effects = sounds.SelectMany(cue => cue.sfx).ToArray();
                    Assert.That(effects, Has.Length.EqualTo(1), context);
                    if (action == "call") Assert.AreEqual("audio/sfx/nano/nano_ability_06", effects[0], context);
                    Assert.NotNull(ContentAssets.Load<AudioClip>(effects[0]), context);
                    // The incubator display models and Titan's rocket attack have no published take.
                    if (!incubator && !(id == 53 && action == "skill3"))
                        Assert.That(sounds.Any(cue => cue.voices.Length > 0), Is.True, context);
                }
            }
        }

        [Test]
        public void NearbyHealingIncludesOnlyLivingPlayersWithinTheAreaAndFitsTheRequest()
        {
            var root = new GameObject("Healing targets");
            try
            {
                NetworkEntityView Player(int id, float distance, int hp = 10, bool hidden = false)
                {
                    var view = new GameObject().AddComponent<NetworkEntityView>();
                    view.transform.SetParent(root.transform);
                    view.transform.position = Vector3.right * distance;
                    view.Entity = new WorldEntity { Kind = WorldEntityKind.Player, Id = id, Hp = hp, Hidden = hidden };
                    return view;
                }

                var npc = Player(20, 1);
                npc.Entity.Kind = WorldEntityKind.Npc;
                var actors = new[] { npc, Player(2, 7), Player(3, 9), Player(4, 2, 0), Player(5, 1, hidden: true),
                    Player(1, 0), Player(6, 5), Player(6, 3), Player(7, 7.5f) };
                var catalog = WorldSkillCatalog.Load();
                foreach (int id in new[] { 12, 38, 92, 234 })
                {
                    var skill = catalog.Find(id);
                    var targets = Gameplay.NanoActions.FriendlyNanoTargets(skill, 1, Vector3.zero, actors);
                    CollectionAssert.AreEqual(new[] { 1, 6, 2, 7 }, targets);
                    Assert.AreEqual(36, ProtocolNanoSkill.Payload(targets, 1).Length);
                    Assert.Throws<System.ArgumentException>(() => ProtocolNanoSkill.Payload(new[] { 1, 2, 3, 4, 5 }));
                    CollectionAssert.AreEqual(new[] { 1 }, Gameplay.NanoActions.FriendlyNanoTargets(
                        skill, 1, Vector3.zero, new[] { npc, Player(8, 9) }));
                }
                CollectionAssert.AreEqual(new[] { 1 }, Gameplay.NanoActions.FriendlyNanoTargets(catalog.Find(7), 1, Vector3.zero, actors));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void NanoPowerLabelsDistinguishDifferentEffectsThatShareTuneStrings()
        {
            var catalog = GameplayUiCatalog.Load();
            foreach (var (id, skill, english, russian) in new[]
            {
                (39, 287, "TELEPORT - SELF", "ТЕЛЕПОРТ - НА СЕБЯ"),
                (67, 122, "INFECTION - SELF", "ЗАРАЖЕНИЕ - НА СЕБЯ"),
                (68, 122, "INFECTION - SELF", "ЗАРАЖЕНИЕ - НА СЕБЯ"),
                (41, 199, "SLEEP - TARGET AREA", "СОН - ВОКРУГ ЦЕЛИ"),
                (61, 284, "REVIVE - SELF", "ВОЗРОЖДЕНИЕ - НА СЕБЯ")
            })
            {
                var powers = catalog.Tunes(id).Where(tune => tune.Skill == skill).ToArray();
                Assert.IsNotEmpty(powers);
                foreach (var power in powers)
                {
                    Assert.AreEqual(english, catalog.JournalNanoPower(id, power, "en").kind);
                    Assert.AreEqual(russian, catalog.JournalNanoPower(id, power, "ru").kind);
                }
            }
        }

        [Test]
        public void AllActivePowersUseTheFinalPartialChargeAtBothBoostLevels()
        {
            var catalog = FFOne.UI.GameplayUiCatalog.Load();
            var skills = WorldSkillCatalog.Load();
            var stun = skills.Find(1);
            Assert.False(stun.CanActivate(0, false));
            Assert.True(stun.CanActivate(8, false));
            Assert.True(stun.CanActivate(26, false));
            Assert.True(stun.CanActivate(25, false));
            Assert.True(stun.CanActivate(18, true));
            Assert.True(stun.CanActivate(17, true));
            Assert.False(stun.CanActivate(0, true));
            foreach (int id in Enumerable.Range(1, 68))
            {
                foreach (var tune in catalog.Tunes(id))
                {
                    var skill = skills.Find(tune.Skill);
                    string context = $"Nano {id}, tune {tune.Id}, skill {tune.Skill}";
                    if (skill.Passive)
                    {
                        Assert.False(skill.CanActivate(150, true), context);
                        continue;
                    }
                    Assert.That(skill.StaminaCost, Is.InRange(1, 150), context);
                    Assert.That(skill.TargetCount, Is.InRange(1, ProtocolNanoSkill.MaxTargets), context);
                    Assert.That(skill.BoostedStaminaCost, Is.InRange(1, skill.StaminaCost), context);
                    Assert.False(skill.CanActivate(0, false), context);
                    Assert.True(skill.CanActivate(1, false), context);
                    Assert.True(skill.CanActivate(skill.StaminaCost, false), context);
                    Assert.False(skill.CanActivate(0, true), context);
                    Assert.True(skill.CanActivate(1, true), context);
                    Assert.True(skill.CanActivate(skill.BoostedStaminaCost, true), context);
                }
            }
        }

        [Test]
        public void ActiveNanoPowersHavePlayableClipsOnPublishedModels()
        {
            var catalog = FFOne.UI.GameplayUiCatalog.Load();
            var skills = WorldSkillCatalog.Load();
            foreach (int id in Enumerable.Range(1, 68))
            {
                string resource = catalog.Nano(id).NanoModelResource;
                var model = NativeModelAssets.Load(resource);
                Assert.That(model, Is.Not.Null, resource);
                var player = model.GetComponentInChildren<UnityEngine.Animation>(true);
                Assert.That(player, Is.Not.Null, resource);
                var tunes = catalog.Tunes(id).ToList();
                foreach (var tune in tunes)
                {
                    // The server identifies a power by skill ID, even when several tunes share it.
                    int slot = tunes.FindLastIndex(t => t.Skill == tune.Skill) + 1;
                    string action = NanoClipNames.Skill(id, tune.Skill);
                    Assert.AreEqual("skill" + slot, action);
                    string name = NanoClipNames.Resolve(resource, action);
                    var clip = player.GetClip(name);
                    string context = $"Nano {id}, tune {tune.Id}, skill {tune.Skill}, clip {name}";
                    // Two passive slots have no skill2 take. The two Academy models
                    // have only idle/call motion. Keep testing any clips added later.
                    if (!clip && skills.Find(tune.Skill).Passive &&
                        ((id is 64 or 65 && tune.Skill == 211) || (id is 67 or 68 && tune.Skill == 122))) continue;
                    Assert.That(clip, Is.Not.Null, context);
                    Assert.That(clip.length, Is.GreaterThan(0f), context);
                }
            }
        }

        [Test]
        public void EveryPublishedTuneResolvesItsSkillAndActionIcon()
        {
            var catalog = FFOne.UI.GameplayUiCatalog.Load();
            var skills = WorldSkillCatalog.Load();
            foreach (int id in Enumerable.Range(1, 68))
            {
                var tunes = catalog.Tunes(id);
                Assert.That(tunes.Count, Is.EqualTo(3), $"Nano {id}");
                foreach (var tune in tunes)
                {
                    string context = $"Nano {id}, tune {tune.Id}, skill {tune.Skill}";
                    var skill = skills.Find(tune.Skill);
                    Assert.That(skill, Is.Not.Null, context);
                    Assert.That(skill.TargetType, Is.InRange(1, 3), context);
                    Assert.That(ContentAssets.Load<UnityEngine.Texture2D>(catalog.SkillIcon(skill.Id)), Is.Not.Null, context);
                    foreach (string language in new[] { "en", "ru" })
                    {
                        var power = catalog.JournalNanoPower(id, tune, language);
                        Assert.False(string.IsNullOrWhiteSpace(power.name), context + " " + language);
                        Assert.AreEqual(power.name, catalog.NanoPowerName(id, tune.Skill, language), context + " " + language);
                    }
                }
            }
        }

        [Test]
        public void EachActiveNanoTargetEffectResolvesFlightAndImpact()
        {
            var rows = NativeData.Object("effects/skill-hits/projectiles")["projectiles"]
                .ToDictionary(row => (int)row["id"]);
            var catalog = FFOne.UI.GameplayUiCatalog.Load();
            var skills = WorldSkillCatalog.Load();
            var bullets = Enumerable.Range(1, 68).SelectMany(id => catalog.Tunes(id))
                .Select(tune => skills.Find(tune.Skill))
                .Where(skill => !skill.Passive && skill.TargetEffect > 0)
                .Select(skill => skill.TargetEffect).Distinct();
            foreach (int id in bullets)
            {
                Assert.IsTrue(rows.TryGetValue(id, out var row), "Missing skill projectile " + id);
                foreach (string part in new[] { "particle", "impact" })
                {
                    int effect = (int)row[part];
                    if (effect == 0) continue;
                    var definition = WorldCombatEffects.Find(effect, (int?)row[part + "_fallback"] ?? 0);
                    Assert.IsTrue(definition, $"Projectile {id}, {part} ES{effect}");
                }
            }
        }

        [TestCase(5, 2)]
        [TestCase(36, 2)]
        [TestCase(69, 3)]
        [TestCase(87, 3)]
        public void CasterMovementUsesTheEffectTargetForBothRequestShapes(int id, int targetType)
        {
            var skill = WorldSkillCatalog.Load().Find(id);
            Assert.That(skill.TargetType, Is.EqualTo(targetType));
            Assert.That(skill.TargetingType, Is.EqualTo(2));
            Assert.That(skill.MovementPower, Is.EqualTo(new[] { 300, 345, 360, 390 }));
        }

        [Test]
        public void ResourcePreservesAnimationEventsAndAudioRoutes()
        {
            var model = NanoPresentationCatalog.Find("characters/nanos/NANO_4ARMS.glb");
            Assert.That(model, Is.Not.Null);
            Assert.That(model.dismiss, Does.Contain("nandismiss01"));
            var cues = model.FindCues("agree");
            Assert.That(cues, Is.Not.Null.And.Not.Empty);
            Assert.That(cues.Select(cue => cue.time), Is.Ordered);
            var voice = cues.First(cue => cue.function == "sound");
            Assert.That(voice.time, Is.EqualTo(0.25f));
            Assert.That(voice.voiceOwner, Is.EqualTo("nano_4arms"));
            Assert.That(voice.voices, Does.Contain("nanyes01"));
            Assert.That(model.FindCues("missing-clip"), Is.Null);
            Assert.That(NanoPresentationCatalog.Find("missing-model"), Is.Null);
        }
    }
}
