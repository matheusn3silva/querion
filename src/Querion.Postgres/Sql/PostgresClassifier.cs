using System;
using System.Collections.Generic;
using Querion.Core.Sql;

namespace Querion.Postgres.Sql;

/// <summary>
/// Diz o que um comando do PostgreSQL faz. Evita acidentes, não ataques: na dúvida, responde
/// <see cref="SqlStatementKind.Unknown"/>.
/// </summary>
/// <remarks>
/// Aqui basta olhar o começo do comando: dois comandos só se separam com ponto e vírgula, e o servidor recusa dois
/// no mesmo envio. E um SELECT roda em transação somente leitura, então um erro daqui não chega a alterar dados.
/// </remarks>
internal sealed class PostgresClassifier
{
    private readonly string sql;
    private readonly List<SqlToken> tokens;
    private readonly List<SqlStatement> statements = [];

    private PostgresClassifier(string sql)
    {
        this.sql = sql;
        tokens = PostgresLexer.Tokenize(sql)
            .FindAll(token => token.IsDoubtful || token.Kind is not (SqlTokenKind.Whitespace or SqlTokenKind.Comment));
    }

    /// <param name="sql">Um comando só, sem o ponto e vírgula do fim.</param>
    public static IReadOnlyList<SqlStatement> Classify(string sql)
    {
        var classifier = new PostgresClassifier(sql);
        if (classifier.tokens.Count > 0) classifier.ReadCommand(0, classifier.tokens.Count, isNested: false);
        return classifier.statements;
    }

    /// <summary>Lê o comando que ocupa os pedaços de <paramref name="first"/> até antes de <paramref name="end"/>.</summary>
    /// <param name="isNested">Está dentro da lista de um WITH.</param>
    private void ReadCommand(int first, int end, bool isNested)
    {
        var doubtful = tokens.FindIndex(first, end - first, token => token.IsDoubtful);
        var command = WordAt(first) == "WITH" ? ReadWithList(first, end) : first;
        while (command >= 0 && IsSymbol(command, '(')) command++;
        if (doubtful >= 0 || command < 0 || command >= end)
        {
            Add(SqlStatementKind.Unknown, TextAt(doubtful >= 0 ? doubtful : first), doubtful >= 0 ? doubtful : first);
            return;
        }

        var word = WordAt(command);
        switch (word)
        {
            case "SELECT" or "VALUES" or "TABLE":
                ReadSelect(command, end, isNested);
                break;
            case "INSERT" or "UPDATE" or "DELETE" or "MERGE":
                ReadChange(word, command, end, isNested);
                break;

            // Mesmo com ANALYZE, que executa o comando, quem impede a alteração é a transação somente leitura.
            case "EXPLAIN" or "SHOW":
                Add(SqlStatementKind.Select, word, command);
                break;
            case "CALL" or "DO" or "EXECUTE":
                Add(SqlStatementKind.Execute, word, command);
                break;
            case "BEGIN" or "START" or "COMMIT" or "END" or "ROLLBACK" or "ABORT" or "SAVEPOINT" or "RELEASE":
            case "PREPARE" when WordAt(command + 1) == "TRANSACTION":
                Add(SqlStatementKind.Transaction, word == "START" || word == "PREPARE" ? word + " TRANSACTION" : word, command);
                break;
            case "SET":
                ReadSet(command);
                break;
            case "ALTER" or "CREATE" or "DROP" or "TRUNCATE" or "REFRESH" or "REINDEX":
                var item = WordAt(command + 1);
                Add(SqlStatementKind.Structure, item.Length > 0 ? $"{word} {item}" : word, command);
                break;
            case "ANALYSE" or "ANALYZE" or "CHECKPOINT" or "CLUSTER" or "COMMENT" or "COPY" or "GRANT" or "IMPORT" or "LOAD"
                or "REASSIGN" or "REVOKE" or "SECURITY" or "VACUUM":
                Add(SqlStatementKind.Structure, word, command);
                break;
            default:
                Add(SqlStatementKind.Unknown, TextAt(command), command);
                break;
        }
    }

