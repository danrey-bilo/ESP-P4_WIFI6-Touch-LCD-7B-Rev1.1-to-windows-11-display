using System.Diagnostics;
using System.Reflection;

namespace P4Display;

internal static class Files
{
    internal static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "P4Display7B");
    internal static readonly string App = Path.Combine(Folder, "P4Display.exe");
    internal static readonly string LogPath = Path.Combine(Folder, "P4Display.log");
    internal static readonly string Version = typeof(Program).Assembly.GetName().Version!.ToString(3);
    internal const string Title = "P4 Display";
    static readonly object LogLock = new();

    internal static byte[] Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    internal static void Log(string text)
    {
        lock (LogLock)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 500000)
                    File.Move(LogPath, LogPath + ".old", true);
                File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text}\r\n");
            }
            catch (Exception) { /* A busy log file must not interrupt the display. */ }
        }
    }

    internal static void Open(string path, string args = "") =>
        Process.Start(new ProcessStartInfo(path, args) { UseShellExecute = true });
}
