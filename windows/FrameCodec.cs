using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;

namespace P4Display;

// The host mirrors both P4 framebuffers in native panel precision. Only a
// successful acknowledgement advances the reference images on either end.
internal sealed class FrameCodec
{
    const int Width = Wire.Width, Height = Wire.Height, Pixels = Width * Height;
    ushort[] current = new ushort[Pixels], front = new ushort[Pixels], back = new ushort[Pixels];
    readonly byte[] commands = new byte[4 + Height * (10 + 2 * Width)];
    readonly Dictionary<int, int> rows = new(Height);
    readonly MemoryStream encoded = new();
    uint reference;
    bool backValid;
    internal uint Checksum => Wire.Crc(MemoryMarshal.AsBytes(front.AsSpan()));
    // The payload borrows encoded until the next Encode or Key call.
    internal readonly record struct Frame(uint Type, ReadOnlyMemory<byte> Body);

    internal void Reset()
    {
        reference = 0;
        backValid = false;
    }

    static Vector<uint> ConvertPixels(Vector<uint> v) =>
        ((v >> 8) & new Vector<uint>(0xf800)) | ((v >> 5) & new Vector<uint>(0x07e0)) |
        ((v >> 3) & new Vector<uint>(0x001f));

    internal unsafe bool Capture(Bitmap image)
    {
        var bitmap = image.LockBits(Wire.Full, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            for (int y = 0; y < Height; y++)
            {
                var source = new ReadOnlySpan<uint>((byte*)bitmap.Scan0 + y * bitmap.Stride, Width);
                var dest = current.AsSpan(y * Width, Width);
                for (int x = 0; x < Width; x += Vector<ushort>.Count)
                {
                    var lo = ConvertPixels(new Vector<uint>(source[x..]));
                    var hi = ConvertPixels(new Vector<uint>(source[(x + Vector<uint>.Count)..]));
                    Vector.Narrow(lo, hi).CopyTo(dest[x..]);
                }
            }
        }
        finally { image.UnlockBits(bitmap); }
        return reference == 0 || !current.AsSpan().SequenceEqual(front);
    }

    static int Hash(ReadOnlySpan<ushort> row)
    {
        var hash = new HashCode();
        hash.AddBytes(MemoryMarshal.AsBytes(row));
        return hash.ToHashCode();
    }

    int Pack()
    {
        BinaryPrimitives.WriteUInt32LittleEndian(commands, reference);
        int p = 4;
        rows.Clear();
        for (int y = 0; y < Height; y++) rows[Hash(front.AsSpan(y * Width, Width))] = y;
        for (int y = 0; y < Height; y++)
        {
            var line = current.AsSpan(y * Width, Width);
            var prior = back.AsSpan(y * Width, Width);
            int tag = p;
            p += 2;
            if (backValid && line.SequenceEqual(prior))
            {
                commands[tag] = commands[tag + 1] = 0;
                continue;
            }
            // Hash only locates a candidate. Always compare every pixel before copying.
            if (rows.TryGetValue(Hash(line), out var src) && line.SequenceEqual(front.AsSpan(src * Width, Width)))
            {
                BinaryPrimitives.WriteUInt16LittleEndian(commands.AsSpan(tag), (ushort)(src + 1));
                continue;
            }
            commands[tag] = commands[tag + 1] = 255;
            p += 8;
            ulong mask = 0;
            for (int x = 0; x < Width; x += 16)
            {
                var span = line.Slice(x, 16);
                if (backValid && span.SequenceEqual(prior.Slice(x, 16))) continue;
                mask |= 1UL << (x / 16);
                MemoryMarshal.AsBytes(span).CopyTo(commands.AsSpan(p));
                p += 32;
            }
            BinaryPrimitives.WriteUInt64LittleEndian(commands.AsSpan(tag + 2), mask);
        }
        return p;
    }

    ReadOnlyMemory<byte> Compress(ReadOnlySpan<byte> data)
    {
        encoded.SetLength(0);
        var level = data.Length >= 70000 ? CompressionLevel.Optimal : CompressionLevel.Fastest;
        using (var z = new ZLibStream(encoded, level, true)) z.Write(data);
        return encoded.GetBuffer().AsMemory(0, checked((int)encoded.Length));
    }

    internal Frame Key()
    {
        var pixels = MemoryMarshal.AsBytes(current.AsSpan());
        var z = Compress(pixels);
        return z.Length < pixels.Length ? new(Wire.KeyZlib, z) : new(Wire.KeyRaw, pixels.ToArray());
    }

    internal Frame Encode()
    {
        if (reference == 0) return Key();
        int n = Pack();
        if (n > Pixels * 2) return Key();
        var z = Compress(commands.AsSpan(0, n));
        return z.Length < Pixels * 2 ? new(Wire.Delta, z) : Key();
    }

    internal void Confirm(uint seq, uint type)
    {
        (back, front, current) = (front, current, back);
        reference = seq;
        backValid = type == Wire.Delta;
    }
}
