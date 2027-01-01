using System.Threading.Tasks;
using FFOne.Gameplay;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class PlayerCombatTests
    {
        [Test]
        public void WorldOwnsGameplayUntilStopAndCanBeEnteredAgainWithoutAHud()
        {
            var owner = new GameObject("Local world");
            try
            {
                var world = owner.AddComponent<NetworkWorldController>();
                using var client = new FusionClient();
                var session = new GameplayUiSession(_ => null);
                var entry = GameplayUiValidationData.Entry();
                entry.Hp = 0;
                for (int visit = 0; visit < 2; visit++)
                {
                    world.EnterGameplay(session, entry, null, client, default, () => false, message => Assert.Fail(message));
                    Assert.AreSame(session.Combat, world.Combat);
                    Assert.True(session.Inventory.CanMove);
                    Assert.IsNotNull(world.Weapons);
                    Assert.IsNotNull(world.Nanos);
                    Assert.IsNotNull(world.Missions);
                    var revival = world.Revival;
                    revival.Advance(true, 5, 5);
                    Assert.AreEqual(55, revival.SecondsRemaining);
                    session.SetTutorialHealth(100, 1000);
                    Assert.AreEqual(60, revival.SecondsRemaining);
                    world.Stop();
                    Assert.False(session.Snapshot.IsActive);
                    Assert.False(session.Inventory.CanMove);
                    Assert.IsNull(world.Combat);
                    Assert.IsNull(world.Weapons);
                    Assert.IsNull(world.Revival);
                    Assert.IsNull(world.Missions);
                }
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [Test]
        public void InvalidEntryDoesNotLeavePartOfThePlayerSimulationRunning()
        {
            var owner = new GameObject("Rejected world");
            try
            {
                var world = owner.AddComponent<NetworkWorldController>();
                using var client = new FusionClient();
                var session = new GameplayUiSession(_ => null);
                var entry = GameplayUiValidationData.Entry();
                entry.RawLoadData = new byte[10];
                Assert.Throws<ProtocolException>(() =>
                    world.EnterGameplay(session, entry, null, client, default, () => false, null));
                Assert.IsNull(world.Commands);
                Assert.IsNull(world.Missions);
                Assert.IsNull(world.Revival);
                Assert.IsNull(world.Weapons);
                Assert.False(session.Snapshot.IsActive);
                Assert.False(session.Inventory.CanMove);
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [Test]
        public void PlayerAttackPermissionAndStanceAreScopedToOneEntry()
        {
            var owner = new GameObject("Combat world");
            try
            {
                var world = owner.AddComponent<NetworkWorldController>();
                var session = GameplayUiValidationData.Session();
                using var client = new FusionClient();
                var commands = new GameplayCommands(default, message => Assert.Fail(message));
                foreach (var level in new[] { -1, 0, 30, 31, 100 })
                {
                    using var entry = new PlayerCombat(world, session, level, client, commands, default);
                    Assert.AreEqual(level is 0 or 30, entry.CanAttackPlayers, "level " + level);
                }
                using (var combat = new PlayerCombat(world, session, 100, client, commands, default))
                {
                    Assert.AreSame(session.Combat, world.Combat);
                    session.Combat.Record(1, damaged: true);
                    combat.Advance(6);
                    Assert.True(world.Combat.Active);
                    combat.Advance(6.01f);
                    Assert.False(world.Combat.Active);
                    session.Combat.Record(7);
                    session.SetTutorialHealth(0, 1000);
                    combat.Advance(7);
                    Assert.False(world.Combat.Active);
                    Assert.False(commands.Sending);
                }
                Assert.IsNull(world.Combat);
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [Test]
        public async Task WeaponChangeConsumesAnEmptyAttemptAndWaitsForInventoryAcknowledgement()
        {
            var owner = new GameObject("Combat world");
            try
            {
                var world = owner.AddComponent<NetworkWorldController>();
                var session = GameplayUiValidationData.Session();
                using var client = new FusionClient();
                var commands = new GameplayCommands(default, message => Assert.Fail(message));
                using var combat = new PlayerCombat(world, session, 100, client, commands, default);
                int requests = 0;
                (ItemContainer, int, ItemContainer, int) last = default;
                session.Inventory.SetItemMover((from, source, to, target) =>
                {
                    requests++;
                    last = (from, source, to, target);
                    return Task.CompletedTask;
                });
                await combat.ChangeEquippedWeaponAsync(10);
                var weapon = new EquipmentItem { ItemType = 0, ItemId = 22, Option = 1 };
                var equipped = new byte[20];
                Protocol0104.Write32(equipped, 0, session.Snapshot.PlayerId);
                ProtocolServices.WriteItem(equipped, 8, weapon);
                Assert.True(session.ApplyFrame(new ProtocolFrame(ProtocolInventory.EquipmentChanged, equipped)));
                await combat.ChangeEquippedWeaponAsync(10.99f);
                Assert.AreEqual(0, requests);
                await combat.ChangeEquippedWeaponAsync(11);
                Assert.AreEqual(1, requests);
                Assert.AreEqual((ItemContainer.Equipment, 0, ItemContainer.Equipment, 7), last);
                Assert.True(session.Inventory.WeaponChangePending);
                await combat.ChangeEquippedWeaponAsync(12);
                Assert.AreEqual(1, requests);
                var moved = new byte[40];
                Protocol0104.Write32(moved, 24, 7);
                ProtocolServices.WriteItem(moved, 28, weapon);
                Assert.True(session.ApplyFrame(new ProtocolFrame(ProtocolInventory.MoveSuccess, moved)));
                Assert.False(session.Inventory.WeaponChangePending);
                await combat.ChangeEquippedWeaponAsync(12.01f);
                Assert.AreEqual(2, requests);
                Assert.AreEqual((ItemContainer.Equipment, 7, ItemContainer.Equipment, 0), last);
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [Test]
        public void ReserveWeaponTakesPriorityAndAnEmptyReserveAcceptsTheHandWeapon()
        {
            var equipment = new GameplayItemState[9];
            Assert.IsNull(PlayerCombat.WeaponMove(equipment));
            equipment[0] = new GameplayItemState(0, 0, 22, 1, 0);
            Assert.AreEqual((0, 7), PlayerCombat.WeaponMove(equipment));
            equipment[7] = new GameplayItemState(7, 0, 22, 1, 0);
            Assert.AreEqual((7, 0), PlayerCombat.WeaponMove(equipment));
            equipment[0] = default;
            Assert.AreEqual((7, 0), PlayerCombat.WeaponMove(equipment));
        }

        [Test]
        public void MissingOrIncompatibleSlotsCannotProduceAnEquipmentMove()
        {
            Assert.IsNull(PlayerCombat.WeaponMove(new GameplayItemState[7]));
            var equipment = new GameplayItemState[9];
            equipment[0] = new GameplayItemState(0, 2, 1, 1, 0);
            Assert.IsNull(PlayerCombat.WeaponMove(equipment));
            equipment[0] = new GameplayItemState(0, 0, 22, 1, 0);
            equipment[7] = new GameplayItemState(7, 1, 1, 1, 0);
            Assert.IsNull(PlayerCombat.WeaponMove(equipment));
            equipment[7] = new GameplayItemState(7, 0, int.MaxValue, 1, 0);
            Assert.IsNull(PlayerCombat.WeaponMove(equipment));
        }
    }
}
