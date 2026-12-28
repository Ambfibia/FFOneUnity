using System.Collections.Generic;
using System.Linq;
using FFOne.UI;
using NUnit.Framework;

namespace FFOne.Tests
{
    public sealed class ChatGameplayActionTests
    {
        [TestCase(true)]
        [TestCase(false)]
        public void GameplayCommandsUseDeveloperPermissionsAndNumericExamples(bool russian)
        {
            var commands = new List<ChatCommand>();
            GameplayUiController.AddGameplayCommands(commands, russian);
            CollectionAssert.AreEquivalent(new[] { "nano_equip", "nano_unequip", "nano_active", "nanoArr",
                "nanoskill", "mission", "task", "equipitem" }, commands.Select(c => c.Name));
            foreach (var command in commands)
            {
                Assert.That(command.Kind, Is.EqualTo(ChatCommandKind.Gameplay));
                Assert.That(command.Available('/', 50), Is.True);
                Assert.That(command.Available('/', 51), Is.False);
                Assert.That(command.Available('!', 1), Is.False);
                Assert.That(command.Description, Is.Not.Empty);
                var words = command.Example.Split(' ');
                Assert.That(words[0], Is.EqualTo(command.Name));
                Assert.That(words.Length, Is.EqualTo(command.Name is "nano_equip" or "nanoskill" ? 3 : 2));
                Assert.That(words.Skip(1).All(word => int.TryParse(word, out _)), Is.True);
            }
        }

        [Test]
        public void GrowthUsesPublishedLinksInsteadOfNanoNumbers()
        {
            var rows = new[] { (5, 37), (1, 4), (2, 14), (3, 0), (4, 14), (6, 8) };
            CollectionAssert.AreEqual(new[] { 14, 37 }, GameplayUiSession.SelectGrowthNanos(rows, 1, 5));
            Assert.That(GameplayUiSession.SelectGrowthNanos(rows, 5, 5), Is.Empty);
        }

        [Test]
        public void RetuningUsesOnlyMatchingMaterialsWithinTheTenSlotLimit()
        {
            var items = new List<GameplayItemState> { new(0, 6, 20, 2, 0), new(1, 7, 21, 5, 0) };
            items.AddRange(Enumerable.Range(2, 11).Select(i => new GameplayItemState(i, 7, 20, 2, 0)));
            CollectionAssert.AreEqual(new[] { 2, 3, 4 }, GameplayUiController.ChatTuningSlots(items, 20, 5));
            Assert.That(GameplayUiController.ChatTuningSlots(items, 20, 20).Length, Is.EqualTo(10));
            Assert.That(GameplayUiController.ChatTuningSlots(items, 20, 21), Is.Null);
            Assert.That(GameplayUiController.ChatTuningSlots(items, 20, 0), Is.Empty);
        }
    }
}
