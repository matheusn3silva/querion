using System;
using System.Globalization;
using System.Text;
using Querion.Core.Drivers;

namespace Querion.Oracle.Protocol;

/// <summary>Tipos de coluna, pelos números do protocolo.</summary>
internal static class OraType
{
    public const int Varchar = 1;
    public const int Number = 2;
    public const int Integer = 3;
    public const int Long = 8;
    public const int RowId = 11;
    public const int Date = 12;
    public const int Raw = 23;
    public const int LongRaw = 24;
    public const int LongVarchar = 94;
    public const int Char = 96;
    public const int BinaryFloat = 100;
    public const int BinaryDouble = 101;
    public const int Cursor = 102;
    public const int Object = 109;
    public const int Clob = 112;
    public const int Blob = 113;
    public const int BinaryFile = 114;
    public const int Json = 119;
    public const int Vector = 127;
    public const int Timestamp = 180;
    public const int TimestampZone = 181;
    public const int IntervalYears = 182;
    public const int IntervalDays = 183;
    public const int UniversalRowId = 208;
    public const int TimestampLocal = 231;
    public const int Boolean = 252;
}

/// <summary>Transforma os bytes do servidor em valores.</summary>
internal static class OraValues
{
    private const string RowIdLetters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    private const long IntervalMiddle = 0x80000000;

    /// <summary>
    /// Nome do tipo, para os que a tela trata de forma especial. Uma coluna DATE também guarda a hora, então não pode ser
    /// mostrada como uma data só.
    /// </summary>
    public static string NameOf(int type) => type switch
    {
        OraType.Number or OraType.Integer => "numeric",
        OraType.BinaryFloat => "real",
        OraType.BinaryDouble => "double precision",
        _ => "",
    };

    /// <summary>
    /// Número com todos os dígitos, em texto: um NUMBER tem até 40, mais do que cabe nos números do .NET. O primeiro
    /// byte é o expoente, e cada um dos outros vale de 0 a 99.
    /// </summary>
    public static string ReadNumber(byte[] value)
    {
        if (value.Length == 0) return "";
        var isPositive = (value[0] & 0x80) != 0;
        if (value.Length == 1) return isPositive ? "0" : "-1E126";

        var exponent = (sbyte)((isPositive ? value[0] : (byte)~value[0]) - 193);
        var length = !isPositive && value[value.Length - 1] == 102 ? value.Length - 1 : value.Length;
        var digits = new StringBuilder(length * 2);
        for (var i = 1; i < length; i++)
        {
            var pair = isPositive ? value[i] - 1 : 101 - value[i];
            digits.Append((char)('0' + (pair / 10))).Append((char)('0' + (pair % 10)));
        }

        // A vírgula fica depois de tantos dígitos. Pode ser antes do primeiro ou depois do último.
        var point = (exponent * 2) + 2;
        if (point <= 0) digits.Insert(0, "0", 1 - point);
        else if (point > digits.Length) digits.Append('0', point - digits.Length);
        point = Math.Max(point, 1);
        var whole = digits.ToString(0, point).TrimStart('0');
        var fraction = digits.ToString(point, digits.Length - point).TrimEnd('0');
        return (isPositive ? "" : "-") + (whole.Length > 0 ? whole : "0") + (fraction.Length > 0 ? "." + fraction : "");
    }

    /// <summary>
    /// Data e hora. O Oracle vai do ano 4712 antes de Cristo ao 9999 e guarda bilionésimos de segundo. O que não cabe na data
    /// do .NET vira texto.
    /// </summary>
    public static object ReadDate(byte[] value)
    {
        if (value.Length < 7) throw OraConnectionException.NotOracle();
        var year = ((value[0] - 100) * 100) + value[1] - 100;
        var hasZone = value.Length >= 13 && value[11] != 0;
        var nanoseconds = value.Length >= 11 ? ToInt32(value, 7) : 0;
        int month = value[2], day = value[3], hour = value[4] - 1, minute = value[5] - 1, second = value[6] - 1;
        if (year is > 1 and < 9999 && nanoseconds % 100 == 0)
        {
            var moment = new DateTime(year, month, day, hour, minute, second).AddTicks(nanoseconds / 100);
            if (!hasZone) return moment;

            // O servidor manda a hora em UTC, com o fuso ao lado. Um fuso com nome, como America/Sao_Paulo, vem com o número
            // dele em uma tabela do servidor, então a hora fica em UTC.
            var hasName = (value[11] & 0x80) != 0;
            var offset = hasName ? TimeSpan.Zero : new TimeSpan(value[11] - 20, value[12] - 60, 0);
            return new DateTimeOffset(moment, TimeSpan.Zero).ToOffset(offset);
        }

