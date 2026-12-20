using System.Text;

namespace SplitScreen.Engine;

/// <summary>Journal de diagnostic tournant (1 Mo × 3 fichiers).</summary>
internal static class Log
{
    private const long MaxBytes = 1024 * 1024;
    private const int Keep = 3;
    private static readonly object Gate = new();
    private static string? _path;

    public static bool Verbose { get; set; }
    public static string Directory { get; private set; } = "";

    public static void Init(string directory)
    {
        Directory = directory;
        System.IO.Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "splitscreen.log");
    }

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg, Exception? ex = null) => Write("ERR ", ex is null ? msg : $"{msg} : {ex}");
    public static void Debug(string msg) { if (Verbose) Write("DBG ", msg); }

    private static void Write(string level, string msg)
    {
        if (_path is null) return;
        lock (Gate)
        {
            try
            {
                Rotate();
                File.AppendAllText(_path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {msg}{Environment.NewLine}", Encoding.UTF8);
            }
            catch { /* le journal ne doit jamais faire planter l'application */ }
        }
    }

    private static void Rotate()
    {
        var fi = new FileInfo(_path!);
        if (!fi.Exists || fi.Length < MaxBytes) return;
        for (int i = Keep - 1; i >= 1; i--)
        {
            string src = i == 1 ? _path! : $"{_path}.{i - 1}";
            string dst = $"{_path}.{i}";
            if (File.Exists(src)) File.Move(src, dst, overwrite: true);
        }
    }
}
