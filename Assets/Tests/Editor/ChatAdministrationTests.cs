using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Network;
using FFOne.UI;
using NUnit.Framework;

namespace FFOne.Tests
{
    public sealed class ChatAdministrationTests
    {
        static ProtocolFrame Request(string text)
        {
            string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return ProtocolAdministration.Request(words[0], words[1..], 37, 91, (100, 200, -300));
        }

        [Test]
        public void EveryAdministrationExampleBuildsARegistered0104RequestInBothLanguages()
        {
            var lengths = new Dictionary<uint, int>
            {
                [0x13000045] = 8, [0x13000046] = 4, [0x13000056] = 4, [0x13000061] = 16,
                [0x1300006a] = 8, [0x1300006c] = 76, [0x1300006d] = 172, [0x1300006e] = 72,
                [0x1300006f] = 1032, [0x13000072] = 1026, [0x13000082] = 80, [0x1300008a] = 1,
                [0x1300008b] = 1, [0x1300008c] = 8, [0x130000a3] = 16
            };
            foreach (string language in new[] { "ru", "en" })
            {
                var commands = ChatCommandCatalog.For(language).Where(c => c.Kind == ChatCommandKind.Administration).ToArray();
                var packets = new HashSet<uint>();
                foreach (var command in commands)
                {
                    var request = Request(command.Example);
                    packets.Add(request.PacketType);
                    Assert.That(request.Payload.Length, Is.EqualTo(lengths[request.PacketType]), command.Name);
                    int level = command.Name is "chinfo" or "chnum" or "chwarp" ? 50 : 30;
                    Assert.That(command.MaxUserLevel, Is.EqualTo(level), command.Name);
                    Assert.False(command.Available('/', level + 1));
                    Assert.False(command.Available('!', 1));
                }
                Assert.That(packets, Is.EquivalentTo(lengths.Keys));
            }
        }

        [Test]
        public void AdministrationTargetsPreserveUidsNamesAndCoordinates()
        {
            var locate = Request("locate_ui 4294967301").Payload;
            Assert.AreEqual(2, Protocol0104.Read32(locate, 0));
            Assert.AreEqual(4294967301L, Protocol0104.Read64(locate, 64));
            var mute = Request("mute_n_on Тест Два Слова").Payload;
            Assert.AreEqual("Тест", Protocol0104.ReadUtf16(mute, 8, 10));
            Assert.AreEqual("Два Слова", Protocol0104.ReadUtf16(mute, 28, 18));
            Assert.AreEqual(1, Protocol0104.Read32(mute, 72));
            Assert.AreEqual(64, mute[76]);
            var warp = Request("warptopc 42").Payload;
            Assert.AreEqual(37, Protocol0104.Read32(warp, 8));
            Assert.AreEqual(3, Protocol0104.Read32(warp, 76));
            Assert.AreEqual(42, Protocol0104.Read32(warp, 104));
            var names = Request("teleport_n_n Sam Blue Sky; Alex Star").Payload;
            Assert.AreEqual("Blue Sky", Protocol0104.ReadUtf16(names, 32, 18));
            Assert.AreEqual("Alex", Protocol0104.ReadUtf16(names, 108, 10));
            var coordinates = Request("teleportMapXYZ_n 9 10 -20 30 Alex Star").Payload;
            Assert.AreEqual(1, Protocol0104.Read32(coordinates, 76));
            Assert.AreEqual(9, Protocol0104.Read32(coordinates, 84));
            Assert.AreEqual(1000, Protocol0104.Read32(coordinates, 88));
            Assert.AreEqual(-2000, Protocol0104.Read32(coordinates, 92));
            Assert.AreEqual(3000, Protocol0104.Read32(coordinates, 96));
            Assert.AreEqual(37, Protocol0104.Read32(Request("unstick").Payload, 8));
            Assert.AreEqual(91, Protocol0104.Read32(Request("unsummon").Payload, 0));
            Assert.AreEqual(ProtocolTravel.Words(60, 100, 200, -300), Request("summonshiny 60").Payload);
        }

        [Test]
        public void AdministrationRejectsAmbiguousTargetsAndOutOfRangeValues()
        {
            foreach (string invalid in new[]
            {
                "locate_i 0", "locate_n Only", "mute_ui_on -1", "kick_n Test", "teleport_n_n A B C D",
                "teleportXYZ_i 1 2 3", "summon 42 101", "rateT 5 1", "rateF 1 1001", "chwarp 257",
                "motd 0 -", "announce 4 0 1 -hello", "bcast world 0 -1 -text", "unstick 1"
            })
                Assert.Throws<FormatException>(() => Request(invalid), invalid);
            Assert.Throws<OverflowException>(() => Request("teleportXYZ_ui 421 21474837 100 0"));
            Assert.Throws<ArgumentException>(() => Request("locate_n VeryLongName Star"));
        }

        [Test]
        public void AdministrationDecodesShardMessagesAndChannelOutcomes()
        {
            var announcement = Request("announce area 2 5 -Привет всем").Payload;
            Assert.AreEqual(2, announcement[1]);
            Assert.AreEqual(5, Protocol0104.Read32(announcement, 4));
            Assert.AreEqual("Привет всем", Protocol0104.ReadUtf16(announcement, 8, 512));
            string Read(uint type, byte[] payload) => GameplayUiController.AdministrationReply(new ProtocolFrame(type, payload), false).Resolve("en");
            StringAssert.Contains("Привет всем", Read(0x310000c2, announcement));
            StringAssert.Contains("2 (12)", Read(0x310000fa, ProtocolTravel.Words(1, 2, 1, 8, 2, 12)));
            StringAssert.Contains("already", Read(0x310000fc, ProtocolTravel.Words(2)));
            StringAssert.Contains("full", Read(0x310000fc, ProtocolTravel.Words(4)));
            StringAssert.Contains("changed", Read(0x310000fd, new byte[1]));
            Assert.Throws<ProtocolException>(() => Read(0x310000fa, ProtocolTravel.Words(1, 2, 1, 8)));
            Assert.Throws<ProtocolException>(() => Read(0x310000c7, new byte[95]));
            Assert.IsNull(Read(0x310000c3, ProtocolTravel.Words(37, 16)));
        }
    }
}