    private void ReadSelect(int command, int end, bool isNested)
    {
        // INTO é reservada: solta em um SELECT, só pode criar uma tabela.
        var into = FindReserved("INTO", command, end, anyDepth: true);
        if (into >= 0) Add(SqlStatementKind.Structure, "SELECT INTO", into);
        else if (!isNested) Add(SqlStatementKind.Select, WordAt(command), command);
    }

    private void ReadChange(string word, int command, int end, bool isNested)
    {
        var name = command + 1;
        if (WordAt(name) is "INTO" or "FROM") name++;
        if (WordAt(name) == "ONLY")
        {
            name++;
            if (IsSymbol(name, '(')) name++;
        }

        var missingWhere = word is "UPDATE" or "DELETE" && FindReserved("WHERE", command, end, anyDepth: false) < 0;
        statements.Add(new SqlStatement(
            SqlStatementKind.DataChange, word, tokens[command].Start, missingWhere, NameAt(name, end), hidesRows: isNested));
    }

    /// <summary>
    /// Percorre "WITH a AS (...), b AS (...)". Cada item pode ser um DELETE ou outra alteração.
    /// </summary>
    /// <returns>Posição do comando principal, ou -1 se a forma for desconhecida.</returns>
    private int ReadWithList(int first, int end)
    {
        var i = WordAt(first + 1) == "RECURSIVE" ? first + 2 : first + 1;
        while (IsName(i))
        {
            i++;
            if (IsSymbol(i, '(')) i = FindClose(i, end) + 1;
            if (i == 0 || WordAt(i) != "AS") return -1;
            i++;
            if (WordAt(i) == "NOT") i++;
            if (WordAt(i) == "MATERIALIZED") i++;
            var close = IsSymbol(i, '(') ? FindClose(i, end) : -1;
            if (close <= i + 1) return -1;

            ReadCommand(i + 1, close, isNested: true);
            i = close + 1;
            if (!IsSymbol(i, ',')) return i < end ? i : -1;
            i++;
        }

        return -1;
    }

    private void ReadSet(int command)
    {
        var name = WordAt(command + 1) is "SESSION" or "LOCAL" ? command + 2 : command + 1;
        var isLocal = WordAt(command + 1) == "LOCAL";
        switch (WordAt(name))
        {
            case "TRANSACTION" or "CHARACTERISTICS":
                Add(SqlStatementKind.Transaction, "SET TRANSACTION", command);
                break;
            case "SEARCH_PATH" or "SCHEMA" when !isLocal:
                Add(SqlStatementKind.Setup, "SET search_path", command);
                break;
            default:
                Add(SqlStatementKind.Unknown, "SET", command);
                break;
        }
    }

    private void Add(SqlStatementKind kind, string command, int index) => statements.Add(new SqlStatement(kind, command, tokens[index].Start));

    /// <summary>
    /// Procura uma palavra reservada. Depois de AS ou de ponto, ela é só um nome, como em "SELECT 1 AS where".
    /// </summary>
    private int FindReserved(string word, int start, int end, bool anyDepth)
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
    private int FindClose(int open, int end)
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
    private string? NameAt(int index, int end)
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

    private string Unquote(int index)
    {
        var token = tokens[index];
        var text = sql.Substring(token.Start, token.Length);
        if (token.Kind != SqlTokenKind.QuotedName || text[0] != '"') return text;
        return text.Substring(1, text.Length - 2).Replace("\"\"", "\"");
    }

    private bool IsName(int index) => index < tokens.Count && tokens[index].Kind is SqlTokenKind.Word or SqlTokenKind.QuotedName;

    private bool IsSymbol(int index, char symbol) =>
        index >= 0 && index < tokens.Count && tokens[index].Kind == SqlTokenKind.Symbol && sql[tokens[index].Start] == symbol;

    /// <summary>A palavra em maiúsculas, ou texto vazio quando não é uma palavra.</summary>
    private string WordAt(int index) =>
        index < 0 || index >= tokens.Count || tokens[index].Kind != SqlTokenKind.Word ? "" : TextAt(index).ToUpperInvariant();

    private string TextAt(int index)
    {
        const int maximum = 30;
        var token = tokens[index];
        return token.Length <= maximum ? sql.Substring(token.Start, token.Length) : sql.Substring(token.Start, maximum) + "…";
    }
}
