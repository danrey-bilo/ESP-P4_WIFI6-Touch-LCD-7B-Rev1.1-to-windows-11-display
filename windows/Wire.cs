using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace P4Display;

internal static class Wire
{
    internal const int Width = 1024, Height = 600;
    internal const uint Ping = 0, Idle = 3;
    internal const uint KeyZlib = 5, KeyRaw = 6, Delta = 7;
    internal static readonly Rectangle Full = new(0, 0, Width, Height);
    static readonly uint[] Table = Enumerable.Range(0, 256).Select(i =>
    {
        uint v = (uint)i;
        for (int bit = 0; bit < 8; bit++) v = (v >> 1) ^ ((v & 1) == 1 ? 0xedb88320u : 0);
        return v;
    }).ToArray();

    internal static uint Crc(ReadOnlySpan<byte> data, uint initial = 0)
    {
        var crc = ~initial;
        foreach (byte value in data) crc = Table[(byte)(crc ^ value)] ^ (crc >> 8);
        return ~crc;
    }

    internal static byte[] Packet(uint seq, uint type, Rectangle r, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > 2 * Width * Height) throw new InvalidDataException("Frame exceeds the maximum size.");
        var data = new byte[28 + payload.Length];
        "P4D1"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), seq);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), checked((ushort)r.X));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10), checked((ushort)r.Y));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), checked((ushort)r.Width));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), checked((ushort)r.Height));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), type);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), Crc(payload, Crc(data.AsSpan(0, 24))));
        payload.CopyTo(data.AsSpan(28));
        return data;
    }

    internal static bool IsMac(string? value) => value is { Length: 12 } && value.All(char.IsAsciiHexDigit);

    internal static bool AcceptsReady(string[]? parts, string? expected) =>
        parts is ["P4D1", "R", var id, "1024", "600", "93" or "20" or "0"] &&
        IsMac(id) && (expected == null || id.Equals(expected, StringComparison.OrdinalIgnoreCase));

    internal static bool IsAck(string[]? message, string? identity, out uint id, out int status)
    {
        id = 0;
        status = 0;
        return identity != null && message is ["P4D1", "A", var number, var code, _, var sender, ..] &&
            (message.Length == 6 || (message.Length == 7 && message[6] == "V3")) &&
            sender == identity && uint.TryParse(number, out id) && id != 0 && int.TryParse(code, out status);
    }

    internal static string[]? Parse(string line)
    {
        int split = line.LastIndexOf(' ');
        if (!line.StartsWith("P4D1 ") || split < 6 || split + 9 != line.Length ||
            !uint.TryParse(line.AsSpan(split + 1), NumberStyles.HexNumber, null, out uint crc) ||
            Crc(Encoding.ASCII.GetBytes(line[..split])) != crc) return null;
        return line[..split].Split(' ');
    }
}
