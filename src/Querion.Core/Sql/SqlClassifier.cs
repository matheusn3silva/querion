using System;
using System.Collections.Generic;

namespace Querion.Core.Sql;

internal enum SqlStatementKind
{
    /// <summary>Só lê dados.</summary>
    Select,

    /// <summary>INSERT, UPDATE, DELETE ou MERGE.</summary>
    DataChange,

    /// <summary>Procedure ou comando enviado a outro servidor. O efeito não dá para prever.</summary>
    Execute,

    /// <summary>Muda a estrutura, as permissões ou o servidor.</summary>
    Structure,

    /// <summary>Não reconhecido. Trate como perigoso.</summary>
    Unknown,
}

internal sealed class SqlStatement(SqlStatementKind kind, string command, int position, bool missingWhere = false)
{
    public SqlStatementKind Kind { get; } = kind;

    /// <summary>Comando que definiu o tipo, para mostrar ao usuário.</summary>
    public string Command { get; } = command;

    /// <summary>Posição desse comando no texto do lote.</summary>
    public int Position { get; } = position;

    /// <summary>UPDATE ou DELETE que pode atingir a tabela inteira.</summary>
    public bool MissingWhere { get; } = missingWhere;
}

/// <summary>
/// Diz o que cada comando de um lote faz. Evita acidentes, não ataques: na dúvida, responde
/// <see cref="SqlStatementKind.Unknown"/>.
/// </summary>
/// <remarks>
/// Funciona porque as palavras abaixo são reservadas: sem colchetes, o SQL Server não as aceita
/// como nome de tabela ou coluna. Se aparecem soltas no script, são comando.
/// </remarks>
internal sealed class SqlClassifier
{
    private static readonly HashSet<string> ChangeCommands = Words("INSERT UPDATE DELETE MERGE");

    private static readonly HashSet<string> RemoteCommands = Words("OPENQUERY OPENROWSET OPENDATASOURCE");

    private static readonly HashSet<string> StructureCommands = Words(
        "ALTER BACKUP CREATE DBCC DENY DISABLE DROP ENABLE GRANT KILL RECONFIGURE RESTORE REVOKE SHUTDOWN TRUNCATE");

    /// <summary>Palavras que iniciam um comando mesmo sem ponto e vírgula antes.</summary>
    private static readonly HashSet<string> CommandStarts = Words(
        "ALTER BACKUP BEGIN BREAK BULK CHECKPOINT CLOSE COMMIT CONTINUE CREATE DBCC DEALLOCATE DECLARE DELETE DENY " +
        "DROP DUMP EXEC EXECUTE FETCH GOTO GRANT IF INSERT KILL LOAD MERGE OPEN PRINT RAISERROR READTEXT RECONFIGURE " +
        "RESTORE RETURN REVERT REVOKE ROLLBACK SAVE SELECT SET SETUSER SHUTDOWN TRUNCATE UPDATE UPDATETEXT USE " +
        "WAITFOR WHILE WRITETEXT");

    /// <summary>Outras palavras reservadas que não fazem parte de um SELECT.</summary>
    private static readonly HashSet<string> OutsideSelect = Words(
        "ADD AUTHORIZATION CASCADE CHECK CLUSTERED COLUMN COMPUTE CONSTRAINT CURSOR DATABASE DEFAULT DISK DISTRIBUTED " +
        "ERRLVL EXIT FILE FILLFACTOR FOREIGN FUNCTION IDENTITY_INSERT LINENO NOCHECK NONCLUSTERED OFFSETS PRIMARY PROC " +
        "PROCEDURE REFERENCES REPLICATION RESTRICT RULE SCHEMA SECURITYAUDIT STATISTICS TABLE TRAN TRANSACTION TRIGGER " +
        "UNIQUE VIEW");

    private readonly string sql;
    private readonly List<SqlToken> tokens;
    private readonly List<SqlStatement> statements = [];

    private SqlClassifier(string sql)
    {
        this.sql = sql;
        var all = SqlLexer.Tokenize(sql);
        tokens = all.FindAll(token => token.IsDoubtful || token.Kind is not (SqlTokenKind.Whitespace or SqlTokenKind.Comment));
    }

    public static IReadOnlyList<SqlStatement> Classify(string sql)
    {
        var classifier = new SqlClassifier(sql);
        var next = 0;
        while (next < classifier.tokens.Count)
        {
            next = classifier.IsSymbol(next, ';') ? next + 1 : classifier.ReadStatement(next);
        }

        return classifier.statements;
    }

