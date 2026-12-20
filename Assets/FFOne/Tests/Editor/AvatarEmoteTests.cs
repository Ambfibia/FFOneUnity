using System;
using System.Reflection;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Creation;
using FFOne.Network;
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
            Assert.True(avatar.AcceptEmoteReply(6));
            Assert.False(avatar.AcceptEmoteReply(31));
            Assert.True(avatar.AcceptEmoteReply(22));
            Assert.False(avatar.AcceptEmoteReply(22));
            Assert.True(avatar.AcceptEmoteReply(22));
            Assert.True(avatar.AcceptEmoteReply(31));

            Send(17, true);
            avatar.CancelEmote();
            avatar.ResetEmotes();
            Assert.True(avatar.AcceptEmoteReply(17));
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
            Assert.True(avatar.AcceptEmoteReply(6));
        }

        [Test]
        public void AttackDuringBeachRepeatSuppressesOnlyTheLateLocalReply()
        {
            var catalog = new CreationCatalog();
            int Choice(string category) => (int)catalog.Choices(category, 1)[0]["value"];
            avatar.Apply(CreationCatalog.Preview(new CharacterCreation
            {
                Style = new CharacterStyle { Gender = 1, FaceStyle = Choice("face"), HairStyle = Choice("hair"), EyeColor = 1 },
                UpperBodyId = Choice("shirt"), LowerBodyId = Choice("pants"), FootId = Choice("shoes")
            }));
            Assert.True(avatar.IsReady, avatar.LastError);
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
