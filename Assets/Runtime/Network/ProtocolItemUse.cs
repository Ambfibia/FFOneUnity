using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
namespace FFOne.Network
{
    public sealed class ItemUseUpdate
    {
        public int PlayerId, Slot, SkillId, Type, Error;
        public bool Own, Failed;
        public GameplayUsedItem Remaining;
        public IReadOnlyList<NanoSkillEffect> Effects = Array.Empty<NanoSkillEffect>();
    }
    public readonly struct GameplayUsedItem
    {
        public readonly int Type, Id, Option, TimeLimit;
        public GameplayUsedItem(int type, int id, int option, int time) { Type = type; Id = id; Option = option; TimeLimit = time; }
    }
    public static class ProtocolItemUse
    {
        internal const int NanoSummonerId = 183;
        internal const int NanoConverterId = 184;
        internal const int ScamperVoucherId = 185, SkywayVoucherId = 186, WooshVoucherId = 187;
        internal const uint TravelVouchers = 0x31000175;
        internal const uint ConvertNano = 0x130000b2, NanoConverted = 0x31000156, ConversionFailed = 0x31000157;
        internal const uint SummonPreset = 0x130000b1, PresetApplied = 0x31000154, PresetFailed = 0x31000155;

        internal static byte[] ConversionPayload(int slot, int id, int style)
        {
            ProtocolInventory.ValidateSlot(ItemContainer.Inventory, slot);
            if (id is < 1 or > short.MaxValue || style is < 0 or > 2)
                throw new ArgumentOutOfRangeException();
            return ProtocolTravel.Words(slot, id, style);
        }

        internal static (ItemUseUpdate item, int id, int style) ReadConversion(byte[] p)
        {
            Protocol0104.RequireSize(p, 24);
            int id = ProtocolGameplay.I(p, 16), style = ProtocolGameplay.I(p, 20);
            if (id is < 1 or > short.MaxValue || style is < 0 or > 2)
                throw new ProtocolException("Invalid Nano conversion.");
            return (ReadConsumedItem(p, NanoConverterId, 3), id, style);
        }

        internal static bool ValidPreset(IReadOnlyList<int> ids)
        {
            if (ids?.Count != 3) return false;
            for (int i = 0; i < ids.Count; i++)
            {
                if (ids[i] < 0 || ids[i] > short.MaxValue) return false;
                for (int j = 0; j < i; j++)
                    if (ids[i] != 0 && ids[i] == ids[j]) return false;
            }
            return true;
        }

        internal static byte[] PresetPayload(int slot, IReadOnlyList<int> ids)
        {
            ProtocolInventory.ValidateSlot(ItemContainer.Inventory, slot);
            if (!ValidPreset(ids)) throw new ArgumentException("Expected three distinct Nano IDs or empty slots.", nameof(ids));
            return ProtocolTravel.Words(slot, ids[0], ids[1], ids[2]);
        }

        internal static (ItemUseUpdate item, int[] ids, int active) ReadPreset(byte[] p)
        {
            Protocol0104.RequireSize(p, 32);
            var ids = new[] { ProtocolGameplay.I(p, 16), ProtocolGameplay.I(p, 20), ProtocolGameplay.I(p, 24) };
            if (!ValidPreset(ids)) throw new ProtocolException("Invalid Nano Summoner post-state.");
            return (ReadConsumedItem(p, NanoSummonerId, 10), ids, ProtocolGameplay.I(p, 28));
        }

        internal static int VoucherBit(int itemId) =>
            itemId is >= ScamperVoucherId and <= WooshVoucherId ? 1 << (itemId - ScamperVoucherId) : 0;

        internal static (int active, ItemUseUpdate item) ReadTravelVouchers(byte[] p)
        {
            Protocol0104.RequireSize(p, 20);
            int active = ProtocolGameplay.I(p, 0);
            int slot = ProtocolGameplay.I(p, 4);
            int itemId = Protocol0104.Read16(p, 10);
            if ((active & ~7) != 0 || slot >= 0 && active == 0 ||
                itemId != 0 && (active & VoucherBit(itemId)) == 0)
                throw new ProtocolException("Invalid travel voucher state.");
            // Login and arrival carry only the active mask, without a bag mutation.
            if (slot == -1)
            {
                if (ProtocolGameplay.I(p, 8) != 0 || ProtocolGameplay.I(p, 12) != 0 || ProtocolGameplay.I(p, 16) != 0)
                    throw new ProtocolException("Unexpected voucher inventory change.");
                return (active, null);
            }
            return (active, ReadConsumedItem(p, itemId, 5, 4));
        }

