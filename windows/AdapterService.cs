using System.ComponentModel;
using System.Diagnostics;
using System.ServiceProcess;
using Microsoft.Win32;

namespace P4Display;

// The bundled VDD clamps a monitor count of zero to one. Disable the
// installer-owned PnP node to remove the output from Windows Display settings.
internal sealed class AdapterService : ServiceBase
{
    const string NameInScm = "P4Display7BMonitor";
    const string Title = "P4 Display Monitor";
    static readonly string Executable = Path.Combine(Driver.Folder, "P4DisplayMonitor.exe");
    static readonly string Command = $"\"{Executable}\" --display-service";

    readonly CancellationTokenSource stop = new();
    Task? worker;

    AdapterService()
    {
        ServiceName = NameInScm;
        CanShutdown = true;
        AutoLog = false;
    }

    internal static void RunMonitor()
    {
        using var service = new AdapterService();
        Run(service);
    }

    protected override void OnStart(string[] args)
    {
        worker = Task.Run(() => MonitorAdapter(stop.Token));
    }

    static void MonitorAdapter(CancellationToken cancel)
    {
        var session = new DisplayPresence.Tracker();
        string? lastError = null;
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                DeviceNodes.SetAdapter(session.Requested(UsbPort.Connected().ToArray(), Environment.TickCount64));
                lastError = null;
            }
            catch (Exception ex)
            {
                if (ex.Message != lastError) Files.Log(ex.Message);
                lastError = ex.Message;
            }
            cancel.WaitHandle.WaitOne(lastError == null ? 500 : 2000);
        }
        try { DeviceNodes.SetAdapter(false); }
        catch (Exception ex) { Files.Log(ex.Message); }
    }

    protected override void OnStop()
    {
        stop.Cancel();
        worker?.Wait(TimeSpan.FromSeconds(8));
    }

    protected override void OnShutdown() => OnStop();

    protected override void Dispose(bool disposing)
    {
        if (disposing && (worker == null || worker.IsCompleted)) stop.Dispose();
        base.Dispose(disposing);
    }

    internal static bool IsInstalled
    {
        get
        {
            using var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + NameInScm);
            if (service == null) return false;
            if (!string.Equals(service.GetValue("ImagePath") as string, Command, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The P4 service name is already in use by another application.");
            return true;
        }
    }

    static void Configure(params string[] args)
    {
        var command = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args) command.ArgumentList.Add(arg);
        using var process = Process.Start(command)!;
        process.WaitForExit();
        if (process.ExitCode != 0) throw new Win32Exception(process.ExitCode, $"Could not {args[0]} {Title}.");
    }

    static void StopMonitor()
    {
        using var service = new ServiceController(NameInScm);
        if (service.Status == ServiceControllerStatus.Stopped) return;
        if (service.Status != ServiceControllerStatus.StopPending) service.Stop();
        service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(15));
    }

    internal static void Install()
    {
        if ((File.GetAttributes(Driver.Folder) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The driver folder must be a regular Program Files directory.");
        bool installed = IsInstalled;
        if (installed) StopMonitor();
        var temp = Path.Combine(Driver.Folder, Path.GetRandomFileName());
        File.Copy(Environment.ProcessPath!, temp);
        try
        {
            File.Move(temp, Executable, true);
            if (!installed)
                Configure("create", NameInScm, "binPath=", Command, "start=", "auto", "DisplayName=", Title);
            using var service = new ServiceController(NameInScm);
            service.Start();
            service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
        }
        finally { File.Delete(temp); }
    }

    internal static void Uninstall()
    {
        if (!IsInstalled) return;
        StopMonitor();
        Configure("delete", NameInScm);
        if (Directory.Exists(Driver.Folder) &&
            (File.GetAttributes(Driver.Folder) & FileAttributes.ReparsePoint) == 0) File.Delete(Executable);
    }
}
