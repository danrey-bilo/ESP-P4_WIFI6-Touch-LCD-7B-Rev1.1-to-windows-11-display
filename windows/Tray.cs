using System.Diagnostics;
using Microsoft.Win32;

namespace P4Display;

internal sealed class Tray : ApplicationContext
{
    readonly CancellationTokenSource stop = new();
    readonly EventWaitHandle exit = new(false, EventResetMode.AutoReset, Program.Shutdown);
    readonly EventWaitHandle restart = new(false, EventResetMode.AutoReset, Program.Restart);
    volatile bool keepDisplay;
    readonly bool admin = Program.IsAdmin;
    readonly NotifyIcon icon;
    readonly ToolStripMenuItem statusItem = new("Looking for the board…") { Enabled = false };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 300 };
    readonly Touch touch = new();
    readonly Task worker;
    volatile string status = "Looking for the board…";
    volatile string rate = "";
    readonly bool touchAvailable;

    internal Tray()
    {
        touchAvailable = Touch.Initialize();
        touch.Enable(touchAvailable);
        touch.FirstPress = ms => ThreadPool.QueueUserWorkItem(_ => Files.Log($"Windows accepted the first touch press in {ms:F1} ms."));
        touch.FirstRelease = ms => ThreadPool.QueueUserWorkItem(_ => Files.Log($"Windows accepted the first touch release in {ms:F1} ms."));
        var menu = new ContextMenuStrip();
        menu.Items.Add(statusItem);
        menu.Items.Add("Display settings", null, (_, _) => Files.Open("ms-settings:display"));
        var sensor = new ToolStripMenuItem("P4 touch input") { CheckOnClick = true, Checked = touchAvailable, Enabled = touchAvailable };
        sensor.CheckedChanged += (_, _) => touch.Enable(sensor.Checked);
        menu.Items.Add(sensor);
        var higher = new ToolStripMenuItem(admin ? "Control elevated windows" : "Control elevated windows…")
        {
            Checked = admin,
            Enabled = !admin && touchAvailable,
            ToolTipText = "Run as administrator until you exit. Startup settings stay unchanged."
        };
        higher.Click += (_, _) => RequestAdmin();
        menu.Items.Add(higher);
        var start = new ToolStripMenuItem("Start at sign-in") { CheckOnClick = true, Checked = Setup.AutoStart };
        start.CheckedChanged += (_, _) => Setup.AutoStart = start.Checked;
        menu.Items.Add(start);
        menu.Items.Add("Open log", null, (_, _) => ShowLog());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Disconnect and exit", null, (_, _) => ExitThread());
        icon = new NotifyIcon
        {
            Text = Files.Title,
            Visible = true,
            Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application,
            ContextMenuStrip = menu
        };
        icon.DoubleClick += (_, _) => Files.Open("ms-settings:display");
        timer.Tick += (_, _) =>
        {
            if (restart.WaitOne(0)) { keepDisplay = true; ExitThread(); return; }
            if (exit.WaitOne(0)) { ExitThread(); return; }
            var value = status + rate;
            statusItem.Text = value;
            icon.Text = "P4 · " + value[..Math.Min(value.Length, 57)];
        };
        timer.Start();
        Files.Log($"Starting P4 Display {Files.Version}. " + (admin ? "Running as administrator. " : "Running as a standard user. ") +
            (touchAvailable ? "Touch input enabled." : "Windows could not initialize touch input."));
        SystemEvents.DisplaySettingsChanged += LayoutChanged;
        SystemEvents.SessionEnding += Ending;
        worker = Task.Run(() => MonitorBoard(stop.Token));
    }

    void Ending(object? sender, SessionEndingEventArgs e) => stop.Cancel();
    void LayoutChanged(object? sender, EventArgs e) => touch.SetTarget(null);

    static void RequestAdmin()
    {
        try
        {
            using var app = Process.Start(new ProcessStartInfo(Files.App, "--admin-touch")
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Files.Folder
            });
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Files.Log("UAC prompt canceled. Continuing with standard privileges.");
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, Files.Title); }
    }

    void ShowLog()
    {
        if (!admin) { Files.Open(Files.LogPath); return; }
        // Do not open an external editor with elevated privileges.
        try
        {
            var log = new Form { Text = "P4 Display log", ClientSize = new Size(810, 450) };
            log.Controls.Add(new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Lines = File.ReadLines(Files.LogPath).TakeLast(100).Reverse().ToArray()
            });
            log.Show();
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, Files.Title); }
    }

    void SetStatus(string value)
    {
        if (status == value) return;
        rate = "";
        Files.Log(value);
        status = value;
    }

    void DisconnectDisplay()
    {
        touch.SetTarget(null);
        try { Displays.Detach(); }
        catch (Exception ex) { Files.Log(ex.Message); }
    }

    void MonitorBoard(CancellationToken cancel)
    {
        long nextCheck = 0;
        try
        {
            using var video = new Video();
            video.FrameRate = fps => rate = fps >= 1 ? $" · {fps:F0} fps" : " · idle";
            while (!cancel.IsCancellationRequested)
            {
                try
                {
                    var binding = BoardBinding.Load() ??
                        throw new InvalidOperationException("Select your board in P4 Display Setup.");
                    var port = binding.Match(UsbPort.Connected());
                    if (port == null)
                    {
                        if (Environment.TickCount64 >= nextCheck)
                        {
                            DisconnectDisplay();
                            nextCheck = Environment.TickCount64 + 3000;
                        }
                        SetStatus("Waiting for USB-C");
                        cancel.WaitHandle.WaitOne(500);
                        continue;
                    }
                    string name = port.Name;
                    SetStatus($"Connecting on {name}");
                    using var link = Link.Connect(port, cancel);
                    using var presence = DisplayPresence.Open(port, link, cancel);
                    nextCheck = 0;
                    while (!cancel.IsCancellationRequested)
                    {
                        var target = Displays.Attach(cancel);
                        Displays.Remember(target.Bounds.Location);
                        SetStatus($"1024×600 · {name} · " + (link.TouchPresent && touchAvailable ? "GT911" : "touch unavailable"));
                        video.Stream(link, target, touch, cancel);
                    }
                    link.Send(Wire.Idle);
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // A stale COM entry does not prove that the paired firmware is alive.
                    if (!keepDisplay) DisconnectDisplay();
                    SetStatus(ex.Message);
                    cancel.WaitHandle.WaitOne(900);
                }
            }
        }
        finally
        {
            if (keepDisplay) touch.SetTarget(null);
            else DisconnectDisplay();
        }
    }

    protected override void ExitThreadCore()
    {
        timer.Stop();
        stop.Cancel();
        try { worker.Wait(5500); } catch (Exception ex) { Files.Log(ex.Message); }
        icon.Visible = false;
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.DisplaySettingsChanged -= LayoutChanged;
            SystemEvents.SessionEnding -= Ending;
            timer.Dispose();
            icon.Dispose();
            exit.Dispose();
            restart.Dispose();
            if (worker.IsCompleted) stop.Dispose();
        }
        base.Dispose(disposing);
    }
}
