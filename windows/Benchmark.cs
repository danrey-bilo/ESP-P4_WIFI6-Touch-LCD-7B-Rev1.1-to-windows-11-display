using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;

namespace P4Display;

// This test exercises the same capture, serial and touch paths as the tray app.
// Only the test window is animated. An ACK is not a measurement of LCD scanout.
internal sealed class Benchmark : Form
{
    readonly System.Windows.Forms.Timer tick = new() { Interval = 14 };
    readonly Stopwatch clock = new();
    readonly CancellationTokenSource stop = new();
    readonly TextWriter log;
    readonly Target display;
    readonly Link link;
    readonly Touch touch = new();
    readonly bool interactive;
    readonly List<(long Time, Video.Sample Frame)> records = [];
    static readonly Rectangle[] buttons = [new(10, 2, 298, 44), new(716, 2, 298, 44)];
    static readonly Color accent = Color.FromArgb(86, 228, 203);
    static readonly Color soft = Color.FromArgb(167, 193, 215);
    readonly Font heading = new("Segoe UI Semibold", 32, GraphicsUnit.Pixel);
    readonly Font detail = new("Segoe UI", 22, GraphicsUnit.Pixel);
    readonly Font label = new("Segoe UI Semibold", 17, GraphicsUnit.Pixel);
    protected override bool ShowWithoutActivation => true;
    long ms, completed, lastDown, feedback;
    int hits;
    int paints, matching;
    [DllImport("user32.dll")] static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] static extern nint WindowFromPoint(Point point);
    Task? stream;

    Benchmark(Target target, Link board, TextWriter output, bool tap)
    {
        log = output;
        display = target;
        link = board;
        interactive = tap;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Bounds = tap ? new Rectangle(target.Bounds.Left, target.Bounds.Bottom - 48, 1024, 48) : target.Bounds;
        Text = "P4 Display";
        BackColor = Color.FromArgb(12, 27, 45);
        DoubleBuffered = true;
        tick.Tick += (_, _) =>
        {
            ms = clock.ElapsedMilliseconds;
            if (stream?.IsCompleted == true || !display.IsCurrent() ||
                ms >= (interactive ? 180000 : 18000) || (completed > 0 && ms > completed + 2000))
            {
                Close();
                return;
            }
            if (!interactive && ms <= 15800) Invalidate();
        };
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        var area = RectangleToScreen(ClientRectangle);
        if (!display.IsCurrent() || !display.Bounds.Contains(area) ||
            (!interactive && area != display.Bounds))
        {
            Close();
            return;
        }
        ShowWindow(Handle, 8); // SW_SHOWNA even when invoked by a hidden script
        SetWindowPos(Handle, -1, 0, 0, 0, 0, 0x13);
        nint window = Handle;
        touch.AcceptTestPoint = point => area.Contains(point) && WindowFromPoint(point) == window;
        touch.Enable(interactive);
        clock.Start();
        stream = Task.Run(() =>
        {
            using var video = new Video();
            video.FrameReady = image => { if (image.GetPixel(23, 14).ToArgb() == accent.ToArgb()) matching++; };
            video.Measured = sample =>
            {
                if (!interactive)
                {
                    records.Add((clock.ElapsedMilliseconds, sample));
                }
                long stamp = Interlocked.Read(ref feedback);
                if (stamp != 0 && Stopwatch.GetElapsedTime(stamp).TotalMilliseconds > sample.TotalMs &&
                    Interlocked.CompareExchange(ref feedback, 0, stamp) == stamp)
                    log.WriteLine($"Button update ACK since serial event {Stopwatch.GetElapsedTime(stamp).TotalMilliseconds:F1} ms");
            };
            video.Stream(link, display, touch, stop.Token);
        });
        tick.Start();
        log.WriteLine("READY");
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        tick.Stop();
        stop.Cancel();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            tick.Dispose();
            heading.Dispose(); detail.Dispose(); label.Dispose();
            if (stream == null || stream.IsCompleted) stop.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void WndProc(ref Message m)
    {
        if (interactive && hits < 2 && (m.Msg == 0x246 || m.Msg == 0x201))
        {
            int packed = unchecked((int)m.LParam);
            var position = new Point((short)packed, (short)(packed >> 16));
            if (m.Msg == 0x246) position = PointToClient(position);
            long start = Interlocked.Read(ref touch.LastDown);
            double age = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (start != 0 && start != lastDown && age < 500 && display.IsCurrent())
            {
                lastDown = start;
                log.WriteLine($"Windows msg 0x{m.Msg:x} at {position.X},{position.Y + 552} since serial event {age:F1} ms");
                if (buttons[hits].Contains(position))
                {
                    Interlocked.Exchange(ref feedback, start);
                    if (++hits == 2) completed = clock.ElapsedMilliseconds;
                    Invalidate();
                }
            }
        }
        base.WndProc(ref m);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var mint = new SolidBrush(accent);
        using var muted = new SolidBrush(soft);
        using var line = new Pen(Color.FromArgb(37, 62, 86), 1);
        using var stroke = new Pen(accent, 3);
        using var fill = new SolidBrush(Color.FromArgb(29, 55, 78));
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        paints++;
        if (interactive)
        {
            g.DrawString(hits == 2 ? "Both taps registered" : "P4    •    Tap 1, then 2", label, Brushes.White, new Point(512, 23), format);
            for (int i = 0; i < 2; i++)
            {
                g.FillRectangle(i <= hits ? mint : fill, buttons[i]);
                g.DrawString(i < hits ? "OK" : (i + 1).ToString(), detail, i <= hits ? Brushes.Black : Brushes.White, buttons[i], format);
            }
            return;
        }
        g.FillRectangle(mint, 18, 10, 12, 10);
        g.DrawString("P4 DISPLAY      /      USB-C      /      1024 × 600", label, mint, 48, 31);

        string title = ms switch
        {
            < 4600 => "Interface response",
            < 10100 => "Motion smoothness",
            < 15800 => "Text scrolling",
            _ => "Full frame check"
        };
        g.DrawString(title, heading, Brushes.White, 46, 72);
        g.DrawLine(line, 48, 132, 976, 132);
        if (ms < 4600)
        {
            g.DrawString("Small area updates", detail, muted, 48, 185);
            g.FillRectangle(fill, 64, 324, 896, 8);
            float x = (float)(512 + 422 * Math.Sin(ms * 0.0027));
            g.FillEllipse(mint, x - 22, 306, 44, 44);
        }
        else if (ms < 10100)
        {
            g.DrawString("Chart moving across the screen", detail, muted, 48, 155);
            for (int y = 218; y < 569; y += 68) g.DrawLine(line, 16, y, 1008, y);
            for (int i = 0; i < 64; i++)
            {
                float height = (float)(136 + 76 * Math.Sin(i * 0.27 + ms * 0.004) + 40 * Math.Cos(i * 0.71 - ms * 0.006));
                g.FillRectangle(fill, 16 * i + 3, 566 - height, 10, height);
            }
            var points = new PointF[257];
            for (int i = 0; i <= 256; i++)
                points[i] = new PointF(i * 4, (float)(346 + 106 * Math.Sin(i * 0.061 - ms * 0.003) + 40 * Math.Sin(i * 0.15 + ms * 0.003)));
            g.DrawLines(stroke, points);
            float left = (float)(512 + 492 * Math.Sin(ms * 0.0019));
            g.DrawLine(stroke, left, 1, left, 599);
        }
        else
        {
            string[] rows = ["Frame transfer","Extended desktop","Touch input","Region updates",
                             "Display scaling","Text rendering","Speed test","Image quality"];
            int shift = (int)((Math.Min(ms, 15800) - 10100) * 0.32);
            g.SetClip(new Rectangle(0, 138, 1024, 462));
            for (int i = 0; i < 9; i++)
            {
                int row = (i + shift / 64) % rows.Length, y = 154 + i * 64 - shift % 64;
                g.FillEllipse(mint, 11, y + 8, 12, 12);
                g.DrawString($"0{row + 1}", label, mint, 48, y + 4);
                g.DrawString(rows[row], detail, Brushes.White, 114, y);
                g.DrawString("ESP32-P4       1024 × 600       USB-C", label, muted, 660, y + 4);
                g.DrawLine(line, 0, y + 47, 1024, y + 47);
            }
        }
    }

    bool Report()
    {
        if (interactive)
        {
            log.WriteLine($"Confirmed {hits}/2");
            return hits == 2;
        }
        log.WriteLine($"Window paints {paints}, with test marker {matching}/{records.Count} packets");
        bool complete = matching >= records.Count * 0.95 && paints > 180;
        foreach (var (test, start, end) in new[] { ("local", 700, 4500), ("chart", 5200, 10000), ("scroll", 10700, 15700) })
        {
            var samples = records.Where(r => r.Time >= start && r.Time < end).Select(r => r.Frame).ToArray();
            if (samples.Length < 5) { log.WriteLine(test + " too few frames"); complete = false; continue; }
            var sorted = samples.Select(s => s.TotalMs).Order().ToArray();
            double fps = samples.Length * 1000.0 / (end - start);
            log.WriteLine($"{test} {samples.Length} frames / {end - start} ms, {fps:F2} FPS. Capture {samples.Average(s => s.CaptureMs):F2} ms encode {samples.Average(s => s.EncodeMs):F2} ms mean {samples.Average(s => s.TotalMs):F2} ms p50 {sorted[sorted.Length / 2]:F2} ms p95 {sorted[(int)(sorted.Length * 0.95)]:F2} ms avg {samples.Average(s => s.Bytes):F0} B, lossless delta {samples.Count(s => s.Format == Wire.Delta)}");
        }
        return complete;
    }

    void Render()
    {
        using var video = new Video();
        touch.Enable(false);
        log.WriteLine("Synthetic test after desktop capture, touch disabled");
        video.FrameReady = image => { if (image.GetPixel(23, 14).ToArgb() == accent.ToArgb()) matching++; };
        video.Measured = sample =>
        {
            records.Add((clock.ElapsedMilliseconds, sample));
        };
        clock.Start();
        video.Stream(link, display, touch, stop.Token, image =>
        {
            ms = clock.ElapsedMilliseconds;
            using var g = Graphics.FromImage(image);
            g.Clear(BackColor);
            using var args = new PaintEventArgs(g, Wire.Full);
            OnPaint(args);
            if (ms >= 18000) stop.Cancel();
        });
        video.Verify(link);
        log.WriteLine("OK final visible framebuffer CRC");
    }

    internal static int Run(string path, string test)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        using var output = new StreamWriter(path, false) { AutoFlush = true };
        try
        {
            using var mutex = new Mutex(true, @"Local\P4Display7B-Running", out bool primary);
            if (!primary) throw new InvalidOperationException("Exit P4 Display from the system tray first.");
            var port = UsbPort.ForDiagnostics();
            using var board = Link.Connect(port, CancellationToken.None);
            if (!Touch.Initialize() || !board.TouchPresent) throw new IOException("GT911 unavailable");
            using var monitor = DisplayPresence.Open(port, board, CancellationToken.None);
            var target = Displays.Attach(CancellationToken.None);
            output.WriteLine($"{target.Name} {target.Bounds} {board.PortName} native={board.NativeFrames}");
            using var window = new Benchmark(target, board, TextWriter.Synchronized(output), test == "--touch-test");
            if (test == "--render-test") window.Render();
            else
            {
                Application.Run(window);
                if (window.stream == null) throw new IOException("Test window outside P4");
                window.stream.GetAwaiter().GetResult();
            }
            board.Send(Wire.Idle);
            bool ok = window.Report();
            output.WriteLine(ok ? "PASS" : "INCOMPLETE");
            return ok ? 0 : 1;
        }
        catch (Exception ex) { output.WriteLine(ex); return 1; }
    }
}
