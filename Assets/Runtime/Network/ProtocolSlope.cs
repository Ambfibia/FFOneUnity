using System;
using System.Threading;
using System.Threading.Tasks;

namespace FFOne.Network
{
    internal static class ProtocolSlope
    {
        internal const uint Request = 0x13000041, Broadcast = 0x31000079;

        internal static byte[] Movement((int x, int y, int z) position, int heading, int speed, byte keys,
            (float x, float y, float z) drift, int slopeId)
        {
            // SLOPE leaves iCliTime zero. The drift vector is unscaled and in server-axis order.
            var payload = new byte[48];
            Protocol0104.Write32(payload, 8, position.x);
            Protocol0104.Write32(payload, 12, position.y);
            Protocol0104.Write32(payload, 16, position.z);
            Protocol0104.Write32(payload, 20, heading);
            Protocol0104.Write32(payload, 24, speed);
            payload[28] = keys;
            Protocol0104.Write32(payload, 32, BitConverter.SingleToInt32Bits(drift.x));
            Protocol0104.Write32(payload, 36, BitConverter.SingleToInt32Bits(drift.y));
            Protocol0104.Write32(payload, 40, BitConverter.SingleToInt32Bits(drift.z));
            Protocol0104.Write32(payload, 44, slopeId);
            return payload;
        }

        internal static WorldUpdate ReadBroadcast(byte[] payload)
        {
            Protocol0104.RequireSize(payload, 60);
            int id = Protocol0104.Read32(payload, 32);
            int slopeId = Protocol0104.Read32(payload, 56);
            if (id <= 0 || slopeId <= 0) throw new ProtocolException("Invalid slope movement.");
            return new WorldUpdate
            {
                Kind = WorldUpdateKind.Move,
                HasHeading = true,
                Entity = new WorldEntity
                {
                    Kind = WorldEntityKind.Player, Id = id, SlopeId = slopeId,
                    X = Protocol0104.Read32(payload, 8), Y = Protocol0104.Read32(payload, 12),
                    Z = Protocol0104.Read32(payload, 16), Angle = Protocol0104.Read32(payload, 20),
                    Speed = Math.Max(0, Protocol0104.Read32(payload, 24)),
                    ServerTime = unchecked((ulong)Protocol0104.Read64(payload, 36))
                }
            };
        }
    }

    public sealed partial class FusionClient
    {
        internal Task SendSlopeAsync(byte[] payload, CancellationToken cancellation) =>
            SendGameplayAsync(ProtocolSlope.Request, payload, cancellation);
    }
}
