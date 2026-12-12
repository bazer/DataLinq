using System.Globalization;
using System.Text;

namespace DataLinq.Metadata;

internal static class CSharpLiteralFormatter
{
    public static string FormatString(string value) =>
        $"\"{Escape(value, quote: '\"')}\"";

    public static string FormatChar(char value) =>
        $"'{Escape(value, quote: '\'')}'";

    public static string FormatSingle(float value) => value switch
    {
        float.NaN => "global::System.Single.NaN",
        float.PositiveInfinity => "global::System.Single.PositiveInfinity",
        float.NegativeInfinity => "global::System.Single.NegativeInfinity",
        0 when float.IsNegativeInfinity(1f / value) => "-0.0F",
        _ => value.ToString("R", CultureInfo.InvariantCulture) + "F"
    };

    public static string FormatDouble(double value) => value switch
    {
        double.NaN => "global::System.Double.NaN",
        double.PositiveInfinity => "global::System.Double.PositiveInfinity",
        double.NegativeInfinity => "global::System.Double.NegativeInfinity",
        0 when double.IsNegativeInfinity(1d / value) => "-0.0D",
        _ => value.ToString("R", CultureInfo.InvariantCulture) + "D"
    };

    private static string Escape(string value, char quote)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
            builder.Append(Escape(character, quote));

        return builder.ToString();
    }

    private static string Escape(char character, char quote)
    {
        if (character == quote)
            return "\\" + character;

        return character switch
        {
            '\\' => "\\\\",
            '\0' => "\\0",
            '\a' => "\\a",
            '\b' => "\\b",
            '\f' => "\\f",
            '\n' => "\\n",
            '\r' => "\\r",
            '\t' => "\\t",
            '\v' => "\\v",
            _ when char.IsControl(character) => "\\u" + ((int)character).ToString("x4", CultureInfo.InvariantCulture),
            _ => character.ToString()
        };
    }
}
