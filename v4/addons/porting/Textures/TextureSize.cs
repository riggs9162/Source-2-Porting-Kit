using System.Globalization;

namespace PortingKit.Addons.Porting;

/// <summary>The texture size settings every port tool offers, and the cap each one stands for.</summary>
/// <remarks>A cap is a whole number. A positive cap limits the longest edge to that many pixels, zero keeps the native size,
/// and a negative cap divides every texture by its magnitude, so -2 halves each texture whatever size it started at.
/// <see cref="Textures.ScaledSize"/> is the one place that reads it.</remarks>
public static class TextureSize
{
    /// <summary>Fixed caps first, then the native size and fractions of it.</summary>
    public static readonly string[] Choices = ["512", "1024", "2048", "4096", "original", "half", "quarter", "eighth"];

    /// <summary>The cap a setting stands for, or null when it is not one of <see cref="Choices"/>.</summary>
    public static int? TryParse(string value) => value.ToLowerInvariant() switch
    {
        "original" => 0,
        "half" => -2,
        "quarter" => -4,
        "eighth" => -8,
        "512" or "1024" or "2048" or "4096" => int.Parse(value, CultureInfo.InvariantCulture),
        _ => null
    };

    /// <summary>The cap a setting stands for.</summary>
    public static int Parse(string value) => TryParse(value) ?? throw new InvalidDataException($"{value} must be one of {string.Join(", ", Choices)}");

    /// <summary>How a cap reads in a log line.</summary>
    public static string Describe(int cap) => cap switch
    {
        0 => "native size",
        < 0 => $"1/{-cap} of native size",
        _ => $"<={cap}px longest edge"
    };
}
