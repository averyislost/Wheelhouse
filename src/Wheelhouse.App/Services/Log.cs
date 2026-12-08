using System.IO;

namespace Wheelhouse.App.Services;

/// <summary>A small log file for troubleshooting (sent along with bug reports). Kept under 1 MB.</summary>
public static class Log
{
    private static readonly object Lock = new();
    private static string? _path;

    public static void Initialize(string path)
    {
        _path = path;
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000)
                File.Move(path, Path.ChangeExtension(path, ".old.log"), overwrite: true);
        }
        catch
        {
            // Logging is best effort.
        }
    }

    public static void Info(string message) => Write("INFO ", message);

    public static void Error(string message, Exception? ex) => Write("ERROR", ex is null ? message : $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        if (_path is null) return;
        lock (Lock)
        {
            try
            {
                File.AppendAllText(_path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {message}{Environment.NewLine}");
            }
            catch
            {
                // Best effort.
            }
        }
    }
}
