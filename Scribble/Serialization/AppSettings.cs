using System.Text.Json;
using Scribble.Models;

namespace Scribble.Serialization;

/// <summary>
/// Persisted user preferences (custom palette colors, etc.).
/// </summary>
public sealed class AppSettings
{
    public double SmoothingLevel { get; set; } = 0.5;

    public List<string> PaletteColors { get; set; } =
    [
        StrokeColor.White.ToHex(),
        StrokeColor.Black.ToHex(),
        StrokeColor.Red.ToHex(),
        StrokeColor.Blue.ToHex(),
        StrokeColor.Green.ToHex(),
        StrokeColor.Yellow.ToHex()
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static AppSettings FromJson(string json) =>
        JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
}
