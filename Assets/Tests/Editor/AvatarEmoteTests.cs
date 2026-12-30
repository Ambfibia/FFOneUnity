using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Creation;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class AvatarEmoteTests
    {
        const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        GameObject root;
        NativeAvatarPreview avatar;

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("Avatar emote replies");
            avatar = root.AddComponent<NativeAvatarPreview>();
        }

        [TearDown]
        public void TearDown() => UnityEngine.Object.DestroyImmediate(root);

        [Test]
        public void OnlyCancelledRepeatsConsumeAnEchoInRequestOrder()
        {
            void Send(int code, bool repeat) =>
                avatar.SendEmoteAsync(code, repeat, _ => Task.CompletedTask).GetAwaiter().GetResult();

            Send(22, false);
            Send(22, true);
            Send(31, true);
            avatar.CancelEmote();
            Send(22, false);
            Assert.True(avatar.AcceptEmoteReply(6, out _));
            Assert.False(avatar.AcceptEmoteReply(31, out _));
            Assert.True(avatar.AcceptEmoteReply(22, out _));
            Assert.False(avatar.AcceptEmoteReply(22, out _));
            Assert.True(avatar.AcceptEmoteReply(22, out _));
            Assert.True(avatar.AcceptEmoteReply(31, out _));

            Send(17, true);
            avatar.CancelEmote();
            avatar.ResetEmotes();
            Assert.True(avatar.AcceptEmoteReply(17, out _));
        }

        [Test]
        public void FailedOrCancelledWritesLeaveNoSuppression()
        {
            Assert.Throws<InvalidOperationException>(() => avatar.SendEmoteAsync(6, true, _ =>
            {
                avatar.CancelEmote();
                return Task.FromException(new InvalidOperationException());
            }).GetAwaiter().GetResult());
            Assert.Throws<OperationCanceledException>(() => avatar.SendEmoteAsync(6, true, _ =>
                throw new OperationCanceledException()).GetAwaiter().GetResult());
            avatar.CancelEmote();
            Assert.True(avatar.AcceptEmoteReply(6, out _));
        }

        void ApplyAvatar(int gender)
        {
            var catalog = new CreationCatalog();
            int Choice(string category) => (int)catalog.Choices(category, gender)[0]["value"];
            avatar.Apply(CreationCatalog.Preview(new CharacterCreation
            {
                Style = new CharacterStyle { Gender = gender, FaceStyle = Choice("face"), HairStyle = Choice("hair"), EyeColor = 1 },
                UpperBodyId = Choice("shirt"), LowerBodyId = Choice("pants"), FootId = Choice("shoes")
            }));
            Assert.True(avatar.IsReady, avatar.LastError);
        }

        static readonly int[] DanceCodes = { 6, 17, 18, 19, 20, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42 };

        [Test]
        public void AllDancesSendsEachRealCodeOncePerRoundAndManualSelectionEndsShuffle()
        {
            var menu = QuickChatItem.Emotes.Where(row => row.Parent == 16).ToArray();
            Assert.That(menu.Select(row => row.Emote), Is.EquivalentTo(DanceCodes.Append(NativeAvatarPreview.AllDances)));
            Assert.That(QuickChatItem.Emotes.Where(row => row.Parent == 18).Select(row => row.Emote), Is.EqualTo(new[] { 43, 44 }));
            ApplyAvatar(1);
            int sent = 0;
            void Send(int code, bool repeat) => avatar.SendEmoteAsync(code, repeat, value =>
            {
                sent = value;
                return Task.CompletedTask;
            }).GetAwaiter().GetResult();
            void ReplyAndAdvance()
            {
                Assert.True(avatar.AcceptEmoteReply(sent, out var shuffle));
                avatar.PlayEmote(sent, "en", 0, next => Send(next, true), shuffle);
                TickAfter(12);
            }

            Send(menu.Single(row => row.Id == 115).Emote, false);
            int last = 0;
            for (int round = 0; round < 3; round++)
            {
                var codes = new int[DanceCodes.Length];
                for (int i = 0; i < codes.Length; i++)
                {
                    Assert.AreNotEqual(last, sent);
                    codes[i] = last = sent;
                    ReplyAndAdvance();
                }
                Assert.That(codes, Is.EquivalentTo(DanceCodes));
            }
            int selected = sent;
            Send(selected, false);
            avatar.CancelEmote();
            Assert.False(avatar.AcceptEmoteReply(selected, out _));
            ReplyAndAdvance();
            Assert.AreEqual(selected, sent);
        }

        void TickAfter(float seconds)
        {
            typeof(NativeAvatarPreview).GetField("emoteStarted", PrivateInstance).SetValue(avatar, Time.time - seconds);
            typeof(NativeAvatarPreview).GetMethod("TickEmote", PrivateInstance).Invoke(avatar, null);
        }

        [TestCase(1)]
        [TestCase(2)]
        public void SelectedDancesKeepAnimationAndMusicAcrossDelayedEchoes(int gender)
        {
            ApplyAvatar(gender);
            var animator = avatar.PlayerAnimation.Animator;
            foreach (int code in DanceCodes)
            {
                int requests = 0;
                void Repeat(int next) { Assert.AreEqual(code, next); requests++; }
                avatar.PlayEmote(code, "ru", 0, Repeat);
                var initial = animator.GetCurrentAnimatorStateInfo(0);
                TickAfter(.3f);
                var audio = root.GetComponents<AudioSource>().Single(source => source.loop);
                var music = audio.clip;
                Assert.That(music && music.samples > 0, Is.True, code.ToString());
                string rig = gender == 1 ? "m_avatar" : "f_avatar";
                int track = code >= 31 ? (code - 31) % 5 + 1 : code == 6 ? 1 : code - 15;
                Assert.That(music.name, Does.StartWith($"voice_en_{rig}_sfx_dance_{track:00}_"));
                Assert.That(audio.volume, Is.Zero);
                avatar.SetEffectsGain(.25f);
                Assert.That(audio.volume, Is.EqualTo(.25f));
                int cycles = 0;
                float previous = 0;
                for (float time = 0; time < initial.length * 2.2f; time += 1f / 30)
                {
                    animator.Update(1f / 30);
                    TickAfter(time);
                    var state = animator.GetCurrentAnimatorStateInfo(0);
                    Assert.That(state.shortNameHash, Is.EqualTo(initial.shortNameHash), code.ToString());
                    if (state.normalizedTime < previous) cycles++;
                    previous = state.normalizedTime;
                }
                Assert.That(cycles, Is.GreaterThanOrEqualTo(2), code.ToString());
                Assert.AreEqual(1, requests);
                float phase = animator.GetCurrentAnimatorStateInfo(0).normalizedTime;
                avatar.PlayEmote(code, "ru", 0, Repeat);
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).normalizedTime, Is.EqualTo(phase));
                Assert.That(audio.clip, Is.SameAs(music));
                avatar.CancelEmote();
                Assert.That(audio.clip, Is.Null);
            }
        }

        [Test]
        public void PlayerEmotesAndActiveDanceTracksFollowEffectsGain()
        {
            ApplyAvatar(1);
            var world = root.AddComponent<NetworkWorldController>();
            typeof(NetworkWorldController).GetField("avatar", PrivateInstance).SetValue(world, avatar);
            var sound = world.Preferences["sound"];
            sound["voice_enabled"] = false;
            sound["music_enabled"] = false;
            sound["effects"] = 7;

            AudioSource call = null;
            avatar.VoicePlayed += (_, source) => call = source;
            world.PlayAvatarEmote(7, 7, 2, null);
            TickAfter(.3f);
            Assert.That(call.volume, Is.EqualTo(.7f));

            call = null;
            world.PlayAvatarEmote(7, 7, 6, null);
            sound["effects"] = 3;
            world.ApplyAvatarEffectsGain();
            TickAfter(.3f);
            var loop = root.GetComponents<AudioSource>().Single(source => source.loop);
            Assert.That(call.volume, Is.EqualTo(.3f));
            Assert.That(loop.volume, Is.EqualTo(.3f));

            var track = loop.clip;
            sound["effects_enabled"] = false;
            sound["voice_enabled"] = true;
            sound["music_enabled"] = true;
            world.ApplyAvatarEffectsGain();
            Assert.That(call.volume, Is.Zero);
            Assert.That(loop.volume, Is.Zero);
            Assert.That(loop.clip, Is.SameAs(track));
            call = null;
            world.PlayAvatarEmote(7, 7, 2, null);
            TickAfter(.3f);
            Assert.That(call, Is.Null);
        }

        [TestCase(1)]
        [TestCase(2)]
        public void JumpsLandingsAndDamageFollowEffectsIndependentlyOfVoice(int gender)
        {
            ApplyAvatar(gender);
            var world = root.AddComponent<NetworkWorldController>();
            typeof(NetworkWorldController).GetField("avatar", PrivateInstance).SetValue(world, avatar);
            avatar.MotionVoiceSettings = world.MotionVoiceSettings;
            var sound = world.Preferences["sound"];
            sound["effects"] = 6;
            sound["voice"] = 4;
            sound["voice_enabled"] = false;

            AudioSource reaction = null;
            string address = null;
            avatar.VoicePlayed += (key, source) => { address = key; reaction = source; };
            void Check(Action play, string cue)
            {
                address = null;
                play();
                Assert.That(address, Does.Contain("avatar_" + cue));
                Assert.That(reaction.volume, Is.EqualTo(.6f));
            }

            var motion = avatar.PlayerAnimation.VoiceCue;
            Check(() => motion("jumpstart"), "jumpstart");
            Check(() => motion("riflejumpend"), gender == 1 ? "jumplnd" : "jmplnd");
            var landing = reaction;
            Check(() => world.PlayPlayerDamageReaction(AvatarDamage.Hit), "hurt");
            Assert.That(reaction, Is.Not.SameAs(landing));
            Assert.That(landing.spatialBlend, Is.EqualTo(1));
            Assert.That(reaction.spatialBlend, Is.Zero);
            Assert.That(reaction.dopplerLevel, Is.Zero);
            Assert.That(reaction.outputAudioMixerGroup.name, Is.EqualTo("SFX"));
            Check(() => world.PlayPlayerDamageReaction(AvatarDamage.Critical), "critical");
            Check(() => world.PlayPlayerDamageReaction(AvatarDamage.Infection), "goodmg");

            sound["effects_enabled"] = false;
            sound["voice_enabled"] = true;
            world.ApplyAvatarEffectsGain();
            Assert.That(reaction.volume, Is.Zero);
            Assert.That(landing.volume, Is.Zero);
            address = null;
            motion("riflejumpstart");
            motion("jumpend");
            world.PlayPlayerDamageReaction(AvatarDamage.Hit);
            Assert.That(address, Is.Null);
            motion("stun");
            Assert.That(address, Does.Contain("avatar_stun"));
            Assert.That(reaction.volume, Is.EqualTo(.4f));
        }

        [TestCase(1, "ru", "m_avatar")]
        [TestCase(2, "en", "f_avatar")]
        public void SwimmingUsesTheAvatarAndSharedSplashesWithEffectsGain(int gender, string locale, string bank)
        {
            ApplyAvatar(gender);
            float effects = .6f;
            avatar.MotionVoiceSettings = () => (locale, 0, effects);
            string address = null;
            avatar.VoicePlayed += (key, source) =>
            {
                address = key;
                Assert.That(source.volume, Is.EqualTo(effects));
                Assert.That(source.outputAudioMixerGroup.name, Is.EqualTo("SFX"));
            };
            void Expect(string motion, string expected)
            {
                address = null;
                avatar.PlayerAnimation.VoiceCue(motion);
                Assert.That(address, Is.EqualTo(expected), motion);
            }

            Expect("swim", $"audio/voice/en/{bank}/avatar_swimforward");
            Expect("swimleft", $"audio/voice/en/{bank}/avatar_swimturn");
            Expect("swimright", $"audio/voice/en/{bank}/avatar_swimturn");
            Expect("swimback", "audio/sfx/movement/avatar_swimback");
            Expect("swimidle", "audio/sfx/movement/avatar_swimidle");
            effects = 0;
            Expect("swim", null);
            Expect("swimidle", null);
        }

        [Test]
        public void RemoteDanceWaitsForTheNextEchoButStopsWithoutOne()
        {
            ApplyAvatar(1);
            avatar.PlayEmote(6, "en", 1, null);
            TickAfter(3.8f);
            var source = root.GetComponents<AudioSource>().Single(audio => audio.loop);
            var music = source.clip;
            Assert.True(avatar.HasActiveEmote);
            avatar.PlayEmote(6, "en", 1, null);
            Assert.That(source.clip, Is.SameAs(music));
            TickAfter(5);
            Assert.False(avatar.HasActiveEmote);
            Assert.That(source.clip, Is.Null);
        }

        [Test]
        public void AttackDuringBeachRepeatSuppressesOnlyTheLateLocalReply()
        {
            ApplyAvatar(1);
            var world = root.AddComponent<NetworkWorldController>();
            typeof(NetworkWorldController).GetField("avatar", PrivateInstance).SetValue(world, avatar);

            int sent = 0;
            world.PlayAvatarEmote(7, 7, 22, next => world.SendAvatarEmoteAsync(next, true, code =>
            {
                Assert.AreEqual(22, code);
                sent++;
                return Task.CompletedTask;
            }).GetAwaiter().GetResult());
            typeof(NativeAvatarPreview).GetField("emoteStarted", PrivateInstance).SetValue(avatar, Time.time - 4);
            var tick = typeof(NativeAvatarPreview).GetMethod("TickEmote", PrivateInstance);
            tick.Invoke(avatar, null);
            tick.Invoke(avatar, null);
            Assert.AreEqual(1, sent);
            Assert.True(avatar.HasActiveEmote, "Hold the pose until the server replies.");
            world.PlayAttack(3);
            Assert.False(avatar.HasActiveEmote);
            world.PlayAvatarEmote(8, 7, 22, null);
            world.PlayAvatarEmote(7, 7, 22, null, standalone: false);
            Assert.True(avatar.HasActiveEmote, "Menu chat must not consume a repeat.");
            avatar.CancelEmote();
            world.PlayAvatarEmote(7, 7, 22, null);
            Assert.False(avatar.HasActiveEmote);
            world.PlayAvatarEmote(7, 7, 22, null);
            Assert.True(avatar.HasActiveEmote);
        }
    }
}
