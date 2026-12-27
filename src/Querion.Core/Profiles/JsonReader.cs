using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Querion.Core.Profiles;

/// <summary>
/// Leitor de JSON só para o arquivo de conexões. Os que vêm no .NET Framework carregam bibliotecas
/// grandes, e isso atrasaria a abertura do programa.
/// </summary>
internal sealed class JsonReader
{
    private const int MaximumDepth = 20;

    private readonly string text;
    private int position;
    private int depth;

    private JsonReader(string text) => this.text = text;

    /// <returns>Dicionário, lista, texto, número, booleano ou nulo.</returns>
    /// <exception cref="FormatException">O texto não é um JSON válido.</exception>
    public static object? Parse(string text)
    {
        var reader = new JsonReader(text);
        var value = reader.ReadValue();
        reader.SkipWhitespace();
        if (reader.position != text.Length) throw reader.Error();
        return value;
    }

    public static void WriteString(StringBuilder output, string? value)
    {
        if (value is null)
        {
            output.Append("null");
            return;
        }

        output.Append('"');
        foreach (var character in value)
        {
            if (character is '"' or '\\') output.Append('\\').Append(character);
            else if (character < ' ') output.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
            else output.Append(character);
        }

        output.Append('"');
    }

    private object? ReadValue()
    {
        SkipWhitespace();
        switch (Peek())
        {
            case '{': return ReadObject();
            case '[': return ReadArray();
            case '"': return ReadString();
            case 't': return ReadWord("true", true);
            case 'f': return ReadWord("false", false);
            case 'n': return ReadWord("null", null);
            default: return ReadNumber();
        }
    }

    private Dictionary<string, object?> ReadObject()
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        Enter();
        if (!TryLeave('}'))
        {
            do
            {
                SkipWhitespace();
                var name = ReadString();
                SkipWhitespace();
                Expect(':');
                result[name] = ReadValue();
                SkipWhitespace();
            }
            while (TryRead(','));
            Expect('}');
            depth--;
        }

        return result;
    }

    private List<object?> ReadArray()
    {
        var result = new List<object?>();
        Enter();
        if (!TryLeave(']'))
        {
            do
            {
                result.Add(ReadValue());
                SkipWhitespace();
            }
            while (TryRead(','));
            Expect(']');
            depth--;
        }

        return result;
    }

    private string ReadString()
    {
        Expect('"');
        var result = new StringBuilder();
        while (true)
        {
            var character = Read();
            if (character == '"') return result.ToString();
            if (character < ' ') throw Error();
            result.Append(character == '\\' ? ReadEscape() : character);
        }
    }

    private char ReadEscape()
    {
        var character = Read();
        switch (character)
        {
            case '"' or '\\' or '/': return character;
            case 'b': return '\b';
            case 'f': return '\f';
            case 'n': return '\n';
            case 'r': return '\r';
            case 't': return '\t';
            case 'u' when position + 4 <= text.Length
                && ushort.TryParse(text.Substring(position, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code):
                position += 4;
                return (char)code;
            default: throw Error();
        }
    }

    private double ReadNumber()
    {
        var start = position;
        while (position < text.Length && text[position] is (>= '0' and <= '9') or '-' or '+' or '.' or 'e' or 'E') position++;
        return double.TryParse(text.Substring(start, position - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw Error();
    }

    private object? ReadWord(string word, object? value)
    {
        if (string.CompareOrdinal(text, position, word, 0, word.Length) != 0) throw Error();
        position += word.Length;
        return value;
    }

    private void Enter()
    {
        position++;
        if (++depth > MaximumDepth) throw Error();
    }

    private bool TryLeave(char close)
    {
        SkipWhitespace();
        if (!TryRead(close)) return false;
        depth--;
        return true;
    }

    private void SkipWhitespace()
    {
        while (position < text.Length && text[position] is ' ' or '\t' or '\r' or '\n') position++;
    }

    private char Peek() => position < text.Length ? text[position] : throw Error();

    private char Read() => position < text.Length ? text[position++] : throw Error();

    private bool TryRead(char expected)
    {
        if (position >= text.Length || text[position] != expected) return false;
        position++;
        return true;
    }

    private void Expect(char expected)
    {
        if (!TryRead(expected)) throw Error();
    }

    private FormatException Error() => new($"JSON inválido na posição {position}.");
}
