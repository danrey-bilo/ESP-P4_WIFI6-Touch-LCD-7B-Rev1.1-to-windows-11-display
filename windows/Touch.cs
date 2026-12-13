using System.Runtime.InteropServices;
using System.Diagnostics;

namespace P4Display;

internal sealed class Touch
{
    const uint Down = 0x10000 | 2 | 4, Move = 0x20000 | 2 | 4, Up = 0x40000, Cancel = 0x8000;
    [StructLayout(LayoutKind.Sequential)]
    internal struct Pointer
    {
        public uint Type, Id, Frame, Flags;
        public nint Source, Window;
        public Point Pixel, Himetric, Raw, RawHimetric;
        public uint Time, History;
        public int Input;
        public uint Keys;
        public ulong Counter;
        public uint Button;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Contact
    {
        public Pointer Pointer;
        public uint TouchFlags, Mask;
        public int Left, Top, Right, Bottom, RawLeft, RawTop, RawRight, RawBottom;
        public uint Orientation, Pressure;
    }
    [DllImport("user32.dll", SetLastError = true)] static extern bool InitializeTouchInjection(uint count, uint feedback);
    [DllImport("user32.dll", SetLastError = true)] static extern bool InjectTouchInput(uint count, [In] Contact[] contacts);

    internal static bool Initialize() => InitializeTouchInjection(10, 1);

    readonly object gate = new();
    readonly Dictionary<int, Point> held = new();
    Target? target;
    long lastTouch;
    internal long LastDown;
    internal Action<double>? FirstPress;
    internal Action<double>? FirstRelease;
    internal Func<Point, bool>? AcceptTestPoint;
    bool enabled = true;
    bool reported;

    internal static Dictionary<int, Point>? Decode(string[] message, Rectangle bounds)
    {
        if (bounds.Size != Wire.Full.Size || message.Length < 3 || message[0] != "P4D1" || message[1] != "T" ||
            !int.TryParse(message[2], out var n) || n is < 0 or > 5 || message.Length != n * 3 + 3) return null;
        var contacts = new Dictionary<int, Point>(5);
        for (int i = 3; i < message.Length; i += 3)
        {
            if (!int.TryParse(message[i], out var id) || id is < 0 or > 15 ||
                !int.TryParse(message[i + 1], out var x) || !int.TryParse(message[i + 2], out var y) ||
                !Wire.Full.Contains(x, y) || !contacts.TryAdd(id + 1, new Point(bounds.X + x, bounds.Y + y))) return null;
        }
        return contacts;
    }

    internal static Contact[] Changes(Dictionary<int, Point> old, Dictionary<int, Point> next,
                                      Rectangle bounds, bool cancel)
    {
        int count = old.Count;
        foreach (var id in next.Keys) if (!old.ContainsKey(id)) count++;
        var result = new Contact[count];
        int index = 0;
        for (int id = 1; id <= 16; id++)
        {
            bool pressed = next.TryGetValue(id, out var p);
            if (!pressed && !old.TryGetValue(id, out p)) continue; // release at the previous pixel
            uint flags = pressed ? (old.ContainsKey(id) ? Move : Down) : (Up | (cancel ? Cancel : 0));
            result[index++] = new Contact
            {
                Pointer = new Pointer { Type = 2, Id = (uint)id, Flags = flags, Pixel = p },
                Mask = 1 | 2 | 4,
                Orientation = 90,
                Pressure = 320,
                Left = Math.Max(bounds.Left, p.X - 2),
                Top = Math.Max(bounds.Top, p.Y - 2),
                Right = Math.Min(bounds.Right, p.X + 3),
                Bottom = Math.Min(bounds.Bottom, p.Y + 3)
            };
        }
        return result;
    }

    internal void SetTarget(Target? next)
    {
        lock (gate)
        {
            if (next == target) return;
            CancelHeld();
            target = next;
        }
    }

    internal void Enable(bool value)
    {
        lock (gate)
        {
            if (!value) CancelHeld();
            enabled = value;
        }
    }

    internal void CheckTimeout()
    {
        lock (gate)
        {
            if (held.Count > 0 && Environment.TickCount64 - lastTouch > 350) CancelHeld();
        }
    }

    void CancelHeld()
    {
        if (held.Count > 0) Apply([], true);
        held.Clear();
    }

    internal void Receive(string[] message)
    {
        long start = Stopwatch.GetTimestamp();
        lock (gate)
        {
            if (!enabled || target == null) return;
            if (Decode(message, target.Bounds) is not { } contacts) return;
            if (AcceptTestPoint is { } accept && contacts.Values.Any(p => !accept(p)))
            {
                CancelHeld();
                return;
            }
            bool down = held.Count == 0 && contacts.Count > 0;
            bool up = held.Count > 0 && contacts.Count == 0;
            if (down) Interlocked.Exchange(ref LastDown, start);
            lastTouch = Environment.TickCount64;
            if (!Apply(contacts, false)) return;
            if (down && FirstPress is { } press)
            {
                FirstPress = null;
                press(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
            if (up && FirstRelease is { } release)
            {
                FirstRelease = null;
                release(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
        }
    }

    bool Apply(Dictionary<int, Point> next, bool cancel)
    {
        if (target == null || (next.Count == 0 && held.Count == 0)) return false;
        var batch = Changes(held, next, target.Bounds, cancel);
        // The stream worker checks the PnP identity before publishing the
        // target. A display-change event revokes it. Check live monitor identity,
        // bounds and primary flag here without enumerating PCI/USB on every tap.
        foreach (var item in batch)
        {
            if (!target.Bounds.Contains(item.Pointer.Pixel))
            {
                held.Clear();
                return false;
            }
        }
        // Never translate a stale event onto the primary monitor after a display change.
        for (int attempt = 0; attempt < 3 && target.IsCurrent(); ++attempt)
        {
            if (InjectTouchInput((uint)batch.Length, batch))
            {
                held.Clear();
                foreach (var item in next) held[item.Key] = item.Value;
                reported = false;
                return true;
            }
            int error = Marshal.GetLastWin32Error();
            if (error == 21 && attempt < 2) { Thread.Sleep(1); continue; } // ERROR_NOT_READY
            if (!reported) Files.Log($"Windows rejected touch input (code {error}).");
            reported = true;
            break;
        }
        held.Clear();
        return false;
    }
}
