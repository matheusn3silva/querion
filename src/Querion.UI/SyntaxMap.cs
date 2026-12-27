using System.Collections.Generic;
using System.Drawing;
using System.Text;
using Querion.Core.Editing;
using Querion.Core.Sql;

namespace Querion.UI;

/// <summary>Cores do texto do editor, linha a linha.</summary>
internal sealed class SyntaxMap
{
    /// <summary>Acima disso, o texto fica sem cores para a digitação continuar imediata.</summary>
    private const int MaximumLength = 1_000_000;

    private readonly SqlDialect dialect;
    private readonly string text;
    private readonly int[] lineStarts;
    private readonly List<SqlToken> tokens;

    public SyntaxMap(TextDocument document, SqlDialect dialect)
    {
        this.dialect = dialect;
        lineStarts = new int[document.LineCount];
        var builder = new StringBuilder();
        for (var i = 0; i < lineStarts.Length; i++)
        {
            lineStarts[i] = builder.Length;
            var line = document.GetLine(i);
            builder.Append(line).Append('\n');
            if (line.Length > LongestLine) LongestLine = line.Length;
        }

        text = builder.ToString();
        tokens = text.Length <= MaximumLength ? dialect.Tokenize(text) : [];
    }

    public int LongestLine { get; }

    /// <summary>Trechos coloridos de uma linha. O que não aparece aqui usa a cor normal.</summary>
    public IEnumerable<SyntaxRun> GetRuns(int line, int length)
    {
        var start = lineStarts[line];
        var end = start + length;
        for (var i = FindToken(start); i < tokens.Count && tokens[i].Start < end; i++)
        {
            var token = tokens[i];
            if (GetColor(token) is not { } color) continue;
            var from = System.Math.Max(token.Start, start);
            var to = System.Math.Min(token.End, end);
            if (to > from) yield return new SyntaxRun(from - start, to - from, color, token.Kind == SqlTokenKind.Word);
        }
    }

    /// <summary>Primeiro pedaço que termina depois da posição.</summary>
    private int FindToken(int position)
    {
        var low = 0;
        var high = tokens.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (tokens[middle].End <= position) low = middle + 1;
            else high = middle;
        }

        return low;
    }

    private Color? GetColor(SqlToken token) => token.Kind switch
    {
        SqlTokenKind.Comment => Theme.SqlComment,
        SqlTokenKind.Text => Theme.SqlText,
        SqlTokenKind.Number => Theme.SqlNumber,
        SqlTokenKind.Word when dialect.IsKeyword(text.Substring(token.Start, token.Length)) => Theme.SqlKeyword,
        _ => null,
    };
}

internal readonly struct SyntaxRun(int column, int length, Color color, bool isBold)
{
    public int Column { get; } = column;

    public int Length { get; } = length;

    public Color Color { get; } = color;

    public bool IsBold { get; } = isBold;
}
