using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FFOne.Network;
using FFOne.UI;
using NUnit.Framework;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class GameplayInventoryTests
    {
        [Test]
        public void CharacterRatingsMatchServerBaseAndActiveWeaponSlot()
        {
            var catalog = GameplayUiCatalog.Load();
            Assert.AreEqual((10, 10, 20), catalog.EquipmentRatings(1, Array.Empty<GameplayItemState>()));
            var weapon = catalog.Item(0, 1);
            var body = catalog.Item(1, 10);
            var equipment = new[]
            {
                new GameplayItemState(0, 0, 1, 1, 0),
                new GameplayItemState(1, 1, 10, 1, 0),
                new GameplayItemState(7, 0, 1, 1, 0)
            };
            Assert.AreEqual((16 + weapon.PointRating, 16 + weapon.GroupRating, 32 + body.DefenseRating + 2 * weapon.DefenseRating),
                catalog.EquipmentRatings(4, equipment));
        }

        static GameplayUiSession Session()
        {
            var bytes = new byte[2700]; Protocol0104.Write64(bytes, 8, 1234); Protocol0104.Write32(bytes, 0, 51);
            Item(bytes, 4 + 136 + 12, 1, 10, 51); Item(bytes, 4 + 244 + 3 * 12, 1, 11, 52);
            var session = new GameplayUiSession(_ => null); session.SetWorld(Protocol0104.DecodeWorldEntry(bytes, 1234)); return session;
        }
        internal static void Item(byte[] bytes, int offset, int type, int id, int option)
        {
            Protocol0104.Write16(bytes, offset, type); Protocol0104.Write16(bytes, offset + 2, id);
            Protocol0104.Write32(bytes, offset + 4, option); Protocol0104.Write32(bytes, offset + 8, 1234567);
        }
        internal static byte[] MoveReply()
        {
            var bytes = new byte[40];
            Protocol0104.Write32(bytes, 0, 1); Protocol0104.Write32(bytes, 4, 3); Item(bytes, 8, 1, 10, 900);
            Protocol0104.Write32(bytes, 20, 0); Protocol0104.Write32(bytes, 24, 1); Item(bytes, 28, 1, 11, 901);
            return bytes;
        }

        [Test]
        public void NanoConverterValidatesReplyAndKeepsStyleAfterStaminaUpdatesAndLogin()
        {
            var entry = GameplayUiValidationData.Entry();
            var load = entry.RawLoadData;
            Protocol0104.Write16(load, 1672, 0);
            Protocol0104.Write16(load, 244, 7);
            Protocol0104.Write16(load, 246, 184);
            Protocol0104.Write32(load, 248, 3);
            var session = GameplayUiValidationData.Session();
            session.SetWorld(entry);
            var item = GameplayUiCatalog.Load().Item(7, 184, "ru");
            Assert.AreEqual("Нано-конвертер", item.Name);
            Assert.That(item.IconAddress, Does.EndWith("generalitemicon_06"));
            Assert.AreEqual(3, item.MaxStack);
            Assert.AreEqual(200000, item.BuyPrice);
            Assert.AreEqual(1, session.Snapshot.NanoStyle(1));
            Assert.AreEqual(0x130000b2u, ProtocolItemUse.ConvertNano);
            CollectionAssert.AreEqual(ProtocolTravel.Words(0, 1, 2), ProtocolItemUse.ConversionPayload(0, 1, 2));
            Assert.Throws<ArgumentOutOfRangeException>(() => ProtocolItemUse.ConversionPayload(0, 1, 3));
            int stack = 7 | (184 << 16);
            foreach (var bad in new[]
            {
                new byte[23], ProtocolTravel.Words(0, stack, 3, 0, 1, 2), ProtocolTravel.Words(0, stack, 2, 0, 1, 3),
                ProtocolTravel.Words(0, stack, 2, 0, 50, 2), ProtocolTravel.Words(50, stack, 2, 0, 1, 2)
            })
                Assert.Throws<ProtocolException>(() => session.ApplyFrame(new ProtocolFrame(0x31000156, bad)));
            Assert.True(session.ApplyFrame(new ProtocolFrame(0x31000157, ProtocolTravel.Words(1))));
            Assert.AreEqual(3, session.Snapshot.Inventory[0].Quantity);
            Assert.AreEqual(1, session.Snapshot.NanoStyle(1));
            Assert.True(session.ApplyFrame(new ProtocolFrame(0x31000156, ProtocolTravel.Words(0, stack, 2, 0, 1, 2))));
            Assert.AreEqual(2, session.Snapshot.Inventory[0].Quantity);
            Assert.AreEqual(2, session.Snapshot.NanoStyle(1));
            Assert.AreEqual(1, GameplayUiCatalog.Load().NanoStyle(1), "Other owners keep their original type.");
            var update = session.Snapshot.WithNanos(new[] { new GameplayNanoState(1, 1, 1, 15) });
            Assert.AreEqual(2, update.NanoStyle(1));
            Assert.AreEqual(15, update.Nanos[1].Stamina);
            Protocol0104.Write16(load, 1448 + 6, (3 << 8) | 15);
            session.SetWorld(entry);
            Assert.AreEqual(2, session.Snapshot.NanoStyle(1));
            Assert.AreEqual(15, session.Snapshot.Nanos[1].Stamina);
        }

        [Test]
        public void NanoCollectionUpdatesOwnershipWithoutReplacingButtons()
        {
            var session = GameplayUiValidationData.Session();
            using var ui = new GameplayUiController(new VisualElement(), session, "en", null, null);
            Assert.That(ui.Windows.Open(GameplayWindow.Nanos), Is.True);
            var collection = FFView.RequireClass<VisualElement>(ui.Windows.View, "nano-inventory-slots");
            var button = FFView.Require<Button>(collection, "inventory-nano-4");
            var icon = FFView.RequireClass<Image>(button, "nano-slot-image");
            var silhouette = icon.image;
            Assert.That(silhouette, Is.Not.Null);
            Assert.That(button.ClassListContains("nano-unowned"), Is.True);

            var entry = GameplayUiValidationData.Entry();
            Protocol0104.Write16(entry.RawLoadData, 1444 + 4 * 6, 4);
            session.SetWorld(entry);
            Assert.That(FFView.Require<Button>(collection, "inventory-nano-4"), Is.SameAs(button));
            Assert.That(button.ClassListContains("nano-unowned"), Is.False);
            Assert.That(icon.image, Is.Not.Null.And.Not.SameAs(silhouette));
            var acquired = icon.image;

            Protocol0104.Write16(entry.RawLoadData, 1448 + 4 * 6, 10);
            session.SetWorld(entry);
            Assert.That(FFView.Require<Button>(collection, "inventory-nano-4"), Is.SameAs(button));
            Assert.That(icon.image, Is.SameAs(acquired));
        }

        [Test]
        public void PadMoveCancelsWhenSourceChangesOrInventoryCloses()
        {
            var session = GameplayUiValidationData.Session();
            using var ui = new GameplayUiController(new VisualElement(), session, "en", null, null);
            var moves = new List<(ItemContainer, int, ItemContainer, int)>();
            session.Inventory.SetItemMover((from, slot, to, target) =>
            {
                moves.Add((from, slot, to, target));
                return Task.CompletedTask;
            });
            Assert.True(ui.Windows.Open(GameplayWindow.Inventory));
            var shirt = FFView.Require<Button>(ui.Windows.View, "inventory-slot-0");
            var empty = FFView.Require<Button>(ui.Windows.View, "inventory-slot-1");
            ui.MovePadItem(empty);
            Assert.IsNull(empty.Q(className: "inventory-move-frame"));
            ui.MovePadItem(shirt);
            Assert.IsNotNull(shirt.Q(className: "inventory-move-frame"));
            ui.MovePadItem(shirt);
            Assert.IsNull(shirt.Q(className: "inventory-move-frame"));
            ui.MovePadItem(shirt);
            ui.SetInteractionSuspended(true);
            Assert.IsNull(shirt.Q(className: "inventory-move-frame"));
            ui.SetInteractionSuspended(false);
            ui.MovePadItem(shirt);
            session.ApplyFrame(GameplayUiValidationData.MoveAcknowledgement());
            Assert.IsNull(shirt.Q(className: "inventory-move-frame"));
            ui.MovePadItem(empty);
            Assert.IsNotNull(empty.Q(className: "inventory-move-frame"));
            Assert.True(ui.CloseWindow());
            Assert.IsNull(empty.Q(className: "inventory-move-frame"));
            Assert.True(ui.Windows.Open(GameplayWindow.Inventory));
            ui.MovePadItem(empty);
            ui.MovePadItem(FFView.Require<Button>(ui.Windows.View, "inventory-slot-49"));
            Assert.IsEmpty(moves);
            ui.MovePadItem(FFView.Require<Button>(ui.Windows.View, "inventory-slot-1"));
            ui.MovePadItem(FFView.Require<Button>(ui.Windows.View, "inventory-slot-1"));
            CollectionAssert.AreEqual(new[] { (ItemContainer.Inventory, 49, ItemContainer.Inventory, 1) }, moves);
        }

        [Test]
        public void PadQuickUseEquipsAndUnequipsWithoutOpeningCardsOrSendingTwice()
        {
            var session = GameplayUiValidationData.Session();
            var sounds = new List<string>();
            using var ui = new GameplayUiController(new VisualElement(), session, "en", null, null, sounds.Add);
            var moves = new List<(ItemContainer, int, ItemContainer, int)>();
            session.Inventory.SetItemMover((from, slot, to, target) =>
            {
                moves.Add((from, slot, to, target));
                return Task.CompletedTask;
            });
            Assert.That(ui.Windows.Open(GameplayWindow.Inventory), Is.True);
            var bag = FFView.Require<Button>(ui.Windows.View, "inventory-slot-0");
            var shirt = FFView.Require<Button>(ui.Windows.View, "equipment-type-1");
            sounds.Clear();
            ui.QuickUsePadItem(FFView.Require<Button>(ui.Windows.View, "inventory-slot-1"));
            Assert.That(ui.ShowInventoryItem(bag, ItemContainer.Inventory, 0), Is.True);
            ui.QuickUsePadItem(shirt);
            Assert.That(moves, Is.Empty);
            Assert.That(ui.CloseWindow(), Is.True);
            CollectionAssert.AreEqual(new[] { "button", "button" }, sounds);
            sounds.Clear();
            ui.QuickUsePadItem(bag);
            ui.QuickUsePadItem(bag);
            Assert.That(ui.ActiveInventoryDetail, Is.Null);
            CollectionAssert.AreEqual(new[] { (ItemContainer.Inventory, 0, ItemContainer.Equipment, 1) }, moves);
            Assert.That(sounds, Is.Empty);
            var reply = MoveReply();
            Protocol0104.Write32(reply, 4, 0);
            session.ApplyFrame(new ProtocolFrame(ProtocolInventory.MoveSuccess, reply));
            ui.QuickUsePadItem(shirt);
            Assert.That(moves.Count, Is.EqualTo(2));
            Assert.That(moves[1], Is.EqualTo((ItemContainer.Equipment, 1, ItemContainer.Inventory, 1)));
        }

        [Test]
        public async Task EquipmentSoundsFollowServerMovesAndIgnoreBroadcasts()
        {
            var session = GameplayUiValidationData.Session();
            var sounds = new List<string>();
            using var ui = new GameplayUiController(new VisualElement(), session, "en", null, null, sounds.Add);
            session.Inventory.SetItemMover((from, source, to, target) => Task.CompletedTask);
            await ui.RequestItemMove(ItemContainer.Inventory, 0, ItemContainer.Equipment, 1);
            Assert.That(sounds, Is.Empty);

            void Move(ItemContainer from, int source, ItemContainer to, int target, int type)
            {
                var payload = new byte[40];
                Protocol0104.Write32(payload, 0, (int)from);
                Protocol0104.Write32(payload, 4, source);
                Protocol0104.Write32(payload, 20, (int)to);
                Protocol0104.Write32(payload, 24, target);
                Item(payload, 28, type, 1, 1);
                session.ApplyFrame(new ProtocolFrame(ProtocolInventory.MoveSuccess, payload));
            }

            Move(ItemContainer.Inventory, 0, ItemContainer.Equipment, 1, 1);
            Move(ItemContainer.Equipment, 1, ItemContainer.Inventory, 0, 1);
            Move(ItemContainer.Inventory, 0, ItemContainer.Inventory, 1, 1);
            Move(ItemContainer.Inventory, 3, ItemContainer.Equipment, 8, 10);
            Move(ItemContainer.Inventory, 2, ItemContainer.Equipment, 7, 0);
            Move(ItemContainer.Equipment, 7, ItemContainer.Equipment, 0, 0);
            Move(ItemContainer.Equipment, 0, ItemContainer.Inventory, 2, 0);
            var broadcast = new byte[20];
            Protocol0104.Write32(broadcast, 0, session.Snapshot.PlayerId);
            session.ApplyFrame(new ProtocolFrame(ProtocolInventory.EquipmentChanged, broadcast));
            CollectionAssert.AreEqual(new[] { "clothing_equipped", "clothing_unequipped", "clothing_equipped", "weapon_equipped", "weapon_unequipped" }, sounds);
        }

        [Test]
        public void MoveAppliesBothServerPostStatesAtomicallyWithoutSimulatingTheRequest()
        {
            var session = Session(); var previous = session.Snapshot; int changes = 0; session.Changed += _ => changes++;
            Assert.That(session.CanMoveItem(ItemContainer.Inventory, 3, ItemContainer.Equipment, 1), Is.True);
            Assert.That(session.Snapshot.Inventory[3].ItemId, Is.EqualTo(11));
            Assert.That(session.ApplyFrame(new ProtocolFrame(ProtocolInventory.MoveSuccess, MoveReply())), Is.True);
            Assert.That(changes, Is.EqualTo(1));
            Assert.That(session.Snapshot.Equipment[1].ItemId, Is.EqualTo(11));
            Assert.That(session.Snapshot.Inventory[3].ItemId, Is.EqualTo(10));
            Assert.That(session.Snapshot.Equipment[1].Option, Is.EqualTo(901));
            Assert.That(session.Snapshot.Inventory[3].Option, Is.EqualTo(900));
            Assert.That(previous.Inventory[3].ItemId, Is.EqualTo(11));
            Assert.That(previous.Equipment[1].ItemId, Is.EqualTo(10));
        }

        [Test]
        public void MalformedSecondRecordCannotPartlyApplyAndForeignEquipIsIgnored()
        {
            var session = Session(); var previous = session.Snapshot;
            var bytes = MoveReply(); Protocol0104.Write32(bytes, 24, 9);
            Assert.Throws<ProtocolException>(() => session.ApplyFrame(new ProtocolFrame(ProtocolInventory.MoveSuccess, bytes)));
            Assert.That(session.Snapshot, Is.SameAs(previous));
            bytes = MoveReply(); Protocol0104.Write16(bytes, 28, 2);
            Assert.Throws<ProtocolException>(() => session.ApplyFrame(new ProtocolFrame(ProtocolInventory.MoveSuccess, bytes)));
            bytes = new byte[20]; Protocol0104.Write32(bytes, 0, 999); Protocol0104.Write32(bytes, 4, 1); Item(bytes, 8, 1, 12, 12);
            Assert.That(session.ApplyFrame(new ProtocolFrame(ProtocolInventory.EquipmentChanged, bytes)), Is.False);
            Assert.That(session.Snapshot, Is.SameAs(previous));
            Protocol0104.Write32(bytes, 0, 51);
            Assert.That(session.ApplyFrame(new ProtocolFrame(ProtocolInventory.EquipmentChanged, bytes)), Is.True);
            Assert.That(session.Snapshot.Equipment[1].ItemId, Is.EqualTo(12));
            session.Clear(); Assert.That(session.ApplyFrame(new ProtocolFrame(ProtocolInventory.EquipmentChanged, bytes)), Is.False);
        }

        [Test]
        public void AcceptedEquipmentRefreshPreservesRosterIdentityAndIgnoresForeignUpdates()
        {
            var session = Session();
            var character = new CharacterInfo();
            typeof(CharacterInfo).GetProperty(nameof(CharacterInfo.Uid)).SetValue(character, 1234L);
            var style = character.Style;
            Assert.That(GameplayEquipmentAppearance.Apply(character, session.Snapshot), Is.True);
            var previous = character.Equipment;
            Assert.That(GameplayEquipmentAppearance.Apply(character, session.Snapshot), Is.False);
            var foreign = new byte[20]; Protocol0104.Write32(foreign, 0, 99); Protocol0104.Write32(foreign, 4, 1); Item(foreign, 8, 1, 12, 12);
            Assert.That(session.ApplyFrame(new ProtocolFrame(ProtocolInventory.EquipmentChanged, foreign)), Is.False);
            Assert.That(GameplayEquipmentAppearance.Apply(character, session.Snapshot), Is.False);
            session.ApplyFrame(new ProtocolFrame(ProtocolInventory.MoveSuccess, MoveReply()));
            Assert.That(GameplayEquipmentAppearance.Apply(character, session.Snapshot), Is.True);
            Assert.That(character.Equipment[1].ItemId, Is.EqualTo(11));
            Assert.That(character.Equipment[1].Option, Is.EqualTo(901));
            Assert.That(character.Equipment[1].TimeLimit, Is.EqualTo(1234567));
            Assert.That(previous[1].ItemId, Is.EqualTo(10));
            Assert.That(character.Uid, Is.EqualTo(1234)); Assert.That(character.Style, Is.SameAs(style));
            typeof(CharacterInfo).GetProperty(nameof(CharacterInfo.Uid)).SetValue(character, 999L);
            Assert.That(GameplayEquipmentAppearance.Apply(character, session.Snapshot), Is.False);
            session.Clear(); Assert.That(GameplayEquipmentAppearance.Apply(character, session.Snapshot), Is.False);
        }

        [Test]
        public void OnlySupportedBoundedSlotsAndCompatibleEquipmentCanBeMoved()
        {
            var session = Session();
            Assert.That(session.CanMoveItem(ItemContainer.Inventory, 3, ItemContainer.Equipment, 0), Is.False);
            Assert.That(session.CanMoveItem(ItemContainer.Inventory, 2, ItemContainer.Equipment, 1), Is.False);
            Assert.That(session.CanMoveItem(ItemContainer.Inventory, 3, ItemContainer.Inventory, 3), Is.False);
            Assert.That(session.CanMoveItem(ItemContainer.Inventory, -1, ItemContainer.Inventory, 2), Is.False);
            Assert.Throws<ArgumentOutOfRangeException>(() => ProtocolInventory.MovePayload((ItemContainer)2, 0, ItemContainer.Inventory, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => ProtocolInventory.MovePayload(ItemContainer.Inventory, 50, ItemContainer.Inventory, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => ProtocolInventory.MovePayload(ItemContainer.Equipment, 9, ItemContainer.Inventory, 1));
            Assert.That(ProtocolInventory.Fits(ItemContainer.Equipment, 7, 0, 100), Is.True);
            Assert.That(ProtocolInventory.Fits(ItemContainer.Equipment, 8, 10, 100), Is.True);
            Assert.That(ProtocolInventory.Fits(ItemContainer.Equipment, 8, 8, 100), Is.False);
            var sameSlot = MoveReply(); Protocol0104.Write32(sameSlot, 20, 1); Protocol0104.Write32(sameSlot, 24, 3);
            Assert.Throws<ProtocolException>(() => ProtocolInventory.TryDecode(new ProtocolFrame(ProtocolInventory.MoveSuccess, sameSlot), out _));
            Assert.Throws<ProtocolException>(() => ProtocolInventory.TryDecode(new ProtocolFrame(ProtocolInventory.MoveSuccess, new byte[39]), out _));
        }
    }

    public sealed partial class NetworkSessionTests
    {
        [Test]
        public async Task ChestSoundRequiresMatchingSuccessAndDoesNotDoublePlayTheReward()
        {
            using var loginListener = new LoginFixture();
            using var shardListener = new LoginFixture();
            using var client = new FusionClient();
            var login = client.LoginAsync("127.0.0.1", loginListener.Port, "tester", "password");
            using var loginSocket = await loginListener.Accept();
            var loginStream = loginSocket.GetStream();
            await ReadFrame(loginStream);
            await SendLogin(loginStream, 1, false);
            await login;
            var entering = client.EnterWorldAsync(1234);
            await AssertSelection(loginStream, 1);
            await SendTicket(loginStream, shardListener.Port);
            using var shardSocket = await shardListener.Accept();
            var stream = shardSocket.GetStream();
            await AcceptShardEntry(stream, true);
            await entering;
            var loading = client.CompleteLoadingAsync();
            await ReadFrame(stream);
            await WriteFrame(stream, 0x310000f9, new byte[4], Protocol0104.FrontendKey);
            await loading;

            var entry = GameplayUiValidationData.Entry();
            GameplayInventoryTests.Item(entry.RawLoadData, 244, 9, 3, 1);
            GameplayInventoryTests.Item(entry.RawLoadData, 256, 9, 3, 1);
            var session = new GameplayUiSession(_ => new GameplayLevelLimits(1000, 10000));
            session.SetWorld(entry);
            var sounds = new List<string>();
            using var ui = new GameplayUiController(new VisualElement(), session, "ru", null, null, sounds.Add);
            session.Inventory.Connect(client, default);
            Assert.That(ui.Windows.Open(GameplayWindow.Inventory), Is.True);
            var root = ui.Windows.View;
            var slot = FFView.Require<Button>(root, "inventory-slot-0");
            sounds.Clear();
            Assert.That(ui.ShowInventoryItem(slot, ItemContainer.Inventory, 0), Is.True);
            var detail = ui.ActiveInventoryDetail;
            CollectionAssert.AreEqual(new[] { "button" }, sounds);
            sounds.Clear();
            await ui.OpenInventoryChest(0, detail);
            Assert.That(Protocol0104.DecodeFrame(await ReadFrame(stream), ShardKey, 2).PacketType, Is.EqualTo(ProtocolItemUse.ChestOpen));
            session.ApplyFrame(new ProtocolFrame(ProtocolItemUse.ChestFailed, new byte[8]));
            Assert.That(ui.ActiveInventoryDetail, Is.SameAs(detail));
            await ui.OpenInventoryChest(0, detail);
            Assert.That(Protocol0104.DecodeFrame(await ReadFrame(stream), ShardKey, 3).PacketType, Is.EqualTo(ProtocolItemUse.ChestOpen));
            session.ApplyFrame(new ProtocolFrame(ProtocolItemUse.ChestOpened, ProtocolTravel.Words(1)));
            var reward = new byte[56];
            reward[16] = 1;
            GameplayInventoryTests.Item(reward, 36, 0, 1, 1);
            Protocol0104.Write32(reward, 48, (int)ItemContainer.Inventory);
            session.ApplyFrame(new ProtocolFrame(ProtocolGameplay.Reward, reward));
            Assert.That(ui.ActiveInventoryDetail, Is.SameAs(detail));
            Assert.That(ui.TakeDetailFocus(root), Is.Null);
            Assert.That(sounds, Is.Empty);
            var success = new ProtocolFrame(ProtocolItemUse.ChestOpened, new byte[4]);
            session.ApplyFrame(success);
            session.ApplyFrame(success);
            CollectionAssert.AreEqual(new[] { "treasure_chest_open" }, sounds);
            Assert.That(ui.ActiveInventoryDetail, Is.Null);
            Assert.That(ui.TakeDetailFocus(root), Is.SameAs(slot));
            Assert.That(((GameplayItemState)slot.userData).ItemType, Is.EqualTo(0));
            Assert.That(ui.TakeDetailFocus(root), Is.Null);

            var other = FFView.Require<Button>(root, "inventory-slot-1");
            Assert.That(ui.ShowInventoryItem(other, ItemContainer.Inventory, 1), Is.True);
            await ui.OpenInventoryChest(1, ui.ActiveInventoryDetail);
            Assert.That(Protocol0104.DecodeFrame(await ReadFrame(stream), ShardKey, 4).PacketType, Is.EqualTo(ProtocolItemUse.ChestOpen));
            Assert.That(ui.CloseWindow(), Is.True);
            Assert.That(ui.ShowInventoryItem(slot, ItemContainer.Inventory, 0), Is.True);
            session.ApplyFrame(new ProtocolFrame(ProtocolItemUse.ChestOpened, ProtocolTravel.Words(1)));
            Assert.That(ui.ActiveInventoryDetail, Is.SameAs(detail), "An earlier reply dismissed a different item on the reused card.");
            Assert.That(ui.CloseWindow(), Is.True);
            Assert.That(ui.TakeDetailFocus(root), Is.SameAs(slot));
            sounds.Clear();
            ui.QuickUsePadItem(other);
            Assert.That(Protocol0104.DecodeFrame(await ReadFrame(stream), ShardKey, 5).PacketType, Is.EqualTo(ProtocolItemUse.ChestOpen));
            Assert.That(ui.ActiveInventoryDetail, Is.Null);
            Assert.That(sounds, Is.Empty);
            session.ApplyFrame(new ProtocolFrame(ProtocolItemUse.ChestOpened, ProtocolTravel.Words(1)));
            CollectionAssert.AreEqual(new[] { "treasure_chest_open" }, sounds);
        }

        [Test]
        public async Task ItemMoveSendsExactSlotsWithoutInventingAnAcknowledgement()
        {
            using (var loginListener = new LoginFixture())
            using (var shardListener = new LoginFixture())
            using (var client = new FusionClient())
            {
                Assert.ThrowsAsync<InvalidOperationException>(async () => await client.SendItemMoveAsync(ItemContainer.Inventory, 3, ItemContainer.Equipment, 1));
                var loggingIn = client.LoginAsync("127.0.0.1", loginListener.Port, "tester", "password");
                using (var loginSocket = await loginListener.Accept())
                {
                    var loginStream = loginSocket.GetStream();
                    await ReadFrame(loginStream); await SendLogin(loginStream, 1, false); await loggingIn;
                    var entering = client.EnterWorldAsync(1234);
                    await AssertSelection(loginStream, 1); await SendTicket(loginStream, shardListener.Port);
                    using (var shardSocket = await shardListener.Accept())
                    {
                        var stream = shardSocket.GetStream(); await AcceptShardEntry(stream, true); await entering;
                        var loading = client.CompleteLoadingAsync();
                        await ReadFrame(stream); await WriteFrame(stream, 0x310000f9, new byte[4], Protocol0104.FrontendKey); await loading;
                        await client.SendItemMoveAsync(ItemContainer.Inventory, 3, ItemContainer.Equipment, 1);
                        var request = Protocol0104.DecodeFrame(await ReadFrame(stream), ShardKey, 2);
                        Assert.That(request.PacketType, Is.EqualTo(ProtocolInventory.MoveRequest));
                        CollectionAssert.AreEqual(ProtocolInventory.MovePayload(ItemContainer.Inventory, 3, ItemContainer.Equipment, 1), request.Payload);
                        Assert.That(client.TryDequeueEvent(out _), Is.False);
                        await WriteFrame(stream, ProtocolInventory.MoveSuccess, GameplayInventoryTests.MoveReply(), Protocol0104.FrontendKey);
                        await WriteFrame(stream, 0x310000d0, new byte[4], Protocol0104.FrontendKey);
                        Assert.That(Protocol0104.DecodeFrame(await ReadFrame(stream), ShardKey, 3).PacketType, Is.EqualTo(0x13000075U));
                        Assert.That(client.TryDequeueEvent(out var received), Is.True);
                        Assert.That(ProtocolInventory.TryDecode(received.Frame, out var update), Is.True);
                        Assert.That(update.ToContainer, Is.EqualTo(ItemContainer.Equipment)); Assert.That(update.ToItem.ItemId, Is.EqualTo(11));
                    }
                }
            }
        }
    }
}
