using System.Collections.Generic;

namespace Querion.Core.Sql;

/// <summary>
/// Percorre os pedaços de um comando, sem espaços nem comentários. É a base dos bancos em que cada comando vai em um
/// envio, separado por ponto e vírgula.
/// </summary>
internal abstract class StatementReader(string sql, List<SqlToken> tokens)
{
    private readonly List<SqlStatement> statements = [];

    protected IReadOnlyList<SqlStatement> Statements => statements;

    protected List<SqlToken> Tokens { get; } =
        tokens.FindAll(token => token.IsDoubtful || token.Kind is not (SqlTokenKind.Whitespace or SqlTokenKind.Comment));

    protected void Add(SqlStatement statement) => statements.Add(statement);

    protected void Add(SqlStatementKind kind, string command, int index) => statements.Add(new SqlStatement(kind, command, Tokens[index].Start));

    /// <summary>
    /// Procura uma palavra reservada. Depois de AS ou de ponto, ela é só um nome, como em "SELECT 1 AS where".
    /// </summary>
    protected int FindReserved(string word, int start, int end, bool anyDepth)
    {
        var depth = 0;
        for (var i = start; i < end; i++)
        {
            if (IsSymbol(i, '(')) depth++;
            else if (IsSymbol(i, ')')) depth--;
            else if ((depth <= 0 || anyDepth) && WordAt(i) == word && WordAt(i - 1) != "AS" && !IsSymbol(i - 1, '.')) return i;
        }

        return -1;
    }

    /// <summary>O parêntese que fecha o da posição, ou -1.</summary>
    protected int FindClose(int open, int end)
    {
        var depth = 0;
        for (var i = open; i < end; i++)
        {
            if (IsSymbol(i, '(')) depth++;
            else if (IsSymbol(i, ')') && --depth == 0) return i;
        }

        return -1;
    }

    /// <summary>O nome como foi escrito, com o esquema, sem as aspas. Ou nulo.</summary>
    protected string? NameAt(int index, int end)
    {
        if (index >= end || !IsName(index)) return null;
        var name = Unquote(index);
        while (IsSymbol(index + 1, '.') && IsName(index + 2) && index + 2 < end)
        {
            index += 2;
            name += "." + Unquote(index);
        }

        return name;
    }

    /// <summary>As palavras de uma posição até outra, como "CREATE UNIQUE INDEX".</summary>
    protected string JoinWords(int first, int last)
    {
        var text = WordAt(first);
        for (var i = first + 1; i <= last; i++) text += " " + WordAt(i);
        return text;
    }

    /// <summary>A primeira palavra conhecida logo depois do comando, como TABLE em "CREATE UNLOGGED TABLE", ou -1.</summary>
    protected int FindItem(HashSet<string> items, int command)
    {
        const int maximumWords = 6;
        for (var i = command + 1; i <= command + maximumWords && WordAt(i).Length > 0; i++)
        {
            if (items.Contains(WordAt(i))) return i;
        }

        return -1;
    }

    protected bool IsName(int index) => index < Tokens.Count && Tokens[index].Kind is SqlTokenKind.Word or SqlTokenKind.QuotedName;

    protected bool IsSymbol(int index, char symbol) =>
        index >= 0 && index < Tokens.Count && Tokens[index].Kind == SqlTokenKind.Symbol && sql[Tokens[index].Start] == symbol;

    /// <summary>A palavra em maiúsculas, ou texto vazio quando não é uma palavra.</summary>
    protected string WordAt(int index) =>
        index < 0 || index >= Tokens.Count || Tokens[index].Kind != SqlTokenKind.Word ? "" : TextAt(index).ToUpperInvariant();

    protected string TextAt(int index)
    {
        const int maximum = 30;
        var token = Tokens[index];
        return token.Length <= maximum ? sql.Substring(token.Start, token.Length) : sql.Substring(token.Start, maximum) + "…";
    }

    /// <summary>O nome sem as aspas, como foi escrito.</summary>
    protected string Unquote(int index)
    {
        var token = Tokens[index];
        var text = sql.Substring(token.Start, token.Length);
        if (token.Kind != SqlTokenKind.QuotedName || text[0] != '"') return text;
        return text.Substring(1, text.Length - 2).Replace("\"\"", "\"");
    }
}
