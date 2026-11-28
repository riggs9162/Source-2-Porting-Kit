using System.Numerics;

namespace PortingKit.Addons.Porting;

/// <summary>Shared material defaults, and number formatting matching the Python format specifiers the VMT text was defined with.</summary>
public static class MaterialDefaults
{
    /// <summary>How much of a metal's albedo a model's basetexture loses.</summary>
    /// <remarks>Source 2 gives a metal no diffuse at all, but its replacement in Source 1, one nearby cubemap and an unnormalised Phong
    /// lobe, returns far less light than Source 2's image-based lighting does. Removing nearly all of the diffuse, as 0.92 did, left
    /// metal props close to black; 0.6 keeps two fifths of it, and $phongalbedoboost gives the highlight its full colour back.</remarks>
    public const double MetalDiffuseSuppression = 0.6;

    /// <summary>The same for brushes, whose reflection mask carries the full reflection with no $envmaptint and was tuned in game at this value.</summary>
    public const double BrushMetalDiffuseSuppression = 0.92;

    /// <summary>Fixed-point text rounded half-to-even on the exact binary value, as <c>f"{value:.3f}"</c> does.</summary>
    /// <remarks>Standard .NET fixed formatting breaks exact ties away from zero, so 0.5625 would read 0.563 instead of 0.562 and change VMT text.</remarks>
    public static string Fixed(double value, int decimals)
    {
        if (double.IsNaN(value)) return "nan";
        if (double.IsInfinity(value)) return value > 0 ? "inf" : "-inf";
        var bits = BitConverter.DoubleToInt64Bits(value);
        var negative = bits < 0;
        var exponent = (int)((bits >> 52) & 0x7FF);
        var mantissa = bits & 0xFFFFFFFFFFFFFL;
        if (exponent == 0) exponent++;
        else mantissa |= 1L << 52;
        exponent -= 1075;
        var numerator = new BigInteger(mantissa) * BigInteger.Pow(10, decimals);
        BigInteger scaled;
        if (exponent >= 0) scaled = numerator << exponent;
        else
        {
            var denominator = BigInteger.One << -exponent;
            scaled = BigInteger.DivRem(numerator, denominator, out var remainder);
            var twice = remainder * 2;
            if (twice > denominator || (twice == denominator && !scaled.IsEven)) scaled += 1;
        }
        var digits = scaled.ToString().PadLeft(decimals + 1, '0');
        var text = decimals == 0 ? digits : digits[..^decimals] + "." + digits[^decimals..];
        return negative ? "-" + text : text;
    }
}
