using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace FFOne.Network
{
    // Voice is a local presentation preference. Protocol 0104 has no voice field.
    internal enum AvatarVoice { Auto, Male, Female }

    // Protocol coordinates are centimetres, with Z up. Renderers convert to Unity metres (X,Z,Y).
    public sealed class CharacterInfo
    {
        public long Uid { get; internal set; }
        public int Slot { get; internal set; }
        public int Guide { get; internal set; } = 5;
        public int Level { get; internal set; }
        public string FirstName { get; internal set; } = "";
        public string LastName { get; internal set; } = "";
        public string DisplayName => (FirstName + " " + LastName).Trim();
        internal AvatarVoice Voice { get; set; }
        internal bool MaleVoice => UsesMaleVoice(Voice, Style.Gender);
        internal static bool UsesMaleVoice(AvatarVoice voice, int gender) =>
            voice == AvatarVoice.Male || voice == AvatarVoice.Auto && gender == 1;
        public CharacterStyle Style { get; internal set; } = new CharacterStyle();
        public EquipmentItem[] Equipment { get; internal set; } = new EquipmentItem[9];
        public int X { get; internal set; }
        public int Y { get; internal set; }
        public int Z { get; internal set; }
        public byte[] RawData { get; internal set; }
    }

    public sealed class CharacterStyle
    {
        // Hair and eyes retain their original indices. Bit 24 tags a literal RGB value,
        // including black and the dark blues which overlap palette indices.
        internal const int RgbTag = 0x01000000;
        internal static bool IsRgb(int color) => (color >> 24) == 1;

        public int NameCheck;
        public int Gender = 1;
        public int FaceStyle = 1;
        public int HairStyle = 1;
        public int HairColor = 1;
        public int SkinColor = 1;
        public int EyeColor = 1;
        public int Height = 1;
        public int Body = 1;
        public int Class;
        public bool AppearanceComplete;
        public bool TutorialComplete;
        public bool Payzone;
    }

    public struct EquipmentItem
    {
        public int ItemType;
        public int ItemId;
        public int Option;
        public int TimeLimit;
    }

    public sealed class CharacterCreation
    {
        public int Slot = 1;
        public bool PlayerOnly;
        public string FirstName = "";
        public string LastName = "";
        public int FirstNameCode;
        public int MiddleNameCode;
        public int LastNameCode;
        public CharacterStyle Style = new CharacterStyle();
        // IDs come from the accepted starter item tables, never UI row indices.
        public int UpperBodyId;
        public int LowerBodyId;
        public int FootId;
        public int UpperBodyIndex;
        public int LowerBodyIndex;
        public int FootIndex;
        public int FaceStyleIndex;
        public int HairStyleIndex;
        // A roster entry with AppearanceComplete=false can resume after a disconnect.
        public long ExistingUid;
    }

    internal sealed class WorldClock
    {
        const int UnitsPerMinute = 5_000;
        const int MinutesPerDay = 24 * 60;
        const int DayStart = 6 * 60, NightStart = 22 * 60;
        const int DayMsPerMinute = 250, NightMsPerMinute = 7_500;
        const int DayMs = (NightStart - DayStart) * DayMsPerMinute;
        const int CycleMs = DayMs + (MinutesPerDay - NightStart + DayStart) * NightMsPerMinute;
        readonly double cycleOffsetMs;
        (int phase, double minutesPerSecond)? manualRate;
        readonly Stopwatch elapsed = Stopwatch.StartNew();

        internal WorldClock(int phase)
        {
            if (phase < 0 || phase >= MinutesPerDay * UnitsPerMinute)
                throw new ProtocolException("World time is outside the day.");

            // The shard counts real time from 06:00, with midnight inside the night interval.
            if (phase < DayStart * UnitsPerMinute) phase += MinutesPerDay * UnitsPerMinute;
            cycleOffsetMs = phase < NightStart * UnitsPerMinute
                ? (phase - DayStart * UnitsPerMinute) * (double)DayMsPerMinute / UnitsPerMinute
                : DayMs + (phase - NightStart * UnitsPerMinute) * (double)NightMsPerMinute / UnitsPerMinute;
        }

        // Anchor at network receipt so load screens and timeScale do not pause the clock.
        internal void Synchronize(byte[] payload)
        {
            if (payload.Length != 8) throw new ProtocolException("Invalid world rate size.");
            int sample = Protocol0104.Read32(payload, 0);
            float minutes = BitConverter.Int32BitsToSingle(Protocol0104.Read32(payload, 4));
            if (sample < 0 || sample >= MinutesPerDay * UnitsPerMinute ||
                !float.IsFinite(minutes) || minutes < 0)
                throw new ProtocolException("Invalid world rate.");
            lock (elapsed)
            {
                manualRate = (sample, minutes);
                elapsed.Restart();
            }
        }

        internal int MinuteOfDay => (int)Minutes;
        internal float Hour => (float)(Minutes / 60);
        double Minutes
        {
            get { lock (elapsed) return MinutesAfter(elapsed.ElapsedMilliseconds); }
        }
        internal int MinuteAfter(long elapsedMilliseconds) => (int)MinutesAfter(elapsedMilliseconds);
        double MinutesAfter(long ms)
        {
            if (manualRate is { } rate)
                return (rate.phase + ms * rate.minutesPerSecond * (UnitsPerMinute / 1000)) / UnitsPerMinute % MinutesPerDay;

            double cycleMs = (cycleOffsetMs + ms % CycleMs) % CycleMs;
            return cycleMs < DayMs
                ? DayStart + cycleMs / DayMsPerMinute
                : (NightStart + (cycleMs - DayMs) / NightMsPerMinute) % MinutesPerDay;
        }
    }

    public sealed class WorldEntry
    {
        public int PlayerId { get; internal set; }
        public long CharacterUid { get; internal set; }
        public int X { get; internal set; }
        public int Y { get; internal set; }
        public int Z { get; internal set; }
        public int Angle { get; internal set; }
        public int UserLevel { get; internal set; } = 100;
        public int Level { get; internal set; }
        public int Hp { get; internal set; }
        public int FusionMatter { get; internal set; }
        public int MapNumber { get; internal set; }
        public ulong ServerTime { get; internal set; }
        internal WorldClock Clock { get; set; }
        public byte[] RawLoadData { get; internal set; }
        internal bool FullUi;
        internal volatile bool FullUiPending;
        public IReadOnlyList<ProtocolFrame> BootstrapPackets { get; internal set; }
    }

    public sealed class ProtocolFrame
    {
        public uint PacketType { get; }
        public byte[] Payload { get; }
        public ProtocolFrame(uint packetType, byte[] payload) { PacketType = packetType; Payload = payload; }
    }

    public enum NetworkEventKind { Packet, Disconnected }

    /// <summary>Authoritative GOTO position in protocol centimetres (Z up); preserves the current heading and map.</summary>
    public sealed class PlayerPosition
    {
        public int X { get; }
        public int Y { get; }
        public int Z { get; }
        internal PlayerPosition(int x, int y, int z) { X = x; Y = y; Z = z; }
    }

    public sealed class NetworkEvent
    {
        public NetworkEventKind Kind { get; }
        public bool IsShard { get; }
        public ProtocolFrame Frame { get; }
        public string Message { get; }
        public PlayerPosition PlayerPosition { get; }
        internal long ShardGeneration { get; }
        internal NetworkEvent(bool shard, ProtocolFrame frame, long generation = 0)
        {
            Kind = NetworkEventKind.Packet; IsShard = shard; Frame = frame; Message = "";
            ShardGeneration = generation;
            if (shard && frame.PacketType == PacketId.GotoSuccess)
                PlayerPosition = Protocol0104.DecodePlayerPosition(frame.Payload);
        }
        internal NetworkEvent(bool shard, Exception error, long generation = 0)
        { Kind = NetworkEventKind.Disconnected; IsShard = shard; Message = error.Message; ShardGeneration = generation; }
    }

    public sealed class ProtocolException : IOException
    {
        public ProtocolException(string message) : base(message) { }
    }

    public sealed class ServerRejectedException : IOException
    {
        public string Phase { get; }
        public int ErrorCode { get; }
        public ServerRejectedException(string phase, int code) : base($"{phase}: server error {code}.")
        { Phase = phase; ErrorCode = code; }
    }
}
