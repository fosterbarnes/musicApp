using System;
using System.Globalization;

namespace musicApp.Screenshot;

/// <summary>Window: the composited pixels, as the screen shows them. Render: WPF draws it again at any scale.</summary>
internal enum ShotCapture { Window, Render }

internal enum ShotPlayback { None, Playing, Paused }

/// <summary>
/// One scripted screenshot, from launch args (see .scripts\shot.ps1):
/// --shot &lt;view&gt; --shot-out &lt;png&gt; [--shot-log &lt;txt&gt;] [--shot-size default|max|WxH]
/// [--shot-capture window|render] [--shot-scale n] [--shot-state none|playing|paused]
/// [--shot-song &lt;search&gt;] [--shot-at &lt;seconds&gt;] [--shot-wait &lt;seconds&gt;]
/// </summary>
internal sealed record ShotRequest
{
    public required string View { get; init; }
    public string? Section { get; init; }
    public required string OutPath { get; init; }
    public string? LogPath { get; init; }
    /// <summary>Null keeps the window as a normal launch leaves it.</summary>
    public (double Width, double Height)? Size { get; init; }
    public bool Maximize { get; init; }
    public ShotCapture Capture { get; init; } = ShotCapture.Window;
    /// <summary>Render capture only; null renders at the monitor scale, like a screen capture.</summary>
    public double? Scale { get; init; }
    public ShotPlayback Playback { get; init; } = ShotPlayback.None;
    public string? Song { get; init; }
    public double AtSeconds { get; init; } = 60;
    /// <summary>Minimum time after setup before the first capture; animated views use only this.</summary>
    public double WaitSeconds { get; init; }

    /// <summary>Null when the args hold no --shot. Throws on a bad value so the script sees why.</summary>
    public static ShotRequest? Parse(string[] args)
    {
        var i = Array.FindIndex(args, a => a.Equals("--shot", StringComparison.OrdinalIgnoreCase));
        if (i < 0)
            return null;

        string? Value(string name)
        {
            var at = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (at < 0)
                return null;
            if (at + 1 >= args.Length)
                throw new ArgumentException($"{name} needs a value.");
            return args[at + 1];
        }

        var target = Value("--shot") ?? throw new ArgumentException("--shot needs a view.");
        var parts = target.Split('/', '>', ':');
        var view = parts[0].Trim();
        var section = parts.Length > 1 ? parts[1].Trim() : null;
        var size = Value("--shot-size") ?? "default";
        var maximize = size.Equals("max", StringComparison.OrdinalIgnoreCase);

        return new ShotRequest
        {
            View = view,
            Section = section,
            OutPath = Value("--shot-out") ?? throw new ArgumentException("--shot-out is required."),
            LogPath = Value("--shot-log"),
            Maximize = maximize,
            Size = maximize || size.Equals("default", StringComparison.OrdinalIgnoreCase) ? null : ParseSize(size),
            Capture = Value("--shot-capture") is { } c ? ParseEnum<ShotCapture>(c, "--shot-capture") : ShotCapture.Window,
            Scale = Value("--shot-scale") is { } s ? ParsePositive(s, "--shot-scale") : null,
            Playback = Value("--shot-state") is { } p ? ParseEnum<ShotPlayback>(p, "--shot-state") : ShotPlayback.None,
            Song = Value("--shot-song"),
            AtSeconds = Value("--shot-at") is { } a ? ParsePositive(a, "--shot-at") : 60,
            WaitSeconds = Value("--shot-wait") is { } w ? ParsePositive(w, "--shot-wait") : 0,
        };
    }

    private static (double, double) ParseSize(string text)
    {
        var wh = text.ToLowerInvariant().Split('x');
        if (wh.Length == 2 &&
            double.TryParse(wh[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var w) &&
            double.TryParse(wh[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var h) && w > 0 && h > 0)
            return (w, h);
        throw new ArgumentException($"--shot-size '{text}' is not default, max or WxH.");
    }

    private static T ParseEnum<T>(string text, string name) where T : struct, Enum =>
        Enum.TryParse<T>(text, ignoreCase: true, out var v) && Enum.IsDefined(v)
            ? v
            : throw new ArgumentException($"{name} '{text}' is not one of {string.Join(", ", Enum.GetNames<T>())}.");

    private static double ParsePositive(string text, string name) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0
            ? v
            : throw new ArgumentException($"{name} '{text}' is not a number >= 0.");
}
