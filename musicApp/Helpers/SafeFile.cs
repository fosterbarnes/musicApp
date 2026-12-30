using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;

namespace musicApp.Helpers;

/// <summary>
/// Reads and writes the app's data files so that a crash, a full disk or a power cut never costs the user more than
/// the last save: writes go to a temp file that is flushed and swapped in, and the version before is kept as .bak.
/// </summary>
public static class SafeFile
{
    private const int LockedAttempts = 10;
    private const int LockedRetryMs = 50;

    private static readonly ConcurrentDictionary<string, object> Locks = new(StringComparer.OrdinalIgnoreCase);

    public static void Write(string path, Action<Stream> write)
    {
        lock (Locks.GetOrAdd(path, _ => new object()))
        {
            var temp = path + ".tmp";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }

            RetryWhileLocked(() =>
            {
                if (File.Exists(path))
                    File.Replace(temp, path, path + ".bak", ignoreMetadataErrors: true);
                else
                    File.Move(temp, path);
                return true;
            });
        }
    }

    /// <summary>
    /// The parsed file. When it is damaged, a copy is kept as .damaged and the .bak version is restored. Null when
    /// there is no file or neither version is usable. Throws when another program keeps the file locked: callers
    /// must not take that for an empty file and save over it.
    /// </summary>
    public static T? Read<T>(string path, Func<Stream, T?> parse) where T : class
    {
        lock (Locks.GetOrAdd(path, _ => new object()))
        {
            if (!File.Exists(path))
                return null;
            if (TryParse(path, parse) is { } value)
                return value;

            RetryWhileLocked(() => { File.Copy(path, path + ".damaged", overwrite: true); return true; });
            var backup = path + ".bak";
            if (!File.Exists(backup) || TryParse(backup, parse) is not { } saved)
                return null;
            RetryWhileLocked(() => { File.Copy(backup, path, overwrite: true); return true; });
            return saved;
        }
    }

    private static T? TryParse<T>(string path, Func<Stream, T?> parse) where T : class
    {
        using var stream = RetryWhileLocked(() => File.OpenRead(path));
        try
        {
            return parse(stream);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    // Antivirus, backup and indexing tools open files for a moment.
    private static T RetryWhileLocked<T>(Func<T> action)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return action();
            }
            catch (Exception ex) when (attempt < LockedAttempts && ex is (IOException or UnauthorizedAccessException) &&
                                       ex is not FileNotFoundException)
            {
                Thread.Sleep(LockedRetryMs);
            }
        }
    }
}