        var text = string.Format(
            CultureInfo.InvariantCulture, "{0}{1:0000}-{2:00}-{3:00} {4:00}:{5:00}:{6:00}", year < 0 ? "-" : "", Math.Abs(year), month, day, hour, minute, second);
        if (nanoseconds > 0) text += "." + nanoseconds.ToString("000000000", CultureInfo.InvariantCulture).TrimEnd('0');
        return hasZone ? text + " UTC" : text;
    }

    /// <summary>Anos e meses, como "+02-06".</summary>
    public static string ReadIntervalYears(byte[] value)
    {
        if (value.Length < 5) throw OraConnectionException.NotOracle();
        var years = ToInt32(value, 0) - IntervalMiddle;
        var months = value[4] - 60;
        return string.Format(CultureInfo.InvariantCulture, "{0}{1:00}-{2:00}", years < 0 || months < 0 ? "-" : "+", Math.Abs(years), Math.Abs(months));
    }

    /// <summary>Dias, horas, minutos e segundos, como "+01 02:03:04.5".</summary>
    public static string ReadIntervalDays(byte[] value)
    {
        if (value.Length < 11) throw OraConnectionException.NotOracle();
        var days = ToInt32(value, 0) - IntervalMiddle;
        int hours = value[4] - 60, minutes = value[5] - 60, seconds = value[6] - 60;
        var nanoseconds = ToInt32(value, 7) - IntervalMiddle;
        var isNegative = days < 0 || hours < 0 || minutes < 0 || seconds < 0 || nanoseconds < 0;
        var text = string.Format(
            CultureInfo.InvariantCulture, "{0}{1:00} {2:00}:{3:00}:{4:00}", isNegative ? "-" : "+", Math.Abs(days), Math.Abs(hours), Math.Abs(minutes), Math.Abs(seconds));
        return nanoseconds == 0 ? text : text + "." + Math.Abs(nanoseconds).ToString("000000000", CultureInfo.InvariantCulture).TrimEnd('0');
    }

    /// <summary>Os bytes vêm em uma ordem que permite comparar: os negativos invertidos.</summary>
    public static double ReadDouble(byte[] value)
    {
        if (value.Length != 8) throw OraConnectionException.NotOracle();
        return BitConverter.ToDouble(Restore(value), 0);
    }

    public static float ReadFloat(byte[] value)
    {
        if (value.Length != 4) throw OraConnectionException.NotOracle();
        return BitConverter.ToSingle(Restore(value), 0);
    }

    /// <summary>Endereço de uma linha, no formato de 18 letras.</summary>
    public static string FormatRowId(long segment, long file, long block, long slot)
    {
        var text = new char[18];
        Put(segment, 0, 6);
        Put(file, 6, 3);
        Put(block, 9, 6);
        Put(slot, 15, 3);
        return new string(text);

        void Put(long number, int start, int count)
        {
            for (var i = start + count - 1; i >= start; i--)
            {
                text[i] = RowIdLetters[(int)(number & 63)];
                number >>= 6;
            }
        }
    }

    /// <summary>Endereço de uma linha em uma tabela organizada por índice, ou o comum em outro formato.</summary>
    public static string ReadUniversalRowId(byte[] value) => value.Length >= 13 && value[0] == 1
        ? FormatRowId(ToInt32(value, 1), (value[5] << 8) | value[6], ToInt32(value, 7), (value[11] << 8) | value[12])
        : "*" + Convert.ToBase64String(value, 1, Math.Max(0, value.Length - 1)).TrimEnd('=');

    private static long ToInt32(byte[] value, int start) =>
        ((long)value[start] << 24) | ((long)value[start + 1] << 16) | ((long)value[start + 2] << 8) | value[start + 3];

    private static byte[] Restore(byte[] value)
    {
        var result = (byte[])value.Clone();
        if ((result[0] & 0x80) != 0) result[0] &= 0x7F;
        else for (var i = 0; i < result.Length; i++) result[i] = (byte)~result[i];
        if (BitConverter.IsLittleEndian) Array.Reverse(result);
        return result;
    }
}
