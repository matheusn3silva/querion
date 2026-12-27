using System;
using System.Globalization;
using System.Text;

namespace Querion.Core.Execution;

/// <summary>Transforma um valor do banco em texto: curto para a grade, inteiro para copiar e exportar.</summary>
internal static class CellText
{
    private const int MaximumLength = 500;
    private const int MaximumBytes = 32;

    public static string Format(object value, string typeName) => value switch
    {
        string text => Shorten(text),
        bool flag => flag ? "1" : "0",
        byte[] bytes => FormatBytes(bytes, MaximumBytes),
        DateTime date => FormatDate(date, typeName),
        DateTimeOffset date => date.ToString(DateTimePattern(date.Ticks) + " zzz", CultureInfo.CurrentCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.CurrentCulture),
        _ => Shorten(value.ToString() ?? ""),
    };

    /// <summary>Valor inteiro, sem cortar nem trocar quebras de linha.</summary>
    public static string FormatFull(object value, string typeName) => value switch
    {
        string text => text,
        byte[] bytes => FormatBytes(bytes, bytes.Length),
        _ => Format(value, typeName),
    };

    /// <summary>Números ficam alinhados à direita.</summary>
    public static bool IsNumber(string typeName) => typeName.ToUpperInvariant() switch
    {
        "TINYINT" or "SMALLINT" or "INT" or "INTEGER" or "BIGINT" or "DECIMAL" or "NUMERIC" or "MONEY" or "SMALLMONEY" => true,
        "FLOAT" or "REAL" or "DOUBLE PRECISION" => true,
        _ => false,
    };

    private static string Shorten(string text)
    {
        var length = Math.Min(text.Length, MaximumLength);
        var result = new StringBuilder(length + 1);
        for (var i = 0; i < length; i++)
        {
            // A grade mostra uma linha só por célula.
            result.Append(char.IsControl(text[i]) ? ' ' : text[i]);
        }

        if (text.Length > length) result.Append('…');
        return result.ToString();
    }

    private static string FormatDate(DateTime date, string typeName) =>
        string.Equals(typeName, "date", StringComparison.OrdinalIgnoreCase)
            ? date.ToString("d", CultureInfo.CurrentCulture)
            : date.ToString(DateTimePattern(date.Ticks), CultureInfo.CurrentCulture);

    /// <summary>Data e hora como no Windows do usuário, com os decimais logo depois dos segundos.</summary>
    private static string DateTimePattern(long ticks)
    {
        var culture = CultureInfo.CurrentCulture;
        var pattern = culture.DateTimeFormat.ShortDatePattern + " " + culture.DateTimeFormat.LongTimePattern;
        var fraction = ticks % TimeSpan.TicksPerSecond;
        if (fraction == 0) return pattern;

        var digits = fraction.ToString("0000000", CultureInfo.InvariantCulture).TrimEnd('0');
        return pattern.Replace("ss", $"ss'{culture.NumberFormat.NumberDecimalSeparator}{digits}'");
    }

    private static string FormatBytes(byte[] bytes, int maximum)
    {
        var length = Math.Min(bytes.Length, maximum);
        var result = new StringBuilder("0x", 2 + (length * 2) + 1);
        for (var i = 0; i < length; i++) result.Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
        if (bytes.Length > length) result.Append('…');
        return result.ToString();
    }
}