    /// <summary>Lê um comando e devolve a posição do seguinte.</summary>
    private int ReadStatement(int first)
    {
        var commandIndex = FindCommand(first);
        var command = WordAt(commandIndex);
        var kind = KindOf(command);
        var shown = command.Length > 0 ? command : TextAt(commandIndex);
        var shownAt = commandIndex;
        var depth = 0;
        var hasWhere = false;
        var hasNestedChange = false;
        var remote = -1;
        var insertHasSource = false;
        var updateHasSet = false;

        void MarkUnknown(int index)
        {
            if (kind == SqlStatementKind.Unknown) return;
            kind = SqlStatementKind.Unknown;
            shown = TextAt(index);
            shownAt = index;
        }

        var i = first;
        for (; i < tokens.Count; i++)
        {
            if (tokens[i].IsDoubtful || IsSymbol(i, '{')) MarkUnknown(i);

            if (IsSymbol(i, '('))
            {
                depth++;
                continue;
            }

            if (IsSymbol(i, ')'))
            {
                if (depth == 0) MarkUnknown(i);
                else depth--;
                continue;
            }

            if (depth == 0 && IsSymbol(i, ';'))
            {
                i++;
                break;
            }

            var word = WordAt(i);
            if (word.Length == 0 || i == commandIndex) continue;

            if (RemoteCommands.Contains(word))
            {
                remote = i;
                continue;
            }

            if (word == "WHERE" && depth == 0) hasWhere = true;

            if (word == "NEXT" && WordAt(i + 1) == "VALUE" && WordAt(i + 2) == "FOR") MarkUnknown(i);

            if (IsJoinHint(i, word) || IsPaging(i, word) || IsQueryHint(i, word, depth)) continue;

            // Antes do comando só existe a lista do WITH, que só pode ter SELECT.
            var insideSelect = kind == SqlStatementKind.Select || i < commandIndex;

            if (word == "SELECT")
            {
                if (depth > 0 || IsSetOperation(i)) continue;
                if (command == "INSERT" && !insertHasSource)
                {
                    insertHasSource = true;
                    continue;
                }
            }

            if (command == "MERGE" && depth == 0)
            {
                if (ChangeCommands.Contains(word) && WordAt(i - 1) == "THEN") continue;
                if (word == "SET" && WordAt(i - 1) == "UPDATE") continue;
            }

            if (command == "UPDATE" && depth == 0)
            {
                if (word == "SET" && !updateHasSet)
                {
                    updateHasSet = true;
                    continue;
                }

                if (word == "STATISTICS" && i == commandIndex + 1) MarkUnknown(commandIndex);
            }

            if (command == "SELECT" && word == "INTO" && depth == 0 && kind == SqlStatementKind.Select)
            {
                kind = SqlStatementKind.Structure;
                shown = "SELECT INTO";
                shownAt = i;
                continue;
            }

            if (CommandStarts.Contains(word))
            {
                if (depth == 0 && i > commandIndex) break;
                if (insideSelect) MarkUnknown(i);
                else if (ChangeCommands.Contains(word)) hasNestedChange = true;
            }
            else if (insideSelect && (OutsideSelect.Contains(word) || word == "INTO"))
            {
                MarkUnknown(i);
            }
        }

        if (depth > 0) MarkUnknown(commandIndex);

        var missingWhere = kind == SqlStatementKind.DataChange
            && (hasNestedChange || (command is "UPDATE" or "DELETE" && !hasWhere));
        statements.Add(new SqlStatement(kind, shown, tokens[shownAt].Start, missingWhere));

        if (remote >= 0)
        {
            statements.Add(new SqlStatement(SqlStatementKind.Execute, WordAt(remote), tokens[remote].Start));
        }

        return i;
    }

    /// <summary>
    /// Acha a palavra que define o comando: depois dos parênteses em "(SELECT ...)" e depois da
    /// lista em "WITH x AS (...) DELETE ...".
    /// </summary>
    private int FindCommand(int first)
    {
        var start = first;
        while (IsSymbol(start, '(')) start++;
        if (start > first) return WordAt(start) == "SELECT" ? start : first;
        if (WordAt(first) != "WITH") return first;

        var depth = 0;
        for (var i = first + 1; i < tokens.Count; i++)
        {
            if (IsSymbol(i, '(')) depth++;
            else if (IsSymbol(i, ')')) depth--;
            else if (depth == 0 && IsSymbol(i, ';')) break;
            else if (depth == 0 && CommandStarts.Contains(WordAt(i))) return i;
        }

        return first;
    }

    private static SqlStatementKind KindOf(string command) => command switch
    {
        "SELECT" => SqlStatementKind.Select,
        "EXEC" or "EXECUTE" => SqlStatementKind.Execute,
        _ when ChangeCommands.Contains(command) => SqlStatementKind.DataChange,
        _ when StructureCommands.Contains(command) => SqlStatementKind.Structure,
        _ => SqlStatementKind.Unknown,
    };

    /// <summary>INNER MERGE JOIN e OPTION (MERGE JOIN) escolhem o algoritmo, não alteram dados.</summary>
    private bool IsJoinHint(int index, string word) => word == "MERGE" && WordAt(index + 1) is "JOIN" or "UNION";

    /// <summary>OFFSET 10 ROWS FETCH NEXT 10 ROWS ONLY.</summary>
    private bool IsPaging(int index, string word) => word == "FETCH" && WordAt(index - 1) is "ROW" or "ROWS";

    /// <summary>OPTION (USE HINT (...)).</summary>
    private bool IsQueryHint(int index, string word, int depth) =>
        word == "USE" && depth > 0 && WordAt(index + 1) is "HINT" or "PLAN";

    private bool IsSetOperation(int index)
    {
        var previous = WordAt(index - 1);
        if (previous == "ALL") previous = WordAt(index - 2);
        return previous is "UNION" or "EXCEPT" or "INTERSECT";
    }

    private bool IsSymbol(int index, char symbol) =>
        index < tokens.Count && tokens[index].Kind == SqlTokenKind.Symbol && sql[tokens[index].Start] == symbol;

    /// <summary>A palavra em maiúsculas, ou texto vazio quando não é uma palavra.</summary>
    private string WordAt(int index)
    {
        if (index < 0 || index >= tokens.Count || tokens[index].Kind != SqlTokenKind.Word) return "";

        // O servidor aceita SELECT@@VERSION, então vale o que vem antes desses símbolos.
        var word = TextAt(index);
        var end = word.IndexOfAny(['@', '#', '$'], 1);
        return (end < 0 ? word : word.Substring(0, end)).ToUpperInvariant();
    }

    private string TextAt(int index)
    {
        const int maximum = 30;
        var token = tokens[index];
        return token.Length <= maximum
            ? sql.Substring(token.Start, token.Length)
            : sql.Substring(token.Start, maximum) + "…";
    }

    private static HashSet<string> Words(string words) => new(words.Split(' '), StringComparer.Ordinal);
}
