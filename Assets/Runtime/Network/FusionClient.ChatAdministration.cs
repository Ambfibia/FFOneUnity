using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace FFOne.Network
{
    public sealed partial class FusionClient
    {
        internal Task EditWorldAsync(byte[] payload, CancellationToken token) =>
            SendGameplayAsync(ProtocolAdministration.EditWorld, payload, token);

        internal Task SendAdministrationAsync(string name, string[] args, int selectedNpc,
            (int x, int y, int z) shiny, CancellationToken token)
        {
            var request = ProtocolAdministration.Request(name, args, World.PlayerId, selectedNpc, shiny);
            return SendGameplayAsync(request.PacketType, request.Payload, token);
        }
    }

    internal static class ProtocolAdministration
    {
        internal const uint EditWorld = 0x130000b0, EditReply = 0x31000150, MissionEdit = 0x31000151;
        internal const uint NpcDialogueEdit = 0x31000158, Achievement = 0x3100015b;
        internal const uint Announcement = 0x310000c2, Location = 0x310000c7, Rates = 0x3100012c;
        internal const uint Channels = 0x310000fa, CurrentChannel = 0x310000fb,
            ChannelFailed = 0x310000fc, ChannelChanged = 0x310000fd;

        static int Number(string text, int min = int.MinValue, int max = int.MaxValue)
        {
            if (!int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value) ||
                value < min || value > max) throw new FormatException();
            return value;
        }

        // Location, kick, mute and both ends of a teleport share this 72-byte 0104 layout.
        static void Target(byte[] bytes, int offset, string kind, string[] args)
        {
            switch (kind)
            {
                case "i" when args.Length == 1:
                    Protocol0104.Write32(bytes, offset + 4, Number(args[0], 1));
                    break;
                case "ui" when args.Length == 1:
                    if (!long.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out long uid) ||
                        uid <= 0) throw new FormatException();
                    Protocol0104.Write32(bytes, offset, 2);
                    Protocol0104.Write64(bytes, offset + 64, uid);
                    break;
                case "n" when args.Length is 2 or 3:
                    Protocol0104.Write32(bytes, offset, 1);
                    Protocol0104.WriteUtf16(bytes, offset + 8, 10, args[0]);
                    Protocol0104.WriteUtf16(bytes, offset + 28, 18, string.Join(" ", args, 1, args.Length - 1));
                    break;
                default:
                    throw new FormatException();
            }
        }

        internal static ProtocolFrame Request(string name, string[] args, int playerId, int selectedNpc = 0,
            (int x, int y, int z) shiny = default)
        {
            int count = args.Length;
            switch (name)
            {
                case "motd":
                case "announce":
                case "bcast":
                    return Broadcast(name == "motd", args);
                case "summon" when count is 1 or 2:
                    // The count is i16 followed by two zero padding bytes.
                    return new ProtocolFrame(0x13000045, ProtocolTravel.Words(Number(args[0], 1),
                        count == 2 ? Number(args[1], 1, 100) : 1));
                case "groupsummon" when count == 1:
                    return new ProtocolFrame(0x13000056, ProtocolTravel.Words(Number(args[0], 0)));
                case "summonshiny" when count == 1:
                    return new ProtocolFrame(0x13000061, ProtocolTravel.Words(Number(args[0], 1), shiny.x, shiny.y, shiny.z));
                case "unsummon" when count == 1 || count == 0 && selectedNpc > 0:
                    return new ProtocolFrame(0x13000046, ProtocolTravel.Words(count == 1 ? Number(args[0], 1) : selectedNpc));
                case "invisible" or "invulnerable" or "gmmarker" when count == 0:
                    int flag = name == "invisible" ? ProtocolWorld.InvisibleToMobsFlag : name == "invulnerable" ? 4 : 1;
                    return new ProtocolFrame(0x1300006a, ProtocolTravel.Words(playerId, flag));
                case "rateT" or "rateF" when count is 0 or 2:
                    return new ProtocolFrame(0x130000a3, ProtocolTravel.Words(count == 0 ? 0 : 1, name == "rateT" ? 0 : 1,
                        count == 0 ? 0 : Number(args[0], 0, 4), count == 0 ? 0 : Number(args[1], 0, 1000)));
                case "chnum" or "chinfo" when count == 0:
                    return new ProtocolFrame(name == "chnum" ? 0x1300008bu : 0x1300008au, new byte[1]);
                case "chwarp" when count == 1:
                    return new ProtocolFrame(0x1300008c, ProtocolTravel.Words(Number(args[0], 1, byte.MaxValue), 0));
                // RustyFusion has no REQ_PC_WARP_TO_PC handler. Its GM teleport supports two ID targets.
                case "warptopc" when count == 1:
                    return Teleport("teleport_i_i", new[] { playerId.ToString(), args[0] }, playerId);
            }

            var parts = name.Split('_');
            switch (parts[0])
            {
                case "locate":
                    var locate = new byte[72];
                    Target(locate, 0, parts[1], args);
                    return new ProtocolFrame(0x1300006e, locate);
                case "kick":
                    var kick = new byte[76];
                    Protocol0104.Write32(kick, 0, playerId);
                    Target(kick, 4, parts[1], args);
                    return new ProtocolFrame(0x1300006c, kick);
                case "mute":
                    var mute = new byte[80];
                    Target(mute, 0, parts[1], args);
                    Protocol0104.Write32(mute, 72, parts[2] == "on" ? 1 : 0);
                    mute[76] = 64;
                    return new ProtocolFrame(0x13000082, mute);
                case "unstick" or "teleport" or "teleport2me" or "teleportXYZ" or "teleportMapXYZ":
                    return Teleport(name, args, playerId);
                default:
                    throw new FormatException();
            }
        }

        static ProtocolFrame Broadcast(bool motd, string[] args)
        {
            int header = motd ? 1 : 3;
            if (args.Length <= header || !args[header].StartsWith("-", StringComparison.Ordinal))
                throw new FormatException();
            string message = string.Join(" ", args, header, args.Length - header).Substring(1).TrimStart();
            if (message.Length == 0) throw new FormatException();
            var bytes = new byte[motd ? 1026 : 1032];
            bytes[motd ? 0 : 1] = (byte)Number(args[motd ? 0 : 1], 0, sbyte.MaxValue);
            if (!motd)
            {
                // RustyFusion AreaType names differ from the original client tokens.
                bytes[0] = args[0] switch
                {
                    "area" => 0, "shard" => 1, "world" => 2, "global" => 3,
                    _ => (byte)Number(args[0], 0, 3)
                };
                Protocol0104.Write32(bytes, 4, Number(args[2], 0));
            }
            Protocol0104.WriteUtf16(bytes, motd ? 2 : 8, 512, message);
            return new ProtocolFrame(motd ? 0x13000072u : 0x1300006fu, bytes);
        }

        static ProtocolFrame Teleport(string name, string[] args, int playerId)
        {
            var bytes = new byte[172];
            Protocol0104.Write32(bytes, 0, playerId);
            string[] parts = name.Split('_');
            int mode;
            switch (parts[0])
            {
                case "unstick":
                    mode = 4;
                    if (parts.Length == 1)
                    {
                        if (args.Length != 0) throw new FormatException();
                        Protocol0104.Write32(bytes, 8, playerId);
                    }
                    else Target(bytes, 4, parts[1], args);
                    break;
                case "teleport2me":
                    mode = 2;
                    Target(bytes, 4, parts[1], args);
                    break;
                case "teleport":
                    mode = 3;
                    if (name == "teleport_n_n")
                    {
                        string[] names = string.Join(" ", args).Split(';');
                        if (names.Length != 2) throw new FormatException();
                        Target(bytes, 4, "n", names[0].Split(' ', StringSplitOptions.RemoveEmptyEntries));
                        Target(bytes, 100, "n", names[1].Split(' ', StringSplitOptions.RemoveEmptyEntries));
                    }
                    else
                    {
                        if (args.Length < 2) throw new FormatException();
                        Target(bytes, 4, parts[1], new[] { args[0] });
                        Target(bytes, 100, parts[2], args[1..]);
                    }
                    break;
                default:
                    mode = parts[0] == "teleportMapXYZ" ? 1 : 0;
                    int coordinates = 3 + mode;
                    bool byName = parts[1] == "n";
                    if (args.Length <= coordinates || !byName && args.Length != coordinates + 1)
                        throw new FormatException();
                    Target(bytes, 4, parts[1], byName ? args[coordinates..] : new[] { args[0] });
                    int start = byName ? 0 : 1;
                    if (mode == 1) Protocol0104.Write32(bytes, 84, Number(args[start++], 0));
                    for (int i = 0; i < 3; i++)
                        Protocol0104.Write32(bytes, 88 + 4 * i, checked(Number(args[start + i]) * 100));
                    break;
            }
            Protocol0104.Write32(bytes, 76, mode);
            return new ProtocolFrame(0x1300006d, bytes);
        }
    }
}
