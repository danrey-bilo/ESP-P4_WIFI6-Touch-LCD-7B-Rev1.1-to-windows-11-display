using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace P4Display;

internal static class Diagnostics
{
    static void Check(bool success, string context)
    {
        if (!success) throw new InvalidDataException(context);
    }

    internal static int Run(string path, bool panel)
    {
        using var report = new StreamWriter(path, false) { AutoFlush = true };
        try
        {
            var archive = Driver.ReadPackage();
            var xml = XDocument.Load(new MemoryStream(archive["vdd_settings.xml"]));
            Check(xml.Descendants("width").Single().Value == "1024" &&
                  xml.Descendants("height").Single().Value == "600", "driver modes");
            report.WriteLine("OK driver archive hash, config and embedded license");
            using (var setup = new Setup())
            {
                static void Prepare(Control control)
                {
                    _ = control.Handle;
                    foreach (Control child in control.Controls) Prepare(child);
                }
                Prepare(setup);
                using var preview = new Bitmap(setup.Width, setup.Height);
                setup.DrawToBitmap(preview, new Rectangle(Point.Empty, setup.Size));
                preview.Save(Path.ChangeExtension(path, "png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            report.WriteLine(Displays.Describe());
            report.WriteLine($"Owned IDD: {Driver.OwnedInstance() ?? "none"}, target: {Displays.Current()?.Name ?? "none"}");
            report.WriteLine("USB: " + string.Join(", ", UsbPort.Connected().Select(p => p.Name)));
            Check(Wire.Crc("123456789"u8) == 0xcbf43926 && Wire.Parse("P4D1 T 0 00000000") == null, "CRC");
            Check(Marshal.SizeOf<Touch.Pointer>() == 96 && Marshal.SizeOf<Touch.Contact>() == 144, "Win32 layouts");
            Check(Touch.Initialize(), "InitializeTouchInjection failed");
            var main = new Rectangle(0, 0, 1920, 1080);
            Check(!Displays.Isolated(Wire.Full, false, [main]), "cloned screen");
            Check(!Displays.Isolated(Wire.Full, true, [new(-1024, 0, 1024, 600)]), "primary");
            Check(Displays.Placement([main], Point.Empty) == new Point(1920, 0), "overlap fallback");
            Check(Displays.Placement([main], new Point(-5000, 0)) == new Point(1920, 0), "disjoint fallback");
            foreach (var p in new Point[] { new(-1024, 0), new(1920, 0), new(128, -600), new(0, 1080) })
            {
                var bounds = new Rectangle(p, Wire.Full.Size);
                Check(Displays.Placement([main], p) == p, "position restore");
                Check(Displays.Isolated(bounds, false, [main]), "extended mode");
                var taps = Touch.Decode("P4D1 T 5 0 0 0 1 1023 599 2 0 599 3 1023 0 4 512 300".Split(' '), bounds)!;
                Check(taps.Count == 5 && taps[1] == p && taps[2] == new Point(p.X + 1023, p.Y + 599), "corner mapping");
                var press = Touch.Changes([], taps, bounds, false);
                var move = Touch.Changes(taps, taps, bounds, false);
                var up = Touch.Changes(taps, [], bounds, false);
                var cancelled = Touch.Changes(taps, [], bounds, true);
                for (int i = 0; i < 5; i++)
                {
                    var c = press[i];
                    Check(c.Pointer.Id == i + 1 && c.Pointer.Flags == 0x10006 &&
                          move[i].Pointer.Flags == 0x20006 && up[i].Pointer.Flags == 0x40000 &&
                          cancelled[i].Pointer.Flags == 0x48000 &&
                          c.Pointer.Pixel == up[i].Pointer.Pixel && bounds.Contains(c.Pointer.Pixel) &&
                          bounds.Contains(Rectangle.FromLTRB(c.Left, c.Top, c.Right, c.Bottom)), "touch phases");
                }
                var mixed = Touch.Changes(new() { [16] = p, [5] = p }, new() { [1] = p, [16] = p }, bounds, false);
                Check(mixed.Length == 3 && mixed[0].Pointer.Id == 1 && mixed[0].Pointer.Flags == 0x10006 &&
                      mixed[1].Pointer.Id == 5 && mixed[1].Pointer.Flags == 0x40000 &&
                      mixed[2].Pointer.Id == 16 && mixed[2].Pointer.Flags == 0x20006, "mixed touch IDs");
            }
            foreach (var invalid in new[] { "1 5 -1 0", "1 5 1024 0", "1 5 0 600", "1 16 1 1", "2 1 1 1 1 1 1", "1 1 1" })
                Check(Touch.Decode(("P4D1 T " + invalid).Split(' '), Wire.Full) == null, "invalid touch");
            report.WriteLine("OK negative origins, five touches, clipping, release, invalid packets, CRC, Win32 layout");

            const string mac = "001122334455";
            var binding = new BoardBinding(mac, "test-bridge");
            var native = new UsbPort("COM7", mac, null);
            var uart = new UsbPort("COM2", null, "test-bridge");
            var other = new UsbPort("COM7", "001122319200", null);
            Check(binding.Match([uart, native]) == native, "prefer native USB");
            Check(binding.Match([other]) == null, "reused port number");
            Check(binding.Match([uart])?.Mac == mac, "UART must check the paired MAC");
            Check(new BoardBinding(mac, null).Match([uart]) == null, "ignore unrelated UART");
            string[] ready = ["P4D1", "R", mac, "1024", "600", "93"];
            Check(Wire.AcceptsReady(ready, mac) && Wire.AcceptsReady(ready, null), "ready handshake");
            Check(!Wire.AcceptsReady(ready, other.Mac) && !Wire.AcceptsReady(null, mac), "wrong board or bad CRC");
            string greeting = string.Join(' ', ready);
            uint crc = Wire.Crc(System.Text.Encoding.ASCII.GetBytes(greeting));
            Check(Wire.AcceptsReady(Wire.Parse($"{greeting} {crc:x8}"), mac), "ready with valid CRC");
            string[] ack = ["P4D1", "A", "1", "0", "93", mac, "V3"];
            Check(Wire.IsAck(ack, mac, out var ackId, out var error) && ackId == 1 && error == 0, "version ACK");
            Check(!Wire.IsAck(ack, null, out _, out _) && !Wire.IsAck(ack, other.Mac, out _, out _), "unexpected sender");
            Check(!Wire.IsAck(ack[..5], mac, out _, out _) && !Wire.IsAck([.. ack, "extra"], mac, out _, out _), "invalid ACK");
            ready[2] = "invalid";
            Check(!Wire.AcceptsReady(ready, null), "malformed board id");
            report.WriteLine("OK USB pairing, MAC mismatch, reused COM, unknown UART and native port priority");

            var tracker = new DisplayPresence.Tracker();
            Check(!tracker.Requested([native], 0), "no session at startup");
            using (var online = new DisplayPresence(native))
            {
                Check(tracker.Requested([native], 100), "paired native USB session");
                Check(!tracker.Requested([], 200), "unplug before the session handle closes");
                Check(tracker.Requested([native], 300), "native USB reconnect");
                Check(!tracker.Requested([other, uart], 400), "different device on the old port");
            }
            Check(!tracker.Requested([native], 500), "lost session cannot reopen the screen");
            using (var online = new DisplayPresence(binding.Match([uart])!))
                Check(tracker.Requested([uart], 600), "paired UART reconnect");
            Check(tracker.Requested([uart], 1000), "short UAC handover on the same board");
            Check(!tracker.Requested([uart], 2100), "session ended while USB stayed attached");
            Check(DeviceNodes.Decide(false, 8, 0) == DeviceNodes.Action.Disable, "remove missing display");
            Check(DeviceNodes.Decide(true, 0, 22) == DeviceNodes.Action.Enable, "enable returning display");
            Check(DeviceNodes.Decide(false, 0, 22) == DeviceNodes.Action.None, "already disabled");
            Check(DeviceNodes.Decide(true, 8, 0) == DeviceNodes.Action.None, "already running");
            Check(DeviceNodes.Decide(true, 0, 10) == DeviceNodes.Action.None, "ignore unrelated device errors");
            report.WriteLine($"OK adapter policy, disconnect, port reuse, exit and reconnect. Adapter available: {Displays.Available()}");

            using var video = new Video();
            using (var g = Graphics.FromImage(video.Image))
            {
                g.Clear(Color.FromArgb(14, 32, 49));
                using var heading = new Font("Segoe UI Semibold", 32);
                using var detail = new Font("Segoe UI", 16);
                using var accent = new SolidBrush(Color.FromArgb(90, 224, 205));
                g.DrawString("P4 Display", heading, Brushes.White, 64, 70);
                g.DrawString("USB-C    /    1024 × 600    /    GT911", detail, accent, 69, 150);
                g.DrawString("Windows display test", detail, Brushes.White, 69, 256);
                g.DrawRectangle(Pens.White, 0, 0, 1023, 599);
                for (int i = 0; i < 64; i++)
                {
                    using var brush = new SolidBrush(Color.FromArgb(16 + 3 * i, 220 - 2 * i, 192 + i));
                    g.FillRectangle(brush, 72 + i * 14, 328, 14, 90);
                }
            }
            using var link = panel ? Link.Connect(UsbPort.ForDiagnostics(), CancellationToken.None) : null;
            if (link != null) Check(link.TouchPresent, "GT911 missing");
            var codec = new FrameCodec();
            uint serial = 0;
            void TestImage(uint expected)
            {
                Check(codec.Capture(video.Image), "missing frame");
                var packet = codec.Encode();
                Check(packet.Type == expected, $"unexpected frame type {packet.Type}");
                var seq = link?.Send(packet.Type, Wire.Full, packet.Body) ?? ++serial;
                codec.Confirm(seq, packet.Type);
                if (link != null) link.Verify(codec.Checksum);
                Check(!codec.Capture(video.Image), "identical frame");
            }
            TestImage(Wire.KeyZlib);
            var timer = Stopwatch.StartNew();
            for (int i = 0; i < 32; i++)
            {
                using (var g = Graphics.FromImage(video.Image))
                {
                    g.FillRectangle(i % 2 == 0 ? Brushes.Cyan : Brushes.Red, 1000, 591, 24, 9);
                    g.FillRectangle(Brushes.Cyan, i * 32, 0, 31, 16);
                    g.FillRectangle(Brushes.White, i * 32, 520, 32, 32);
                    g.FillRectangle(Brushes.OrangeRed, 0, 570 - i, 1024, 1);
                }
                TestImage(Wire.Delta);
            }
            report.WriteLine($"OK key + 32 lossless frames, duplicates, row copy, edges and masks ({timer.ElapsedMilliseconds} ms)");
            if (link != null)
            {
                report.WriteLine($"OK {link.PortName} GT911, 33 panel framebuffer CRC comparisons");
                // A zlib-valid but truncated command stream must leave the visible image intact.
                using var buf = new MemoryStream();
                using (var z = new System.IO.Compression.ZLibStream(buf, System.IO.Compression.CompressionLevel.Fastest, true)) z.Write([1, 2, 3, 4]);
                try
                {
                    link.Send(Wire.Delta, Wire.Full, buf.ToArray());
                    throw new InvalidDataException("accepted invalid delta");
                }
                catch (FrameRejected ex) when (ex.Code == 11) { }
                link.Verify(codec.Checksum);
                using (var g = Graphics.FromImage(video.Image)) g.Clear(Color.FromArgb(14, 32, 49));
                codec.Reset();
                TestImage(Wire.KeyZlib);
                link.Send(Wire.Idle);
                report.WriteLine("OK rejected incomplete frame, preserved display, recovered with key");
            }
            report.WriteLine("PASS");
            return 0;
        }
        catch (Exception ex) { report.WriteLine(ex); return 1; }
    }
}