        static ItemUseUpdate ReadConsumedItem(byte[] p, int itemId, int stackLimit, int offset = 0)
        {
            int slot = ProtocolGameplay.I(p, offset);
            var remaining = ProtocolInventory.ReadItem(p, offset + 4);
            if (slot < 0 || slot >= 50 || remaining.TimeLimit != 0 ||
                (remaining.ItemId == 0 ? remaining.ItemType != 0 || remaining.Option != 0 :
                    remaining.ItemType != 7 || remaining.ItemId != itemId || remaining.Option < 1 || remaining.Option >= stackLimit))
                throw new ProtocolException("Invalid consumed item post-state.");
            return new ItemUseUpdate { Own = true, Slot = slot,
                Remaining = new GameplayUsedItem(remaining.ItemType, remaining.ItemId, remaining.Option, remaining.TimeLimit) };
        }

        public const uint ChestOpen = 0x13000047, ChestOpened = 0x3100007d, ChestFailed = 0x3100007e;
        public const uint Request = 0x13000073, Success = 0x310000d3, Broadcast = 0x310000d4, Fail = 0x310000d2;
        public static byte[] Payload(int slot, int nanoSlot)
        {
            if (slot < 0 || slot >= 50 || nanoSlot < 0 || nanoSlot > 2) throw new ArgumentOutOfRangeException();
            var p = new byte[12]; ProtocolGameplay.I(p, 0, 1); ProtocolGameplay.I(p, 4, slot); Protocol0104.Write16(p, 8, nanoSlot); return p;
        }
        public static bool TryDecode(ProtocolFrame frame, out ItemUseUpdate value)
        {
            value = null; if (frame == null) return false; var p = frame.Payload;
            if (frame.PacketType == Fail)
            { Protocol0104.RequireSize(p, 4); value = new ItemUseUpdate { Failed = true, Error = ProtocolGameplay.I(p, 0) }; return true; }
            bool own = frame.PacketType == Success;
            if (!own && frame.PacketType != Broadcast) return false;
            int prefix = own ? 36 : 16;
            if (p == null || p.Length < prefix) throw new ProtocolException("Missing item skill header.");
            var result = new ItemUseUpdate { Own = own, PlayerId = ProtocolGameplay.I(p, 0), SkillId = Protocol0104.Read16(p, own ? 24 : 4),
                Type = ProtocolGameplay.I(p, own ? 28 : 8) };
            if (result.PlayerId <= 0 || result.SkillId <= 0) throw new ProtocolException("Invalid item skill identity.");
            result.Effects = ProtocolNanoSkill.ReadEffects(p, prefix, result.Type, ProtocolGameplay.I(p, prefix - 4));
            if (own)
            {
                result.Slot = ProtocolGameplay.I(p, 8);
                if (ProtocolGameplay.I(p, 4) != 1 || result.Slot < 0 || result.Slot >= 50) throw new ProtocolException("Invalid used inventory slot.");
                int type = Protocol0104.Read16(p, 12), id = Protocol0104.Read16(p, 14);
                if (type < 0 || id < 0 || (id > 0 && type != 7)) throw new ProtocolException("Invalid remaining general item.");
                result.Remaining = new GameplayUsedItem(type, id, ProtocolGameplay.I(p, 16), ProtocolGameplay.I(p, 20));
            }
            value = result; return true;
        }
    }
    public sealed partial class FusionClient
    {
        internal Task ConvertNanoAsync(int slot, int id, int style, CancellationToken token) =>
            SendGameplayAsync(ProtocolItemUse.ConvertNano, ProtocolItemUse.ConversionPayload(slot, id, style), token);

        internal Task SummonPresetAsync(int slot, IReadOnlyList<int> ids, CancellationToken token) =>
            SendGameplayAsync(ProtocolItemUse.SummonPreset, ProtocolItemUse.PresetPayload(slot, ids), token);

        public Task OpenChestAsync(int slot, EquipmentItem chest, CancellationToken token = default)
        {
            if (slot < 0 || slot >= 50 || chest.ItemType != 9 || chest.ItemId <= 0)
                throw new ArgumentException("Chest must occupy a main inventory slot.");
            var request = new byte[20];
            ProtocolGameplay.I(request, 0, (int)ItemContainer.Inventory);
            ProtocolGameplay.I(request, 4, slot);
            ProtocolServices.WriteItem(request, 8, chest);
            return SendGameplayAsync(ProtocolItemUse.ChestOpen, request, token);
        }

        public Task UseItemAsync(int slot, int nanoSlot = 0, CancellationToken token = default)
            => SendGameplayAsync(ProtocolItemUse.Request, ProtocolItemUse.Payload(slot, nanoSlot), token);
    }
}
