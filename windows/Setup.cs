using System.Diagnostics;
using Microsoft.Win32;

namespace P4Display;

internal sealed class Setup : Form
{
    const string Startup = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Removal = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\P4Display7B";
    const string KeyName = "P4Display7B";
    readonly CheckBox startup;
    readonly ComboBox ports = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        Bounds = new Rectangle(26, 231, 369, 36),
        AccessibleName = "Порт платы"
    };
    readonly Button install;

    static void Shortcut(bool create)
    {
        try
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "P4 Display 7B.lnk");
            if (File.Exists(path) != create && Type.GetTypeFromProgID("WScript.Shell") is { } type)
            {
                dynamic shell = Activator.CreateInstance(type)!;
                dynamic shortcut = shell.CreateShortcut(path);
                if (create)
                {
                    shortcut.TargetPath = Files.App;
                    shortcut.Arguments = "--run";
                    shortcut.WorkingDirectory = Files.Folder;
                    shortcut.Save();
                }
                else if (string.Equals((string)shortcut.TargetPath, Files.App, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(path);
                }
            }
        }
        catch (Exception ex) { Files.Log("Ярлык меню Пуск. " + ex.Message); }
    }

    internal static bool AutoStart
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(Startup);
            return k?.GetValue(KeyName) as string == $"\"{Files.App}\" --run";
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(Startup);
            if (value) k.SetValue(KeyName, $"\"{Files.App}\" --run");
            else k.DeleteValue(KeyName, false);
        }
    }

    internal Setup()
    {
        Text = "Установка P4 Display";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(552, 482);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.White;
        Font = new Font("Segoe UI", 10);
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        var banner = new Panel { BackColor = Color.FromArgb(14, 32, 49), Bounds = new Rectangle(0, 0, 552, 104) };
        banner.Controls.Add(new Label
        {
            Text = "P4 Display",
            Font = new Font("Segoe UI Semibold", 21),
            ForeColor = Color.White,
            Bounds = new Rectangle(22, 12, 500, 47)
        });
        banner.Controls.Add(new Label
        {
            Text = "Waveshare 7B     /     1024 × 600     /     USB-C",
            AutoSize = true,
            ForeColor = Color.FromArgb(120, 226, 211),
            Location = new Point(26, 63)
        });
        banner.Controls.Add(new Label
        {
            Text = $"v{Files.Version}",
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Color.FromArgb(120, 226, 211),
            Bounds = new Rectangle(404, 26, 118, 30)
        });
        Controls.Add(banner);
        Controls.Add(new Label
        {
            Text = "Отдельный рабочий стол Windows",
            Font = new Font("Segoe UI Semibold", 13),
            Bounds = new Rectangle(24, 122, 505, 32)
        });
        Controls.Add(new Label
        {
            Text = "Подключите прошитую плату к разъёму USB. Выберите порт и проверьте надпись WAITING FOR WINDOWS на экране.",
            Bounds = new Rectangle(25, 164, 505, 68)
        });
        Controls.Add(ports);
        var refresh = new Button { Text = "Обновить", Bounds = new Rectangle(409, 228, 116, 34) };
        refresh.Click += (_, _) => RefreshPorts();
        Controls.Add(refresh);
        Controls.Add(new Label
        {
            Text = $"Windows запросит права администратора для установки Virtual Display Driver {Driver.Version} (SignPath Foundation).",
            Bounds = new Rectangle(25, 282, 505, 53),
            ForeColor = Color.FromArgb(59, 76, 93)
        });
        startup = new CheckBox { Text = "Запускать при входе в Windows", Checked = !File.Exists(Files.App) || AutoStart, AutoSize = true, Location = new Point(26, 341) };
        Controls.Add(startup);
        install = new Button
        {
            Text = "Установить",
            Bounds = new Rectangle(366, 418, 158, 39),
            BackColor = Color.FromArgb(0, 101, 96),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };
        install.FlatAppearance.BorderSize = 0;
        ports.SelectedIndexChanged += (_, _) => install.Enabled = ports.SelectedItem is UsbPort;
        RefreshPorts();
        install.Click += async (_, _) => await Install();
        Controls.Add(install);
        Controls.Add(new Label
        {
            Text = "Для некоммерческого использования   ·   PolyForm 1.0.0",
            ForeColor = Color.FromArgb(66, 90, 104),
            Bounds = new Rectangle(25, 377, 505, 29)
        });
        AcceptButton = install;
        var close = new Button { Text = "Отмена", Bounds = new Rectangle(236, 418, 118, 39), DialogResult = DialogResult.Cancel };
        Controls.Add(close);
        CancelButton = close;
        if (File.Exists(Files.App))
        {
            var remove = new Button { Text = "Удалить", Bounds = new Rectangle(25, 418, 117, 39) };
            remove.Click += (_, _) =>
            {
                try { Uninstall(); Close(); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, Files.Title); }
            };
            Controls.Add(remove);
        }
    }

    void RefreshPorts()
    {
        ports.Items.Clear();
        var available = UsbPort.Connected().ToArray();
        ports.Items.AddRange(available);
        if (available.Length == 0) ports.Items.Add("Подключите плату по USB-C");
        if (ports.Items.Count == 1) ports.SelectedIndex = 0;
        install.Enabled = ports.SelectedItem is UsbPort;
    }

    static int Elevated(string operation)
    {
        using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, operation)
        {
            Verb = "runas",
            UseShellExecute = true
        })!;
        child.WaitForExit();
        return child.ExitCode;
    }

    static void StopApp()
    {
        if (EventWaitHandle.TryOpenExisting(Program.Shutdown, out var quit))
        {
            using (quit) quit.Set();
            for (int i = 0; i < 85; ++i)
            {
                Thread.Sleep(100);
                if (!EventWaitHandle.TryOpenExisting(Program.Shutdown, out var handle)) return;
                handle.Dispose();
            }
            throw new InvalidOperationException("Сначала закройте P4 Display через значок в трее.");
        }
    }

    async Task Install()
    {
        if (ports.SelectedItem is not UsbPort selected) return;
        Enabled = false;
        ControlBox = false;
        install.Text = "Установка…";
        try
        {
            Driver.ReadPackage();
            StopApp();
            install.Text = "Проверка…";
            var binding = await Task.Run(() => Link.Pair(selected));
            install.Text = "Установка…";
            int state = await Task.Run(() => Elevated("--install-driver"));
            if (state != 0 && state != 10) return;
            Directory.CreateDirectory(Files.Folder);
            File.Copy(Environment.ProcessPath!, Files.App, true);
            File.WriteAllBytes(Path.Combine(Files.Folder, "VirtualDisplayDriver-LICENSE.txt"), Files.Resource("LICENSE.txt"));
            foreach (var name in new[] { "P4Display-LICENSE.txt", "dotnet-MIT.txt", "dotnet-notices.txt" })
                File.WriteAllBytes(Path.Combine(Files.Folder, name), Files.Resource(name));
            binding.Save();
            AutoStart = startup.Checked;
            Shortcut(true);
            using (var app = Registry.CurrentUser.CreateSubKey(Removal))
            {
                app.SetValue("DisplayName", "P4 Display для Waveshare 7B");
                app.SetValue("DisplayIcon", Files.App);
                app.SetValue("DisplayVersion", Files.Version);
                app.SetValue("UninstallString", $"\"{Files.App}\" --remove");
                app.SetValue("NoModify", 1);
                app.SetValue("NoRepair", 1);
            }
            Files.Open(Files.App, "--run");
            MessageBox.Show(this, state == 10 ? "Для завершения установки Windows запросила перезагрузку." :
                "Программа запущена. В параметрах дисплея Windows можно перетащить экран P4 на нужную сторону. Оставьте основной монитор главным.",
                Files.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Files.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            if (!IsDisposed) { install.Text = "Установить"; Enabled = true; ControlBox = true; }
        }
    }

    internal static void Uninstall()
    {
        if (MessageBox.Show("Удалить P4 Display, его автозапуск и установленный им виртуальный адаптер? Прошивка платы сохранится.",
            Files.Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        StopApp();
        if (Elevated("--remove-driver") != 0) return;
        AutoStart = false;
        Shortcut(false);
        Registry.CurrentUser.DeleteSubKey(Removal, false);
        foreach (var name in new[] { "VirtualDisplayDriver-LICENSE.txt", "P4Display.log", "P4Display.log.old", "position.txt", "board.json", "P4Display-LICENSE.txt", "dotnet-MIT.txt", "dotnet-notices.txt" })
            File.Delete(Path.Combine(Files.Folder, name));
        if (Environment.ProcessPath!.Equals(Files.App, StringComparison.OrdinalIgnoreCase))
        {
            // The currently running executable is locked. Delete only this file after our process exits.
            string ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            const string cleanup = """
                Wait-Process -Id ([int]$env:P4_REMOVAL_PID) -ErrorAction SilentlyContinue
                $file = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'P4Display7B\P4Display.exe'
                if ((Get-FileHash -LiteralPath $file).Hash -eq $env:P4_REMOVAL_HASH) {
                    Remove-Item -LiteralPath $file
                }
                """;
            var start = new ProcessStartInfo(ps)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                ArgumentList = { "-NoProfile", "-NonInteractive", "-Command", cleanup }
            };
            start.Environment["P4_REMOVAL_PID"] = Environment.ProcessId.ToString();
            start.Environment["P4_REMOVAL_HASH"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Files.App)));
            Process.Start(start);
        }
        else if (File.Exists(Files.App)) File.Delete(Files.App);
    }
}
