using System.Runtime.InteropServices;
using System.Text;

namespace P4Display;

internal sealed record Target(string Name, Rectangle Bounds, nint Monitor)
{
    internal bool IsCurrent() => Displays.Matches(this);
}

internal static class Displays
{
    const uint Attached = 1, Primary = 4;
    const uint Position = 0x20, Width = 0x80000, Height = 0x100000, Save = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Device
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Title;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    struct Mode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(72)] public uint Fields;
        [FieldOffset(76)] public int X;
        [FieldOffset(80)] public int Y;
        [FieldOffset(84)] public int Orientation;
        [FieldOffset(172)] public int W;
        [FieldOffset(176)] public int H;
        public Rectangle Bounds => new(X, Y, W, H);
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Info
    {
        public int Size;
        public int L, T, R, B, WorkL, WorkT, WorkR, WorkB;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevices(string? adapter, int i, ref Device d, int flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsEx(string adapter, int index, ref Mode m, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsEx(string name, ref Mode m, nint hwnd, uint flags, nint param);
    [DllImport("user32.dll")] static extern int SetDisplayConfig(uint paths, nint pathArray, uint modes, nint modeArray, uint flags);
    [DllImport("user32.dll")] static extern nint MonitorFromPoint(Point p, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(nint monitor, ref Info info);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_Parent(out uint parent, uint child, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] static extern int CM_Get_Device_IDW(uint node, StringBuilder name, int len, uint flags);

    static IEnumerable<Device> Devices(string? adapter = null)
    {
        for (int i = 0; ; i++)
        {
            var device = new Device { Size = Marshal.SizeOf<Device>() };
            if (!EnumDisplayDevices(adapter, i, ref device, adapter == null ? 0 : 1)) yield break;
            yield return device;
        }
    }

    // IDD outputs can be listed under a render GPU. Resolve the physical PnP parent
    // of the monitor instead of relying on its display number, label or resolution.
    static string? Parent(string path)
    {
        var fields = path.Split('#');
        if (fields.Length != 4 || !fields[0].EndsWith("DISPLAY", StringComparison.OrdinalIgnoreCase)) return null;
        var id = $@"DISPLAY\{fields[1]}\{fields[2]}";
        var value = new StringBuilder(240);
        if (DeviceNodes.CM_Locate_DevNodeW(out uint child, id, 0) != 0 ||
            CM_Get_Parent(out uint parent, child, 0) != 0 ||
            CM_Get_Device_IDW(parent, value, value.Capacity, 0) != 0) return null;
        return value.ToString();
    }

    static Mode? GetMode(string name, int index)
    {
        var m = new Mode { Size = 220 };
        return EnumDisplaySettingsEx(name, index, ref m, 0) ? m : null;
    }

    static bool IsOwn(Device adapter, string instance)
    {
        var children = Devices(adapter.Name).ToArray();
        if (children.Length > 1) return false;
        if (children.Length == 1 && Parent(children[0].Id) is string parent)
            return parent.Equals(instance, StringComparison.OrdinalIgnoreCase);
        // Detached IDDs sometimes no longer expose a monitor interface.
        return adapter.Id.Equals(instance, StringComparison.OrdinalIgnoreCase) ||
            ((adapter.Flags & Attached) == 0 && adapter.Title.Equals("Virtual Display Driver", StringComparison.OrdinalIgnoreCase) &&
             Driver.IsHardwareId(adapter.Id));
    }

    static Device? Find()
    {
        string? instance = Driver.OwnedInstance();
        if (instance == null) return null;
        var matches = Devices().Where(d => IsOwn(d, instance)).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    internal static string Describe() => string.Join(Environment.NewLine, Devices().Select(d =>
        $"{d.Name} {d.Title} flags={d.Flags} id={d.Id} mode={GetMode(d.Name, -1)?.Bounds} " +
        string.Join(", ", Devices(d.Name).Select(m => $"{m.Title} ({Parent(m.Id)})"))));

    internal static bool Matches(Target t)
    {
        var info = new Info { Size = Marshal.SizeOf<Info>() };
        return t.Monitor != 0 && GetMonitorInfo(t.Monitor, ref info) && (info.Flags & 1) == 0 &&
            info.Name == t.Name && Rectangle.FromLTRB(info.L, info.T, info.R, info.B) == t.Bounds &&
            MonitorFromPoint(t.Bounds.Location, 0) == t.Monitor &&
            MonitorFromPoint(new Point(t.Bounds.Right - 1, t.Bounds.Bottom - 1), 0) == t.Monitor;
    }

    internal static bool Isolated(Rectangle bounds, bool primary, IEnumerable<Rectangle> others)
        => !primary && bounds.Size == Wire.Full.Size && others.Any() &&
            !others.Any(r => bounds.IntersectsWith(r));

    static readonly string PositionPath = Path.Combine(Files.Folder, "position.txt");
    static Point? remembered;

    internal static Point Placement(Rectangle[] others, Point? last)
    {
        if (last.HasValue)
        {
            var candidate = new Rectangle(last.Value, Wire.Full.Size);
            bool adjacent = others.Any(r =>
                ((r.Right == candidate.Left || r.Left == candidate.Right) &&
                 r.Top < candidate.Bottom && candidate.Top < r.Bottom) ||
                ((r.Bottom == candidate.Top || r.Top == candidate.Bottom) &&
                 r.Left < candidate.Right && candidate.Left < r.Right));
            if (adjacent && Isolated(candidate, false, others)) return last.Value;
        }
        var rightmost = others.MaxBy(r => r.Right);
        return new Point(rightmost.Right, rightmost.Top);
    }

    static Point? LoadPosition()
    {
        if (remembered.HasValue) return remembered;
        try
        {
            if (File.Exists(PositionPath) && File.ReadAllText(PositionPath).Split(' ') is [var a, var b] &&
                int.TryParse(a, out int x) && int.TryParse(b, out int y) &&
                x is >= -32768 and <= 32768 && y is >= -32768 and <= 32768) return new Point(x, y);
        }
        catch (IOException) { }
        return null;
    }

    internal static void Remember(Point point)
    {
        if (remembered == point) return;
        remembered = point;
        try { File.WriteAllText(PositionPath, $"{point.X} {point.Y}"); }
        catch (Exception ex) { Files.Log(ex.Message); }
    }

    internal static bool Available() => Driver.OwnedInstance() is { } id &&
        DeviceNodes.IsStarted(id) && Find() != null;

    internal static Target? Current()
    {
        if (Find() is not { } own || (own.Flags & (Attached | Primary)) != Attached ||
            GetMode(own.Name, -1) is not { } mode || mode.Orientation != 0) return null;
        var others = Devices().Where(d => d.Name != own.Name && (d.Flags & Attached) != 0).ToArray();
        if (!others.Any(d => (d.Flags & Primary) != 0)) return null;
        var screens = others.Select(d => GetMode(d.Name, -1)?.Bounds).ToArray();
        if (screens.Any(b => b == null) || !Isolated(mode.Bounds, false, screens.Select(b => b!.Value))) return null;
        var t = new Target(own.Name, mode.Bounds, MonitorFromPoint(mode.Bounds.Location, 0));
        return t.IsCurrent() ? t : null;
    }

    internal static Target Attach(CancellationToken cancel)
    {
        if (Current() is { } active) return active;
        if (Find() is not { } own || (own.Flags & Primary) != 0)
            throw new InvalidOperationException("No separate P4 display found. Check the driver and select Extend.");
        var others = Devices().Where(d => d.Name != own.Name && (d.Flags & Attached) != 0).ToArray();
        if (!others.Any(d => (d.Flags & Primary) != 0)) throw new InvalidOperationException("No primary display found.");
        // A detached indirect adapter can reject ChangeDisplaySettingsEx with DISP_CHANGE_FAILED.
        // Ask Windows to restore its saved extended topology only on a two-screen system.
        var connected = Devices().SelectMany(d => Devices(d.Name)).ToArray();
        if ((own.Flags & Attached) == 0 && others.Length == 1 && connected.Length == 2 &&
            connected.Count(d => Parent(d.Id) == Driver.OwnedInstance()) == 1)
        {
            const uint extend = 4, apply = 0x80;
            int result = SetDisplayConfig(0, 0, 0, 0, extend | apply);
            if (result == 0)
            {
                for (int attempt = 0; attempt < 20; attempt++)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (Current() is { } extended) return extended;
                    Thread.Sleep(60);
                }
            }
            Files.Log($"Retried P4 activation with SetDisplayConfig (code {result}).");
        }
        Mode mode = default;
        for (int i = 0; GetMode(own.Name, i) is { } candidate; i++)
        {
            if (candidate.W == Wire.Width && candidate.H == Wire.Height && candidate.Orientation == 0)
            {
                mode = candidate;
                break;
            }
        }
        if (mode.Size == 0) throw new InvalidOperationException("The driver does not offer a 1024 × 600 mode.");
        var available = others.Select(d => GetMode(d.Name, -1)?.Bounds ??
            throw new InvalidOperationException("Windows is updating the display configuration.")).ToArray();
        var position = Placement(available, LoadPosition());
        mode.Fields = Position | Width | Height;
        mode.X = position.X;
        mode.Y = position.Y;
        if (Find() is not { } latest || latest.Name != own.Name || (latest.Flags & Primary) != 0)
            throw new InvalidOperationException("The set of connected displays changed.");
        var rc = ChangeDisplaySettingsEx(own.Name, ref mode, 0, Save, 0);
        if (rc != 0) throw new InvalidOperationException($"Windows could not enable P4 (code {rc}).");
        for (var i = 0; i < 30; i++)
        {
            cancel.ThrowIfCancellationRequested();
            if (Current() is { } target) return target;
            Thread.Sleep(100);
        }
        throw new InvalidOperationException("Select 'Extend these displays' in Display settings.");
    }

    internal static void Detach()
    {
        if (Find() is not { } own || (own.Flags & (Attached | Primary)) != Attached ||
            !Devices().Any(d => d.Name != own.Name && (d.Flags & (Attached | Primary)) == (Attached | Primary))) return;
        var mode = new Mode { Size = 220, Fields = Position | Width | Height, W = 0, H = 0 };
        var rc = ChangeDisplaySettingsEx(own.Name, ref mode, 0, Save, 0);
        if (rc != 0) Files.Log($"Could not disconnect the P4 display (code {rc}).");
    }
}
