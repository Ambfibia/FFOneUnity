using System.Linq;
using FFOne.UI;
using NUnit.Framework;

namespace FFOne.Tests
{
    public sealed class GameplayAdminCatalogTests
    {
        [Test]
        public void ItemSearchPreservesWireIdentityAndAcceptsBothNames()
        {
            var catalog = GameplayUiCatalog.Load();
            var items = catalog.AdminEntries(false, "ru");
            var keys = items.Select(item => (item.ItemType, item.ItemId)).ToArray();
            Assert.That(keys, Is.EqualTo(keys.Distinct().OrderBy(key => key.ItemType).ThenBy(key => key.ItemId)));
            Assert.That(keys.Select(key => key.ItemType).Distinct(), Is.EqualTo(Enumerable.Range(0, 11)));
            var weapon = catalog.SearchAdminEntries(items, " #1 ", 0).Single();
            Assert.That(catalog.SearchAdminEntries(items, "bomb DISCO", 0), Does.Contain(weapon));
            Assert.That(catalog.SearchAdminEntries(items, weapon.Name.ToUpperInvariant(), 0), Does.Contain(weapon));
            Assert.That(catalog.SearchAdminEntries(items, "1", 1).Single().ItemType, Is.EqualTo(1));
            Assert.That(GameplayUiController.AdminCatalogIcon(weapon), Is.Not.Null);
        }

        [Test]
        public void ItemGrantNeedsOneFreeSlotAndNeverSetsAMissionCounter()
        {
            var catalog = GameplayUiCatalog.Load();
            var quest = catalog.Item(8, 1);
            Assert.That(GameplayUiController.AdminCatalogIcon(quest), Is.Not.Null);
            Assert.That(GameplayUiController.AdminGrantCommand(quest, 2), Is.EqualTo("/item 8 1 2"));
            var emptySlot = GameplayUiState.Empty.WithTradeSettlement(new GameplayItemState[1], 0);
            string Error(GameplayItemPresentation item, int count, int level = 50) =>
                GameplayUiController.CheckAdminGrant(item, count, emptySlot, level, "ru");
            Assert.That(Error(quest, 99), Is.Null);
            Assert.That(Error(quest, 100), Is.Not.Null);
            Assert.That(Error(quest, 1, 51), Is.Not.Null);
            Assert.That(Error(catalog.Item(0, 1), 2), Is.Not.Null);
            Assert.That(Error(catalog.Item(7, 3), 0), Is.Not.Null);
            Assert.That(GameplayUiController.CheckAdminGrant(quest, 1, GameplayUiState.Empty, 50, "ru"), Is.Not.Null);
        }

        [Test]
        public void NanoGrantUsesItsIdIndependentOfSlotsAndChecksCurrentOwnership()
        {
            var catalog = GameplayUiCatalog.Load();
            var nanos = catalog.AdminEntries(true, "en");
            Assert.That(nanos.Select(entry => entry.ItemId), Is.EqualTo(catalog.NanoIds));
            var nano = nanos.Last();
            Assert.That(GameplayUiController.AdminCatalogIcon(nano), Is.Not.Null);
            Assert.That(GameplayUiController.AdminGrantCommand(nano), Is.EqualTo($"/nano {nano.ItemId}"));
            Assert.That(GameplayUiController.CheckAdminGrant(nano, 1, GameplayUiState.Empty, 50, "en"), Is.Null);
            var owned = GameplayUiState.Empty.WithNanos(new[] { new GameplayNanoState(0, nano.ItemId, 0, 0) });
            Assert.That(GameplayUiController.CheckAdminGrant(nano, 1, owned, 50, "en"), Is.Not.Null);
        }
    }
}
