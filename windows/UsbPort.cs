using Microsoft.Win32;
using System.IO.Ports;
using System.Text.Json;

namespace P4Display;

// A COM number can be recycled. Use the USB container for native ports and
// the serial number of the explicitly selected CH343 for the UART fallback.
internal sealed record UsbPort(string Name, string? Mac, string? Bridge)
{
    public override string ToString() => Bridge == null
        ? $"{Name}    ·    USB   /   ESP32-P4"
        : $"{Name}    ·    USB TO UART   /   CH343";

    internal static IEnumerable<UsbPort> Connected()
    {
        var present = SerialPort.GetPortNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
        if (usb == null) yield break;

        using var native = usb.OpenSubKey("VID_303A&PID_1001");
        using var serial = usb.OpenSubKey("VID_303A&PID_1001&MI_00");
        if (native != null && serial != null)
        {
            foreach (var id in native.GetSubKeyNames())
            {
                string mac = id.Replace(":", "").ToLowerInvariant();
                if (!Wire.IsMac(mac)) continue;
                using var parent = native.OpenSubKey(id);
                if (parent?.GetValue("ContainerID") is not string container) continue;
                foreach (var child in serial.GetSubKeyNames())
                {
                    if (!DeviceNodes.IsStarted($@"USB\VID_303A&PID_1001&MI_00\{child}")) continue;
                    using var device = serial.OpenSubKey(child);
                    if (!container.Equals(device?.GetValue("ContainerID") as string, StringComparison.OrdinalIgnoreCase)) continue;
                    using var config = device?.OpenSubKey("Device Parameters");
                    if (config?.GetValue("PortName") is string name && present.Contains(name))
                        yield return new(name, mac, null);
                }
            }
        }
        using var bridges = usb.OpenSubKey("VID_1A86&PID_55D3");
        if (bridges == null) yield break;
        foreach (var id in bridges.GetSubKeyNames())
        {
            using var config = bridges.OpenSubKey($@"{id}\Device Parameters");
            if (config?.GetValue("PortName") is string name && present.Contains(name))
                yield return new(name, null, id);
        }
    }

    internal static UsbPort ForDiagnostics()
    {
        var candidates = Connected().ToArray();
        if (BoardBinding.Load() is { } binding && binding.Match(candidates) is { } port) return port;
        if (candidates.Length == 1) return candidates[0];
        throw new IOException("Connect a single P4 board running P4 Display firmware for this test.");
    }
}

internal sealed record BoardBinding(string Mac, string? Bridge)
{
    internal static readonly string FilePath = Path.Combine(Files.Folder, "board.json");

    internal UsbPort? Match(IEnumerable<UsbPort> connected)
    {
        var ports = connected.ToArray();
        var native = ports.FirstOrDefault(p => Mac.Equals(p.Mac, StringComparison.OrdinalIgnoreCase));
        if (native != null || string.IsNullOrEmpty(Bridge)) return native;
        var uart = ports.FirstOrDefault(p => p.Mac == null && p.Bridge == Bridge);
        return uart == null ? null : uart with { Mac = Mac };
    }

    internal static BoardBinding? Load()
    {
        if (!File.Exists(FilePath)) return null;
        try
        {
            var board = JsonSerializer.Deserialize<BoardBinding>(File.ReadAllText(FilePath));
            return Wire.IsMac(board?.Mac) ? board : null;
        }
        catch (JsonException) { return null; }
    }

    internal void Save()
    {
        if (!Wire.IsMac(Mac)) throw new InvalidDataException("The board did not report a valid ID.");
        var temp = Path.Combine(Files.Folder, Path.GetRandomFileName());
        File.WriteAllText(temp, JsonSerializer.Serialize(this));
        File.Move(temp, FilePath, true);
    }
}
