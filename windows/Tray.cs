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
    readonly ToolStripMenuItem statusItem = new("Поиск платы…") { Enabled = false };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 300 };
    readonly Touch touch = new();
    readonly Task worker;
    volatile string status = "Поиск платы…";
    volatile string rate = "";
    readonly bool touchAvailable;

    internal Tray()
    {
        touchAvailable = Touch.Initialize();
        touch.Enable(touchAvailable);
        touch.FirstPress = ms => ThreadPool.QueueUserWorkItem(_ => Files.Log($"Сенсор. Первое нажатие принято API Windows за {ms:F1} мс"));
        touch.FirstRelease = ms => ThreadPool.QueueUserWorkItem(_ => Files.Log($"Сенсор. Первое отпускание принято API Windows за {ms:F1} мс"));
        var menu = new ContextMenuStrip();
        menu.Items.Add(statusItem);
        menu.Items.Add("Параметры экрана", null, (_, _) => Files.Open("ms-settings:display"));
        var sensor = new ToolStripMenuItem("Сенсор P4") { CheckOnClick = true, Checked = touchAvailable, Enabled = touchAvailable };
        sensor.CheckedChanged += (_, _) => touch.Enable(sensor.Checked);
        menu.Items.Add(sensor);
        var higher = new ToolStripMenuItem(admin ? "Управление окнами администратора" : "Управлять окнами администратора…")
        {
            Checked = admin,
            Enabled = !admin && touchAvailable,
            ToolTipText = "Запуск через UAC до выхода из программы. Автозапуск не меняется."
        };
        higher.Click += (_, _) => RequestAdmin();
        menu.Items.Add(higher);
        var start = new ToolStripMenuItem("Запуск при входе") { CheckOnClick = true, Checked = Setup.AutoStart };
        start.CheckedChanged += (_, _) => Setup.AutoStart = start.Checked;
        menu.Items.Add(start);
        menu.Items.Add("Открыть журнал", null, (_, _) => ShowLog());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Отключить и выйти", null, (_, _) => ExitThread());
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
        Files.Log($"Запуск P4 Display {Files.Version}. " + (admin ? "Администратор. " : "Обычные права. ") +
            (touchAvailable ? "Сенсор разрешён" : "Windows отклонила инициализацию сенсора"));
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
            Files.Log("Запрос UAC отменён. Сохранены обычные права.");
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, Files.Title); }
    }

    void ShowLog()
    {
        if (!admin) { Files.Open(Files.LogPath); return; }
        // Do not open an external editor with elevated privileges.
        try
        {
            var log = new Form { Text = "Журнал P4 Display", ClientSize = new Size(810, 450) };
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

    void MonitorBoard(CancellationToken cancel)
    {
        bool detached = false;
        long lastCheck = 0;
        try
        {
            using var video = new Video();
            video.FrameRate = fps => rate = fps >= 1 ? $" · {fps:F0} кадр/с" : " · покой";
            while (!cancel.IsCancellationRequested)
            {
                try
                {
                    var binding = BoardBinding.Load() ??
                        throw new InvalidOperationException("Выберите плату в установщике P4 Display.");
                    var port = binding.Match(UsbPort.Connected());
                    if (port == null)
                    {
                        if (!detached || Environment.TickCount64 - lastCheck > 7000)
                        {
                            Displays.Detach();
                            detached = true;
                            lastCheck = Environment.TickCount64;
                        }
                        SetStatus("Ожидание USB-C");
                        cancel.WaitHandle.WaitOne(900);
                        continue;
                    }
                    string name = port.Name;
                    SetStatus($"Подключение через {name}");
                    using var link = Link.Connect(port, cancel);
                    detached = false;
                    while (!cancel.IsCancellationRequested)
                    {
                        var target = Displays.Attach(cancel);
                        Displays.Remember(target.Bounds.Location);
                        SetStatus($"1024×600 · {name} · " + (link.TouchPresent && touchAvailable ? "GT911" : "сенсор недоступен"));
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
                    touch.SetTarget(null);
                    SetStatus(ex.Message);
                    if (!cancel.WaitHandle.WaitOne(800))
                    {
                        if (!detached && BoardBinding.Load()?.Match(UsbPort.Connected()) == null)
                        {
                            try { Displays.Detach(); detached = true; } catch (Exception error) { Files.Log(error.Message); }
                        }
                        cancel.WaitHandle.WaitOne(1000);
                    }
                }
            }
        }
        finally
        {
            touch.SetTarget(null);
            if (!keepDisplay)
            {
                try { Displays.Detach(); } catch (Exception ex) { Files.Log(ex.Message); }
            }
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
