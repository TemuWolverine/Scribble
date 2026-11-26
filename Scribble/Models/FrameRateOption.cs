using System.Globalization;

namespace Scribble.Models;

/// <summary>
/// Represents a selectable video/animation frame rate (including fractional NTSC rates).
/// </summary>
public sealed record FrameRateOption(double Value, string Label)
{
    public const double MatchTolerance = 0.005;

    public static FrameRateOption Fps23976 { get; } = new(23.976, "23.976");
    public static FrameRateOption Fps24 { get; } = new(24.0, "24");
    public static FrameRateOption Fps25 { get; } = new(25.0, "25");
    public static FrameRateOption Fps2997 { get; } = new(29.97, "29.97");
    public static FrameRateOption Fps30 { get; } = new(30.0, "30");
    public static FrameRateOption Fps50 { get; } = new(50.0, "50");
    public static FrameRateOption Fps5994 { get; } = new(59.94, "59.94");
    public static FrameRateOption Fps60 { get; } = new(60.0, "60");

    public static IReadOnlyList<FrameRateOption> Standard { get; } =
    [
        Fps23976,
        Fps24,
        Fps25,
        Fps2997,
        Fps30,
        Fps50,
        Fps5994,
        Fps60
    ];

    public static string Format(double fps) =>
        Math.Round(fps, 3).ToString("0.###", CultureInfo.InvariantCulture);

    public static FrameRateOption FromValue(double fps)
    {
        if (double.IsNaN(fps) || double.IsInfinity(fps) || fps <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(fps), "Frame rate must be a positive finite number.");
        }

        foreach (var standard in Standard)
        {
            if (Math.Abs(standard.Value - fps) < MatchTolerance)
            {
                return standard;
            }
        }

        double rounded = Math.Round(fps, 3);
        return new FrameRateOption(rounded, Format(rounded));
    }

    public override string ToString() => Label;
}
