using System.Diagnostics;
using System.Runtime.InteropServices;

namespace P4Display;

internal sealed class Video : IDisposable
{
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint period);

    readonly DesktopCapture desktop = new();
    readonly FrameCodec codec = new();
    internal readonly record struct Sample(uint Format, int Bytes, double CaptureMs, double EncodeMs, double TotalMs);
    internal Action<Sample>? Measured;
    internal Action<Bitmap>? FrameReady;
    internal Action<double>? FrameRate;
    internal Bitmap Image => desktop.Image;

    internal void Verify(Link link) => link.Verify(codec.Checksum);

    void Send(Link link, FrameCodec.Frame frame)
    {
        uint id;
        try { id = link.Send(frame.Type, Wire.Full, frame.Body); }
        catch (FrameRejected ex) when (frame.Type == Wire.Delta && ex.Code == 11)
        {
            Files.Log("Sending a new P4 keyframe to restore synchronization.");
            frame = codec.Key();
            id = link.Send(frame.Type, Wire.Full, frame.Body);
        }
        codec.Confirm(id, frame.Type);
    }

    // While the board decodes the current frame, grab at most one new bitmap.
    // Only the sender touches the codec until the ACK arrives.
    long SendAndPrefetch(Link link, FrameCodec.Frame frame, Target target,
        WaitHandle[] waitForFrame, CancellationToken cancel, out long preparedAt)
    {
        using var tx = Task.Run(() =>
        {
            Send(link, frame);
            return Stopwatch.GetTimestamp();
        });
        long end;
        long started = 0;
        bool grabbed = false;
        try
        {
            waitForFrame[0] = ((IAsyncResult)tx).AsyncWaitHandle;
            int delay = Math.Min(800, 5 + frame.Body.Length / 475);
            WaitHandle.WaitAny(waitForFrame, delay);
            if (!cancel.IsCancellationRequested)
            {
                started = Stopwatch.GetTimestamp();
                grabbed = desktop.Grab(target);
            }
        }
        finally { end = tx.GetAwaiter().GetResult(); }
        preparedAt = grabbed && Stopwatch.GetElapsedTime(started).TotalMilliseconds <= 27 ? started : 0;
        return end;
    }

    internal void Stream(Link link, Target target, Touch touch, CancellationToken cancel,
                         Action<Bitmap>? testPattern = null)
    {
        codec.Reset();
        var clock = Stopwatch.StartNew();
        long sent = 0, changed = 0, checkedAt = -1000, rateAt = 0;
        int frames = 0;
        bool active = false;
        var wake = new WaitHandle[] { cancel.WaitHandle, link.TouchWake };
        link.OnTouch = touch.Receive;
        bool precise = timeBeginPeriod(1) == 0;
        WaitHandle[] waitForFrame = [cancel.WaitHandle, link.TouchWake, cancel.WaitHandle];
        long preparedAt = 0;
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                long start = clock.ElapsedMilliseconds;
                if (start - checkedAt > 700)
                {
                    if (Displays.Current() != target) return;
                    if (active && link.TouchPresent) touch.SetTarget(target);
                    checkedAt = start;
                }
                var stamp = preparedAt != 0 ? preparedAt : Stopwatch.GetTimestamp();
                if (preparedAt == 0 && !desktop.Grab(target)) return;
                preparedAt = 0;
                testPattern?.Invoke(Image);
                if (codec.Capture(Image))
                {
                    double capture = Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
                    var frame = codec.Encode();
                    double encode = Stopwatch.GetElapsedTime(stamp).TotalMilliseconds - capture;
                    if (!target.IsCurrent()) return;
                    FrameReady?.Invoke(Image);
                    long end = SendAndPrefetch(link, frame, target, waitForFrame, cancel, out preparedAt);
                    var total = Stopwatch.GetElapsedTime(stamp, end).TotalMilliseconds;
                    Measured?.Invoke(new(frame.Type, frame.Body.Length, capture, encode, total));
                    if (!active && link.TouchPresent)
                    {
                        if (Displays.Current() != target) return;
                        touch.SetTarget(target);
                    }
                    active = true;
                    frames++;
                    changed = sent = clock.ElapsedMilliseconds;
                }
                else if (start - sent >= 600)
                {
                    link.Send(Wire.Ping);
                    sent = clock.ElapsedMilliseconds;
                }
                touch.CheckTimeout();
                long now = clock.ElapsedMilliseconds;
                if (now - rateAt >= 1000)
                {
                    FrameRate?.Invoke(frames * 1000.0 / (now - rateAt));
                    rateAt = now;
                    frames = 0;
                }
                int pause = (now - changed >= 1000 ? 30 : 16) - (int)(now - start);
                if (pause > 0) WaitHandle.WaitAny(wake, pause);
            }
        }
        finally
        {
            if (precise) timeEndPeriod(1);
            touch.SetTarget(null);
            link.OnTouch = null;
        }
    }

    public void Dispose() => desktop.Dispose();
}
