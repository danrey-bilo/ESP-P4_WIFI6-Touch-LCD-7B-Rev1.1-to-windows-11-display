using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Ports;
using System.Text;

namespace P4Display;

internal sealed class FrameRejected(int code) : Exception($"P4 rejected the frame (code {code}).")
{
    internal int Code => code;
}

internal sealed class Link : IDisposable
{
    readonly SerialPort port;
    readonly Thread reader;
    readonly ManualResetEventSlim ready = new();
    readonly BlockingCollection<(uint Id, int Status)> replies = new(16);
    volatile bool stopping;
    volatile Exception? fault;
    uint seq;
    readonly string? expectedMac;
    string? identity;
    internal bool TouchPresent { get; private set; }
    internal bool NativeFrames { get; private set; }
    internal volatile Action<string[]>? OnTouch;
    internal readonly AutoResetEvent TouchWake = new(false);
    bool pressed;
    internal string PortName => port.PortName;

    Link(UsbPort usb)
    {
        expectedMac = usb.Mac;
        port = new SerialPort(usb.Name, 4000000)
        {
            ReadTimeout = 100,
            WriteTimeout = 4500,
            DtrEnable = false,
            RtsEnable = false,
            Handshake = Handshake.None,
            ReadBufferSize = 16384,
            WriteBufferSize = 65536
        };
        reader = new Thread(ReadLoop) { IsBackground = true, Name = "P4 USB receive", Priority = ThreadPriority.AboveNormal };
        try
        {
            port.Open();
            reader.Start();
        }
        catch { TouchWake.Dispose(); ready.Dispose(); replies.Dispose(); port.Dispose(); throw; }
    }

    internal static Link Connect(UsbPort usb, CancellationToken cancel)
    {
        var link = new Link(usb);
        try
        {
            link.Identify(cancel);
            return link;
        }
        catch
        {
            link.Dispose();
            throw;
        }
    }

    internal static BoardBinding Pair(UsbPort selected)
    {
        if (!UsbPort.Connected().Contains(selected))
            throw new IOException("The connected USB devices changed. Refresh the list.");
        using var link = Connect(selected, CancellationToken.None);
        link.Send(Wire.Idle);
        return new BoardBinding(link.identity!, selected.Bridge);
    }

    internal void Verify(uint crc) =>
        Send(Wire.Ping, new Rectangle(4, 0, (ushort)crc, (ushort)(crc >> 16)));

    void Identify(CancellationToken cancel)
    {
        if (!ready.Wait(6500, cancel)) throw new TimeoutException("No response from P4. Check the USB-C cable and firmware.");
        Check();
        Send(Wire.Ping, new Rectangle(3, 0, 0, 0));
        if (!NativeFrames) throw new IOException("Update the P4 firmware to enable full frames.");
    }

    void Check()
    {
        if (fault is { } error) throw new IOException("USB disconnected", error);
    }

    internal uint Send(uint format, Rectangle r = default, ReadOnlyMemory<byte> body = default)
    {
        Check();
        if (++seq == 0) ++seq;
        var data = Wire.Packet(seq, format, r, body.Span);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            port.Write(data, 0, data.Length);
            var timer = Stopwatch.StartNew();
            int timeout = 650 + data.Length / 200;
            while (timer.ElapsedMilliseconds < timeout)
            {
                Check();
                if (!replies.TryTake(out var ack, 80) || ack.Id != seq) continue;
                if (ack.Status == 0) return seq;
                if (ack.Status is 1 or 9) break;
                throw new FrameRejected(ack.Status);
            }
        }
        throw new TimeoutException("P4 did not acknowledge the frame.");
    }

    void Handle(string line)
    {
        var parts = Wire.Parse(line);
        if (Wire.AcceptsReady(parts, identity ?? expectedMac) && parts != null)
        {
            identity = parts[2];
            TouchPresent = parts[5] is "93" or "20";
            ready.Set();
        }
        else if (ready.IsSet && parts != null && Wire.IsAck(parts, identity, out var id, out var error))
        {
            if (id == 1 && error == 0 && parts.Length == 7 && parts[6] == "V3") NativeFrames = true;
            replies.TryAdd((id, error));
        }
        else if (parts is ["P4D1", "T", var count, ..] && NativeFrames)
        {
            OnTouch?.Invoke(parts);
            if (pressed || count != "0") TouchWake.Set();
            pressed = count != "0";
        }
    }

    void ReadLoop()
    {
        var bytes = new byte[512];
        var line = new StringBuilder(160);
        try
        {
            while (!stopping)
            {
                int n;
                try { n = port.Read(bytes, 0, bytes.Length); }
                catch (TimeoutException) { continue; }
                if (n <= 0) throw new EndOfStreamException();
                for (int i = 0; i < n; ++i)
                {
                    var c = (char)bytes[i];
                    if (c == '\n') { Handle(line.ToString()); line.Clear(); }
                    else if (line.Length < 150 && c >= 32 && c <= 126) line.Append(c);
                    else line.Clear();
                }
            }
        }
        catch (Exception ex) { fault = ex; ready.Set(); }
    }

    public void Dispose()
    {
        stopping = true;
        reader.Join(350);
        try { port.Dispose(); } catch (IOException) { }
        if (reader.Join(500)) { TouchWake.Dispose(); ready.Dispose(); replies.Dispose(); }
    }
}
