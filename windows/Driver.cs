using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace P4Display;

internal static class Driver
{
    internal const string Version = "26.12.3";
    const string ZipHash = "9238068C6288E05445381E7BFB111D71E1A554D44F5F9293D5156D181C83C066";
    const string Hardware = @"Root\MttVDD";
    const string OwnerKey = @"SOFTWARE\P4Display7B";
    const string ConfigKey = @"SOFTWARE\MikeTheTech\VirtualDisplayDriver";
    const string EnumKey = @"SYSTEM\CurrentControlSet\Enum\";
    internal static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "P4Display7B-Driver");
    static readonly string[] Package = ["MttVDD.cat", "MttVDD.dll", "MttVDD.inf", "vdd_settings.xml", "LICENSE.txt"];
    static readonly Guid DisplayClass = new("4D36E968-E325-11CE-BFC1-08002BE10318");

    [StructLayout(LayoutKind.Sequential)]
    struct DevInfo { internal int Size; internal Guid Class; internal uint DevInst; internal nuint Reserved; }

    [DllImport("setupapi.dll", SetLastError = true)]
    static extern nint SetupDiCreateDeviceInfoList(in Guid cls, nint owner);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiCreateDeviceInfo(nint list, string name, in Guid cls, string? desc, nint hwnd, uint flags, ref DevInfo info);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiSetDeviceRegistryProperty(nint list, ref DevInfo info, uint prop, byte[] bytes, int size);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiCallClassInstaller(uint function, nint list, ref DevInfo info);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiGetDeviceInstanceId(nint list, ref DevInfo info, StringBuilder value, int length, out int required);
    [DllImport("setupapi.dll")]
    static extern bool SetupDiDestroyDeviceInfoList(nint list);
    [DllImport("newdev.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool UpdateDriverForPlugAndPlayDevices(nint owner, string hardware, string path, uint flags, out bool restart);

    internal static bool IsHardwareId(string id) =>
        id.Equals(Hardware, StringComparison.OrdinalIgnoreCase) || id.Equals("MttVDD", StringComparison.OrdinalIgnoreCase);

    static bool IsVdd(string id)
    {
        if (!Regex.IsMatch(id, @"^ROOT\\DISPLAY\\[0-9]{4,8}$", RegexOptions.IgnoreCase)) return false;
        using var entry = Registry.LocalMachine.OpenSubKey(EnumKey + id);
        return entry?.GetValue("HardwareID") is string[] ids && ids.Any(IsHardwareId);
    }

    internal static string? OwnedInstance()
    {
        using var key = Registry.LocalMachine.OpenSubKey(OwnerKey);
        return key?.GetValue("Instance") is string id && IsVdd(id) ? id : null;
    }

    static string? PublishedInf(string id)
    {
        using var entry = Registry.LocalMachine.OpenSubKey(EnumKey + id);
        if (entry?.GetValue("Driver") is not string path) return null;
        using var settings = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + path);
        return settings?.GetValue("InfPath") as string;
    }

    static void Check(bool success, string step)
    {
        if (!success)
        {
            var code = Marshal.GetLastWin32Error();
            throw new Win32Exception(code, $"{step}. {new Win32Exception(code).Message} (0x{code:X8})");
        }
    }

    internal static Dictionary<string, byte[]> ReadPackage()
    {
        var data = Files.Resource("driver.zip");
        if (Convert.ToHexString(SHA256.HashData(data)) != ZipHash)
            throw new InvalidDataException("The driver archive failed SHA-256 verification.");
        using var zip = new ZipArchive(new MemoryStream(data));
        var result = new Dictionary<string, byte[]>();
        foreach (var file in Package)
        {
            if (file == "LICENSE.txt") { result[file] = Files.Resource(file); continue; }
            using var stream = zip.GetEntry(file)!.Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            result[file] = copy.ToArray();
        }
        var settings = XDocument.Load(new MemoryStream(result["vdd_settings.xml"]));
        var root = settings.Root!;
        root.Element("monitors")!.Element("count")!.Value = "1";
        root.Element("global")!.RemoveNodes();
        root.Element("resolutions")!.ReplaceNodes(new XElement("resolution",
            new XElement("width", Wire.Width), new XElement("height", Wire.Height), new XElement("refresh_rate", 60)));
        root.Descendants("fallback_width").Single().Value = "1024";
        root.Descendants("fallback_height").Single().Value = "600";
        root.Descendants("SendLogsThroughPipe").Single().Value = "false";
        using var config = new MemoryStream();
        settings.Save(config);
        result["vdd_settings.xml"] = config.ToArray();
        return result;
    }

    static void RequireAdmin()
    {
        using var user = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("Driver changes require administrator privileges.");
    }

    internal static bool Install()
    {
        RequireAdmin();
        if (OwnedInstance() != null)
        {
            AdapterService.Install();
            return false;
        }
        if (AdapterService.IsInstalled)
            throw new InvalidOperationException("Remove the previous P4 Display installation before reinstalling.");
        using var root = Registry.LocalMachine.OpenSubKey(EnumKey + @"ROOT\DISPLAY");
        using var vdd = Registry.LocalMachine.OpenSubKey(ConfigKey);
        if ((root?.GetSubKeyNames() ?? []).Any(key => IsVdd(@"ROOT\DISPLAY\" + key)) ||
            vdd?.GetValue("VDDPATH") != null || Directory.Exists(Folder) || File.Exists(@"C:\VirtualDisplayDriver\vdd_settings.xml"))
            throw new InvalidOperationException("Another Virtual Display Driver installation or configuration was found. Its settings are unchanged.");
        var files = ReadPackage();
        var list = SetupDiCreateDeviceInfoList(in DisplayClass, 0);
        Check(list != -1, "Create device list");
        var info = new DevInfo { Size = Marshal.SizeOf<DevInfo>() };
        bool registered = false;
        try
        {
            Directory.CreateDirectory(Folder);
            foreach (var pair in files) File.WriteAllBytes(Path.Combine(Folder, pair.Key), pair.Value);
            using (var config = Registry.LocalMachine.CreateSubKey(ConfigKey)) config.SetValue("VDDPATH", Folder);
            Check(SetupDiCreateDeviceInfo(list, "Display", in DisplayClass, null, 0, 1, ref info), "Create virtual display adapter");
            var ids = Encoding.Unicode.GetBytes(Hardware + "\0\0");
            Check(SetupDiSetDeviceRegistryProperty(list, ref info, 1, ids, ids.Length), "Set adapter hardware ID");
            Check(SetupDiCallClassInstaller(0x19, list, ref info), "Register display adapter");
            registered = true;
            var instance = new StringBuilder(240);
            Check(SetupDiGetDeviceInstanceId(list, ref info, instance, instance.Capacity, out _), "Read device instance ID");
            string id = instance.ToString();
            if (!IsVdd(id)) throw new InvalidDataException("Windows returned an unknown adapter type.");
            // Windows validates the signed catalog and can show its own publisher dialog.
            Check(UpdateDriverForPlugAndPlayDevices(0, Hardware, Path.Combine(Folder, "MttVDD.inf"), 0, out var reboot),
                  "Install Virtual Display Driver");
            using var owner = Registry.LocalMachine.CreateSubKey(OwnerKey);
            owner.SetValue("Instance", id);
            owner.SetValue("Inf", PublishedInf(id) ?? "");
            AdapterService.Install();
            return reboot;
        }
        catch
        {
            if (registered && OwnedInstance() != null)
            {
                AdapterService.Uninstall();
                Registry.LocalMachine.DeleteSubKey(OwnerKey, false);
            }
            if (registered) SetupDiCallClassInstaller(5, list, ref info);
            Cleanup(files);
            throw;
        }
        finally { SetupDiDestroyDeviceInfoList(list); }
    }

    static void Cleanup(Dictionary<string, byte[]> package)
    {
        using var config = Registry.LocalMachine.OpenSubKey(ConfigKey, true);
        if (config?.GetValue("VDDPATH") as string == Folder) config.DeleteValue("VDDPATH", false);
        if (!Directory.Exists(Folder) || (File.GetAttributes(Folder) & FileAttributes.ReparsePoint) != 0) return;
        foreach (var name in Package)
        {
            var path = Path.Combine(Folder, name);
            if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(package[name])) File.Delete(path);
        }
        if (!Directory.EnumerateFileSystemEntries(Folder).Any()) Directory.Delete(Folder);
    }

    static void Pnp(string option, string value)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { option, value }
        };
        using var process = Process.Start(start)!;
        process.WaitForExit();
        if (process.ExitCode is not 0 and not 3010) throw new Win32Exception(process.ExitCode, "Windows could not remove a P4 component.");
    }

    internal static void Remove()
    {
        RequireAdmin();
        var package = ReadPackage();
        using (var owner = Registry.LocalMachine.OpenSubKey(OwnerKey))
        {
            if (owner == null) return;
            AdapterService.Uninstall();
            var id = OwnedInstance();
            var inf = owner.GetValue("Inf") as string;
            if (id != null)
            {
                inf = PublishedInf(id) ?? inf;
                Pnp("/remove-device", id);
            }
            if (inf != null && Regex.IsMatch(inf, @"^oem[0-9]+\.inf$", RegexOptions.IgnoreCase))
            {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", inf);
                if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(package["MttVDD.inf"]))
                    Pnp("/delete-driver", inf);
            }
        }
        Cleanup(package);
        Registry.LocalMachine.DeleteSubKey(OwnerKey, false);
    }
}
