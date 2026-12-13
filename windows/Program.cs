using System.Security.Principal;

namespace P4Display;

internal static class Program
{
    internal const string Shutdown = @"Local\P4Display7B-Stop";
    internal const string Restart = @"Local\P4Display7B-Restart";
    internal static bool IsAdmin
    {
        get
        {
            using var user = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--display-service"])
        {
            using var user = WindowsIdentity.GetCurrent();
            if (!user.IsSystem) return 1;
            AdapterService.RunMonitor();
            return 0;
        }
        ApplicationConfiguration.Initialize();
        if (args is ["--verify" or "--panel-test", var file])
            return Diagnostics.Run(file, args[0] == "--panel-test");
        if (args is ["--benchmark" or "--render-test" or "--touch-test", var report])
            return Benchmark.Run(report, args[0]);
        try
        {
            switch (args.FirstOrDefault())
            {
                case "--install-driver": return Driver.Install() ? 10 : 0;
                case "--remove-driver": Driver.Remove(); return 0;
                case "--remove": Setup.Uninstall(); return 0;
                case "--run": Run(); return 0;
                case "--admin-touch":
                    if (!IsAdmin || !string.Equals(Environment.ProcessPath, Files.App, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Choose 'Control elevated windows' from the installed app's tray menu.");
                    Run(true);
                    return 0;
                case null:
                    if (Environment.ProcessPath!.Equals(Files.App, StringComparison.OrdinalIgnoreCase)) Run();
                    else Application.Run(new Setup());
                    return 0;
                default: return 2;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, Files.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    static void Run(bool restart = false)
    {
        // The original tray stays running until the user actually approves UAC.
        if (restart && EventWaitHandle.TryOpenExisting(Restart, out var request))
        {
            using (request) request.Set();
        }
        using var mutex = new Mutex(false, @"Local\P4Display7B-Running");
        try
        {
            if (!mutex.WaitOne(restart ? 9500 : 0)) return;
        }
        catch (AbandonedMutexException) { /* previous owner exited */ }
        try
        {
            using var tray = new Tray();
            Application.Run(tray);
        }
        finally { mutex.ReleaseMutex(); }
    }
}
