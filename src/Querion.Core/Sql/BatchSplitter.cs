using System;
using System.Collections.Generic;
using System.Globalization;

namespace Querion.Core.Sql;

/// <summary>Um lote do script, que vai ao servidor em um único envio.</summary>
internal sealed class SqlBatch(string text, int firstLine, int repeat)
{
    public string Text { get; } = text;

    /// <summary>Linha do script em que o lote começa, contando de 1.</summary>
    public int FirstLine { get; } = firstLine;

    /// <summary>Quantas vezes executar, como em "GO 5".</summary>
    public int Repeat { get; } = repeat;
}

/// <summary>
/// Separa o script nas linhas com GO. O servidor não conhece GO: quem separa é o programa.
/// </summary>
internal static class BatchSplitter
{
    public static List<SqlBatch> Split(string script)
    {
        var tokens = SqlLexer.Tokenize(script);
        var batches = new List<SqlBatch>();
        var batchStart = 0;
        var hasCode = false;
        var lineHasCode = false;

        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind is SqlTokenKind.Whitespace or SqlTokenKind.Comment)
            {
                if (HasLineBreak(script, token)) lineHasCode = false;
                continue;
            }

            if (!lineHasCode && IsGo(script, token) && TryReadSeparator(script, tokens, i, out var last, out var repeat))
            {
                if (hasCode) batches.Add(CreateBatch(script, batchStart, token.Start, repeat));
                batchStart = tokens[last].End;
                hasCode = false;
                i = last;
                continue;
            }

            hasCode = true;
            lineHasCode = true;
        }

        if (hasCode) batches.Add(CreateBatch(script, batchStart, script.Length, 1));
        return batches;
    }

    /// <summary>Linha de uma posição do texto, contando de 1.</summary>
    public static int LineAt(string text, int position)
    {
        var line = 1;
        for (var i = 0; i < position; i++)
        {
            if (text[i] == '\n') line++;
        }

        return line;
    }

    private static SqlBatch CreateBatch(string script, int start, int end, int repeat) =>
        new(script.Substring(start, end - start), LineAt(script, start), repeat);

    private static bool IsGo(string script, SqlToken token) =>
        token.Kind == SqlTokenKind.Word
        && token.Length == 2
        && string.Compare(script, token.Start, "GO", 0, 2, StringComparison.OrdinalIgnoreCase) == 0;

    /// <summary>Depois do GO, a linha só pode ter a quantidade de repetições e comentário.</summary>
    private static bool TryReadSeparator(string script, List<SqlToken> tokens, int go, out int last, out int repeat)
    {
        last = go;
        repeat = 1;
        var hasRepeat = false;
        for (var i = go + 1; i < tokens.Count; i++)
        {
            var token = tokens[i];
            switch (token.Kind)
            {
                case SqlTokenKind.Whitespace when HasLineBreak(script, token):
                    return true;
                case SqlTokenKind.Whitespace:
                case SqlTokenKind.Comment when !token.IsDoubtful:
                    break;
                case SqlTokenKind.Number when !hasRepeat:
                    var number = script.Substring(token.Start, token.Length);
                    if (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out repeat) || repeat == 0)
                    {
                        return false;
                    }

                    hasRepeat = true;
                    break;
                default:
                    return false;
            }

            last = i;
        }

        return true;
    }

    private static bool HasLineBreak(string script, SqlToken token) =>
        script.IndexOf('\n', token.Start, token.Length) >= 0;
}
