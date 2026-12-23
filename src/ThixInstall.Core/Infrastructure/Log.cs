using System.Text;

namespace ThixInstall.Core.Infrastructure;

/// <summary>
/// A small daily log file in the data folder. Never write passwords, tokens or script contents into it: the log is
/// what a user sends along with a problem.
/// </summary>
public static class Log
{
    private static readonly object Gate = new();

    /// <summary>What "Protokoll öffnen" opens: the log of today, else the folder.</summary>
    public static string Location => File.Exists(Today) ? Today : AppPaths.LogDirectory;

    private static string Today => Path.Combine(AppPaths.LogDirectory, $"thixinstall-{DateTime.Now:yyyyMMdd}.log");

    public static void Info(string message) => Write("INFO ", message);

    public static void Warning(string message) => Write("WARN ", message);

    public static void Error(string message, Exception? exception = null) =>
        Write("ERROR", exception is null ? message : $"{message}: {exception}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.LogDirectory);
                File.AppendAllText(Today, $"{DateTime.Now:HH:mm:ss.fff} {level} {message}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch (IOException)
        {
            // logging must never break the application
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
