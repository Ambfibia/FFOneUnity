#if UNITY_EDITOR || DEBUG
using FFOne.Network;

namespace FFOne.UI
{
    /// <summary>Explicit offline fixture for rendering tests; never applied to an authenticated session.</summary>
    public static class GameplayUiValidationData
    {
        public static WorldEntry Entry()
        {
            var load = new byte[2688];
            load[81] = 1;
            Protocol0104.Write16(load, 86, 5); // Actual Computress guide identity for offline UI validation.
            Protocol0104.Write64(load, 4, 9001);
            Protocol0104.WriteUtf16(load, 14, 9, "UI");
            Protocol0104.WriteUtf16(load, 32, 17, "Validation");
            Protocol0104.Write32(load, 104, 12345);
            Protocol0104.Write32(load, 96, 25); Protocol0104.Write32(load, 100, 50);
            for (int nano = 1; nano <= 3; nano++)
            {
                Protocol0104.Write16(load, 1444 + nano * 6, nano);
                Protocol0104.Write16(load, 1446 + nano * 6, 1);
                Protocol0104.Write16(load, 1448 + nano * 6, nano * 30);
                Protocol0104.Write16(load, 1666 + (nano - 1) * 2, nano);
            }
            Protocol0104.Write16(load, 1672, -1);
            // Starter clothing IDs exist in the accepted item catalog. Protocol slot/type ownership is retained.
            Item(load, 136 + 1 * 12, 1, 1, 1);
            Item(load, 244, 1, 1, 1);
            Item(load, 244 + 49 * 12, 2, 1, 1);
            Protocol0104.Write32(load, 2032, 2248);
            Protocol0104.Write32(load, 2500, 2248);
            return new WorldEntry { PlayerId = 90, CharacterUid = 9001, Level = 1, Hp = 700,
                FusionMatter = 2500, MapNumber = 0, RawLoadData = load, Clock = new WorldClock(3_600_000) };
        }

        static void Item(byte[] bytes, int offset, short type, short id, int option)
        {
            bytes[offset] = (byte)type; bytes[offset + 1] = (byte)(type >> 8);
            bytes[offset + 2] = (byte)id; bytes[offset + 3] = (byte)(id >> 8);
            Protocol0104.Write32(bytes, offset + 4, option);
        }

        internal static ProtocolFrame MoveAcknowledgement()
        {
            var bytes = new byte[40];
            Protocol0104.Write32(bytes, 0, (int)ItemContainer.Inventory);
            Protocol0104.Write32(bytes, 4, 0);
            Protocol0104.Write32(bytes, 20, (int)ItemContainer.Inventory);
            Protocol0104.Write32(bytes, 24, 1);
            Protocol0104.Write16(bytes, 28, 1); Protocol0104.Write16(bytes, 30, 1);
            return new ProtocolFrame(ProtocolInventory.MoveSuccess, bytes);
        }

        internal static void PopulateContacts(GameplayUiController ui)
        {
            var friends = new[]
            {
                new FriendInfo { Slot = 7, Uid = 9002, PlayerId = 91, State = 1, First = "Luna", Last = "Aurora" },
                new FriendInfo { Slot = 8, Uid = 9003, First = "Max", Last = "Stone" },
                new FriendInfo { Slot = 9, Uid = 9004, First = "Nova", Last = "West", Blocked = true },
                new FriendInfo { Slot = 10, Uid = 9005, First = "Alex", Last = "North" }
            };
            ui.Social.Apply(new SocialUpdate { Type = ProtocolSocial.List, Friends = friends });
            var roster = new byte[12 + 2 * 112];
            Protocol0104.Write32(roster, 4, 2);
            Member(12, 90, 9001, "UI", "Validation", 1, 700);
            Member(124, friends[0].PlayerId, friends[0].Uid, friends[0].First, friends[0].Last, 7, 520);
            ui.ReceiveSocial(new ProtocolFrame(ProtocolSocial.Members, roster));

            void Member(int offset, int id, long uid, string first, string last, int level, int hp)
            {
                Protocol0104.Write32(roster, offset, id);
                Protocol0104.Write64(roster, offset + 4, uid);
                Protocol0104.WriteUtf16(roster, offset + 14, 9, first);
                Protocol0104.WriteUtf16(roster, offset + 32, 17, last);
                Protocol0104.Write16(roster, offset + 68, level);
                Protocol0104.Write32(roster, offset + 72, hp);
                Protocol0104.Write32(roster, offset + 76, 700);
            }
        }

        public static GameplayUiSession Session()
        {
            var result = new GameplayUiSession(_ => new GameplayLevelLimits(1000, 10000));
            result.SetWorld(Entry());
            return result;
        }
    }
}
#endif
