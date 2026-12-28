using System;
using System.Threading;
using System.Threading.Tasks;

namespace FFOne.Network
{
    internal static class ProtocolLauncher
    {
        internal const uint Request = 0x1300003e, Broadcast = 0x31000076;

        internal static byte[] Movement((int x, int y, int z) position, float horizontalX, float horizontalY, float vertical, int heading)
        {
            long timestamp = System.Diagnostics.Stopwatch.GetTimestamp() * 1000L / System.Diagnostics.Stopwatch.Frequency;
            var payload = Protocol0104.LaunchMotion(position, horizontalX, horizontalY, vertical, heading, timestamp);
            float speed = MathF.Sqrt(horizontalX * horizontalX + horizontalY * horizontalY + vertical * vertical);
            Protocol0104.Write32(payload, 36, (int)(speed * 100));
            return payload;
        }

        internal static WorldUpdate ReadBroadcast(byte[] payload, bool jumpPad)
        {
            Protocol0104.RequireSize(payload, 52);
            int id = Protocol0104.Read32(payload, 40);
            if (id <= 0) throw new ProtocolException("Invalid launch player ID.");
            double x = Protocol0104.Read32(payload, 20), y = Protocol0104.Read32(payload, 24), z = Protocol0104.Read32(payload, 28);
            bool airborne = x != 0 || y != 0 || z != 0;
            // JUMPPAD carries a direction byte instead of LAUNCHER's speed at offset 36.
            int speed = jumpPad ? (int)Math.Min(int.MaxValue, Math.Sqrt(x * x + y * y + z * z))
                : Math.Max(0, Protocol0104.Read32(payload, 36));
            return new WorldUpdate
            {
                Kind = WorldUpdateKind.Move,
                HasHeading = true,
                Entity = new WorldEntity
                {
                    Kind = WorldEntityKind.Player, Id = id,
                    X = Protocol0104.Read32(payload, 8), Y = Protocol0104.Read32(payload, 12),
                    Z = Protocol0104.Read32(payload, 16), Angle = Protocol0104.Read32(payload, 32),
                    Speed = speed, Jumping = airborne, LauncherFlight = !jumpPad && airborne,
                    ServerTime = unchecked((ulong)Protocol0104.Read64(payload, 44))
                }
            };
        }
    }

    public sealed partial class FusionClient
    {
        internal Task SendLauncherAsync(byte[] payload, CancellationToken cancellation) =>
            SendGameplayAsync(ProtocolLauncher.Request, payload, cancellation);
    }
}
