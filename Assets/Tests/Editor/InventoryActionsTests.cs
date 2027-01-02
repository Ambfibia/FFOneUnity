using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FFOne.Gameplay;
using FFOne.Network;
using FFOne.UI;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class InventoryActionsTests
    {
        [Test]
        public async Task WeaponSwapNeedsMatchingAuthoritativeSlotsWithoutAnyView()
        {
            var entry = GameplayUiValidationData.Entry();
            GameplayInventoryTests.Item(entry.RawLoadData, 136, 0, 1, 1);
            var session = GameplayUiValidationData.Session();
            session.SetWorld(entry);
            var inventory = session.Inventory;
            int sent = 0;
            inventory.SetItemMover((from, slot, to, target) =>
            {
                sent++;
                return Task.CompletedTask;
            });
            await inventory.MoveAsync(ItemContainer.Equipment, 0, ItemContainer.Equipment, 1);
            Assert.AreEqual(0, sent);
            await inventory.MoveAsync(ItemContainer.Equipment, 0, ItemContainer.Equipment, 7);
            await inventory.MoveAsync(ItemContainer.Equipment, 0, ItemContainer.Equipment, 7);
            Assert.AreEqual(1, sent);
            Assert.AreEqual(1, session.Snapshot.Equipment[0].ItemId);
            session.ApplyFrame(GameplayUiValidationData.MoveAcknowledgement());
            Assert.True(inventory.WeaponChangePending);
            Assert.Throws<ProtocolException>(() => session.ApplyFrame(new ProtocolFrame(ProtocolInventory.MoveSuccess, new byte[39])));
            Assert.True(inventory.WeaponChangePending);
            bool pendingAtPublication = true;
            session.Changed += _ => pendingAtPublication = inventory.WeaponChangePending;
            var reply = ProtocolTravel.Words(0, 0, 0, 0, 0, 0, 7, 1 << 16, 1, 0);
            session.ApplyFrame(new ProtocolFrame(ProtocolInventory.MoveSuccess, reply));
            Assert.False(pendingAtPublication);
            Assert.True(session.Snapshot.Equipment[0].IsEmpty);
            Assert.AreEqual(1, session.Snapshot.Equipment[7].ItemId);
        }

        [Test]
        public async Task FailedWriteAfterTimeoutCannotReleaseANewerMove()
        {
            var session = GameplayUiValidationData.Session();
            var inventory = session.Inventory;
            var firstWrite = new TaskCompletionSource<bool>();
            inventory.SetItemMover((from, slot, to, target) => firstWrite.Task);
            var firstMove = inventory.MoveAsync(ItemContainer.Inventory, 0, ItemContainer.Inventory, 1);
            inventory.Tick(Time.unscaledTime + 11);
            Assert.False(inventory.Pending);
            inventory.SetItemMover((from, slot, to, target) => Task.CompletedTask);
            await inventory.MoveAsync(ItemContainer.Inventory, 0, ItemContainer.Inventory, 1);
            firstWrite.SetException(new InvalidOperationException());
            await firstMove;
            Assert.True(inventory.Pending);
            session.ApplyFrame(GameplayUiValidationData.MoveAcknowledgement());
            Assert.False(inventory.Pending);
        }

        [Test]
        public async Task QuestCountersAndOutOfOrderRepliesCannotClearOtherDeletes()
        {
            var session = GameplayUiValidationData.Session();
            var inventory = session.Inventory;
            var sent = new List<int>();
            inventory.DeleteItem = slot => { sent.Add(slot); return Task.CompletedTask; };
            await inventory.DeleteAsync(session.Snapshot.Inventory[0]);
            await inventory.DeleteAsync(session.Snapshot.Inventory[0]);
            await inventory.DeleteAsync(session.Snapshot.Inventory[49]);
            CollectionAssert.AreEqual(new[] { 0, 49 }, sent);
            session.ApplyFrame(new ProtocolFrame(ProtocolInventory.DeleteSuccess, ProtocolTravel.Words(2, 0)));
            Assert.True(inventory.Deleting(0));
            session.ApplyFrame(new ProtocolFrame(ProtocolInventory.DeleteSuccess, ProtocolInventory.DeletePayload(49)));
            Assert.True(session.Snapshot.Inventory[49].IsEmpty);
            Assert.False(session.Snapshot.Inventory[0].IsEmpty);
            Assert.True(inventory.Pending);
            session.SetWorld(GameplayUiValidationData.Entry());
            Assert.False(inventory.Pending);
            Assert.Throws<ProtocolException>(() => session.ApplyFrame(
                new ProtocolFrame(ProtocolInventory.DeleteSuccess, ProtocolInventory.DeletePayload(0))));
            Assert.False(session.Snapshot.Inventory[0].IsEmpty);
        }

        [Test]
        public async Task TravelVoucherUpdatesAreAtomicAndOnlyOnePerServiceCanBeActive()
        {
            var entry = GameplayUiValidationData.Entry();
            GameplayInventoryTests.Item(entry.RawLoadData, 244, 7, 185, 5);
            GameplayInventoryTests.Item(entry.RawLoadData, 256, 7, 187, 1);
            var session = GameplayUiValidationData.Session();
            session.SetWorld(entry);
            var inventory = session.Inventory;
            var sent = new List<int>();
            inventory.SetItemUser((slot, nanoSlot) => { sent.Add(slot); return Task.CompletedTask; });
            bool Update(params int[] words) => session.ApplyFrame(new ProtocolFrame(
                ProtocolItemUse.TravelVouchers, ProtocolTravel.Words(words)));

            await inventory.UseAsync(session.Snapshot.Inventory[0], 0);
            Assert.True(inventory.UsePending);
            Assert.Throws<ProtocolException>(() => Update(8, -1, 0, 0, 0));
            Assert.Throws<ProtocolException>(() => Update(1, -1, 7 | (185 << 16), 1, 0));
            Assert.Throws<ProtocolException>(() => Update(1, 0, 7 | (185 << 16), 5, 0));
            Assert.Throws<ProtocolException>(() => Update(1, 0, 7 | (186 << 16), 1, 0));
            Assert.True(inventory.UsePending);
            Assert.AreEqual(5, session.Snapshot.Inventory[0].Quantity);
            Assert.True(Update(1, 0, 7 | (185 << 16), 4, 0));
            Assert.False(inventory.UsePending);
            Assert.AreEqual(4, session.Snapshot.Inventory[0].Quantity);
            await inventory.UseAsync(session.Snapshot.Inventory[0], 0);
            await inventory.UseAsync(session.Snapshot.Inventory[1], 0);
            Assert.True(Update(5, 1, 0, 0, 0));
            Assert.True(session.Snapshot.Inventory[1].IsEmpty);
            Assert.AreEqual(5, session.Snapshot.ActiveTravelVouchers);
            Assert.True(Update(4, -1, 0, 0, 0));
            await inventory.UseAsync(session.Snapshot.Inventory[0], 0);
            CollectionAssert.AreEqual(new[] { 0, 1, 0 }, sent);
            session.ApplyFrame(new ProtocolFrame(ProtocolItemUse.Fail, ProtocolTravel.Words(0)));
            Assert.False(inventory.UsePending);
            Assert.AreEqual(4, session.Snapshot.Inventory[0].Quantity);
            Assert.AreEqual(4, session.Snapshot.ActiveTravelVouchers);
            session.SetWorld(entry);
            Assert.AreEqual(0, session.Snapshot.ActiveTravelVouchers);
        }

        [Test]
        public async Task NanoToolTimeoutWarnsOnceAndKeepsTheOriginalRequestUntilTheReply()
        {
            var entry = GameplayUiValidationData.Entry();
            GameplayInventoryTests.Item(entry.RawLoadData, 244, 7, ProtocolItemUse.NanoSummonerId, 10);
            var session = GameplayUiValidationData.Session();
            session.SetWorld(entry);
            var inventory = session.Inventory;
            var results = new List<InventoryResult>();
            inventory.Resolved += results.Add;
            int sent = 0;
            inventory.SetItemUser(null, (slot, ids) => { sent++; return Task.CompletedTask; });
            var item = session.Snapshot.Inventory[0];
            var desired = new[] { 3, 2, 1 };
            await inventory.SummonAsync(item, desired);
            inventory.Tick(Time.unscaledTime + 11);
            inventory.Tick(Time.unscaledTime + 12);
            await inventory.SummonAsync(item, desired);
            session.ApplyFrame(new ProtocolFrame(ProtocolItemUse.ConversionFailed, ProtocolTravel.Words(1)));
            Assert.True(inventory.UsePending);
            Assert.AreEqual(1, sent);
            CollectionAssert.AreEqual(new[] { InventoryResult.UseTimeout }, results);
            var reply = ProtocolTravel.Words(0, 7 | (ProtocolItemUse.NanoSummonerId << 16), 9, 0, 3, 2, 1, -1);
            session.ApplyFrame(new ProtocolFrame(ProtocolItemUse.PresetApplied, reply));
            Assert.False(inventory.UsePending);
            Assert.AreEqual(9, session.Snapshot.Inventory[0].Quantity);
            CollectionAssert.AreEqual(desired, session.Snapshot.NanoSlots);
            CollectionAssert.AreEqual(new[] { InventoryResult.UseTimeout, InventoryResult.NanoChanged }, results);
        }
    }
}
