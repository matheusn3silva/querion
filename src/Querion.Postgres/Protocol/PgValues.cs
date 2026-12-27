using System;
using System.Globalization;

namespace Querion.Postgres.Protocol;

/// <summary>
/// Número como o servidor escreveu, com todos os dígitos. O numeric vai muito além do que o decimal do .NET guarda.
/// </summary>
internal sealed class PgNumber(string text) : IFormattable
{
    /// <summary>Só troca o ponto pelo separador decimal do Windows do usuário.</summary>
    public string ToString(string? format, IFormatProvider? provider) =>
        text.Replace(".", NumberFormatInfo.GetInstance(provider).NumberDecimalSeparator);

    public override string ToString() => text;
}

/// <summary>Transforma o texto que o servidor envia em um valor para a grade.</summary>
internal static class PgValues
{
    private const int Boolean = 16;
    private const int Date = 1082;
    private const int Timestamp = 1114;
    private const int TimestampWithZone = 1184;

    private static readonly string[] ZoneFormats = ["yyyy-MM-dd HH:mm:ss.FFFFFFzz", "yyyy-MM-dd HH:mm:ss.FFFFFFzzz"];

    /// <summary>Nome do tipo, para os que a tela trata de forma especial. Os outros ficam sem nome.</summary>
    public static string NameOf(int type) => type switch
    {
        Boolean => "boolean",
        20 => "bigint",
        21 => "smallint",
        23 => "integer",
        700 => "real",
        701 => "double precision",
        790 => "money",
        Date => "date",
        Timestamp => "timestamp",
        TimestampWithZone => "timestamptz",
        1700 => "numeric",
        _ => "",
    };

    /// <summary>O que não tem um formato conhecido, como "infinity" ou uma data antes de Cristo, continua como texto.</summary>
    public static object Convert(int type, string text)
    {
        switch (type)
        {
            case Boolean:
                return text == "t" ? "true" : "false";
            case 20 or 21 or 23 or 700 or 701 or 1700 when text.Length > 0 && text[text.Length - 1] is >= '0' and <= '9':
                return new PgNumber(text);
            case Date when DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date):
                return date;
            case Timestamp when DateTime.TryParseExact(
                text, "yyyy-MM-dd HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture, DateTimeStyles.None, out var moment):
                return moment;
            case TimestampWithZone when DateTimeOffset.TryParseExact(
                text, ZoneFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var zoned):
                return zoned;
            default:
                return text;
        }
    }

    /// <summary>Quantos bytes formam caracteres completos, para um corte não estragar o último.</summary>
    public static int WholeCharacters(byte[] text)
    {
        var last = text.Length - 1;
        while (last >= 0 && last > text.Length - 4 && (text[last] & 0xC0) == 0x80) last--;
        if (last < 0) return text.Length;
        var size = text[last] switch
        {
            >= 0xF0 => 4,
            >= 0xE0 => 3,
            >= 0xC0 => 2,
            _ => 1,
        };
        return last + size <= text.Length ? text.Length : last;
    }
}
