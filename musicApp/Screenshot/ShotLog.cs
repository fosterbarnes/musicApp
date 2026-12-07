using System;
using System.IO;

namespace musicApp.Screenshot;

/// <summary>The app has no console, so a shot run reports to the --shot-log file that shot.ps1 reads.</summary>
internal static class ShotLog
{
    public static void Write(string? path, string line)
    {
        if (!string.IsNullOrEmpty(path))
            File.AppendAllText(path, line + Environment.NewLine);
    }

    /// <summary>For failures before the request parsed.</summary>
    public static void WriteForArgs(string[] args, string line)
    {
        var at = Array.FindIndex(args, a => a.Equals("--shot-log", StringComparison.OrdinalIgnoreCase));
        Write(at >= 0 && at + 1 < args.Length ? args[at + 1] : null, line);
    }
}
