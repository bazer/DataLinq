using System;
using System.Globalization;

namespace DataLinq.Attributes;

/// <summary>
/// Declares a fixed decimal default using an invariant, exact fixed-point string.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = true, AllowMultiple = false)]
public sealed class DefaultDecimalAttribute : DefaultAttribute
{
    public DefaultDecimalAttribute(string value) : base(Parse(value))
    {
    }

    private static decimal Parse(string value)
    {
        if (value is null)
            throw new ArgumentNullException(nameof(value));

        return TryParseExact(value, out var result)
            ? result
            : throw new ArgumentException("Expected an exactly representable invariant decimal literal.", nameof(value));
    }

    internal static bool TryParseExact(string text, out decimal value)
    {
        const NumberStyles styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        if (!decimal.TryParse(text, styles, CultureInfo.InvariantCulture, out value) || text.IndexOf('\0') >= 0)
            return false;

        // TryParse can silently round excess digits. Any such rounding reduces the input scale.
        var point = text.IndexOf('.');
        var scale = point < 0 ? 0 : text.Length - point - 1;
        return scale == ((decimal.GetBits(value)[3] >> 16) & 0xff);
    }
}
