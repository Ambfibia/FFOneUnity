using System;
using System.Linq;
using FFOne.Network;
using FFOne.UI;
using NUnit.Framework;
using static FFOne.UI.GameplayUiController;

namespace FFOne.Tests
{
    public sealed class GameplayAdminNpcCatalogTests
    {
        AdminNpcEntry[] entries;

        [OneTimeSetUp]
        public void Load() => entries = BuildAdminNpcEntries("ru");

        [Test]
        public void VisibleActorsIncludeAvatarBasedVendorsAndExcludeLocationProbes()
        {
            var types = entries.Select(entry => entry.Type).ToArray();
            Assert.That(types, Is.EqualTo(types.Distinct().OrderBy(id => id)));
            Assert.That(types.Contains(686), Is.False);
            Assert.That(types.Contains(1386), Is.True);
            Assert.That(entries.All(entry => !entry.Definition.HiddenMarker &&
                (entry.Definition.HnpcAppearance >= 0 || !string.IsNullOrEmpty(entry.Definition.Model))), Is.True);
            Assert.That(SearchAdminNpcs(entries, "тип:100", false).Single(e => e.Type == 3475).Role, Is.EqualTo("Торговец"));
            Assert.That(SearchAdminNpcs(entries, "#728", false).Single().Role, Is.EqualTo("Наставник"));
        }

        [Test]
        public void SearchDistinguishesNamesTypeNumbersAndServiceCategories()
        {
            var mob = SearchAdminNpcs(entries, " 249 ", true).Single();
            Assert.That(mob.Level, Is.GreaterThan(0));
            Assert.That(mob.MaxHp, Is.GreaterThan(0));
            Assert.That(SearchAdminNpcs(entries, "spawn FUSION"), Does.Contain(mob));
            Assert.That(SearchAdminNpcs(entries, mob.Name.ToUpperInvariant()), Does.Contain(mob));
            Assert.That(SearchAdminNpcs(entries, "#249", false), Is.Empty);
            Assert.That(SearchAdminNpcs(entries, "TYPE:0", true), Does.Contain(mob));
            Assert.That(SearchAdminNpcs(entries, "Numbuh 255", false).Any(e => e.Type == 964), Is.True);
            Assert.That(GameplayUiCatalog.Load().NpcPortrait(mob.Type), Is.EqualTo("icons/entities/mobs/mobicon_00"));
        }

        [Test]
        public void SummonUsesTheWireTypeAndCountWithinTheChatLimits()
        {
            var vendor = SearchAdminNpcs(entries, "#643").Single();
            string[] words = AdminSummonCommand(vendor, 100).Split(' ');
            var command = ChatCommandCatalog.Find(words[0], "ru");
            Assert.That(command.MaxUserLevel, Is.EqualTo(30));
            var request = ProtocolAdministration.Request(command.Name, words[1..], 37);
            Assert.That(request.PacketType, Is.EqualTo(0x13000045u));
            Assert.That(request.Payload.Length, Is.EqualTo(8));
            Assert.That(Protocol0104.Read32(request.Payload, 0), Is.EqualTo(643));
            Assert.That(Protocol0104.Read32(request.Payload, 4), Is.EqualTo(100));
            Assert.Throws<ArgumentOutOfRangeException>(() => AdminSummonCommand(vendor, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => AdminSummonCommand(vendor, 101));
        }
    }
}
