using System;
using System.Diagnostics;
using System.IO;

namespace UniversalPOS.Desktop.Startup;

/// <summary>Minimal file log (%LocalAppData%\NexusPOS\logs). Errors get a short reference id the user can quote.</summary>
public static class AppLog
{
    private static readonly object Gate = new();

    public static string Directory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexusPOS", "logs");

    public static void Info(string message) => Write("INFO ", message);

    /// <summary>Logs the full exception and returns the reference id written next to it.</summary>
    public static string Error(string context, Exception exception)
    {
        string reference = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        Write("ERROR", $"[{reference}] {context}{Environment.NewLine}{exception}");
        return reference;
    }

    private static void Write(string level, string message)
    {
        Trace.WriteLine($"{level} {message}");
        try
        {
            lock (Gate)
            {
                System.IO.Directory.CreateDirectory(Directory);
                string file = Path.Combine(Directory, $"nexuspos-{DateTime.Now:yyyyMMdd}.log");
                File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging must never be the reason an operation fails.
        }
    }
}
