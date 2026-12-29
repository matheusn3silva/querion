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
internal sealed class PostgresClassifier : StatementReader
{
    /// <summary>O que um CREATE, ALTER ou DROP atinge.</summary>
    private static readonly HashSet<string> Items = new(
        ("AGGREGATE CAST COLLATION CONFIGURATION CONVERSION DATABASE DICTIONARY DOMAIN EXTENSION FUNCTION GROUP INDEX LANGUAGE METHOD " +
         "OPERATOR OWNED PARSER POLICY PRIVILEGES PROCEDURE PUBLICATION ROLE ROUTINE RULE SCHEMA SEQUENCE SERVER STATISTICS SUBSCRIPTION " +
         "SYSTEM TABLE TABLESPACE TEMPLATE TRANSFORM TRIGGER TYPE USER VIEW WRAPPER").Split(' '));

    private PostgresClassifier(string sql)
        : base(sql, PostgresLexer.Tokenize(sql))
    {
    }

    /// <param name="sql">Um comando só, sem o ponto e vírgula do fim.</param>
    public static IReadOnlyList<SqlStatement> Classify(string sql)
    {
        var classifier = new PostgresClassifier(sql);
        if (classifier.Tokens.Count > 0) classifier.ReadCommand(0, classifier.Tokens.Count, isNested: false);
        return classifier.Statements;
    }

    /// <summary>Lê o comando que ocupa os pedaços de <paramref name="first"/> até antes de <paramref name="end"/>.</summary>
    /// <param name="isNested">Está dentro da lista de um WITH.</param>
    private void ReadCommand(int first, int end, bool isNested)
    {
        var doubtful = Tokens.FindIndex(first, end - first, token => token.IsDoubtful);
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
            case "ALTER" or "ANALYSE" or "ANALYZE" or "CHECKPOINT" or "CLUSTER" or "COMMENT" or "CREATE" or "DROP" or "GRANT" or "IMPORT"
                or "REASSIGN" or "REFRESH" or "REINDEX" or "REVOKE" or "SECURITY" or "TRUNCATE" or "VACUUM":
                ReadStructure(word, command, end);
                break;
            case "COPY" or "LOAD":
                Add(SqlStatementKind.Forbidden, word, command);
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
        if (into >= 0)
        {
            var name = into + 1;
            var isTemporary = WordAt(name) is "TEMP" or "TEMPORARY";
            while (WordAt(name) is "TEMP" or "TEMPORARY" or "UNLOGGED" or "TABLE") name++;
            Add(new SqlStatement(SqlStatementKind.Structure, "SELECT INTO", Tokens[into].Start, name: NameAt(name, end)) { IsTemporary = isTemporary });
        }
        else if (!isNested)
        {
            Add(SqlStatementKind.Select, WordAt(command), command);
        }
    }

    /// <summary>
    /// Quase toda mudança de estrutura espera a confirmação dentro da transação. As exceções são as que o servidor só aceita
    /// fora dela. Se faltar alguma aqui, ele recusa sem fazer nada, e o programa oferece executar sem transação.
    /// </summary>
    private void ReadStructure(string word, int command, int end)
    {
        var item = word is "ALTER" or "CREATE" or "DROP" or "REFRESH" ? FindItem(Items, command)
            : word is "TRUNCATE" or "REINDEX" && WordAt(command + 1) is "TABLE" or "INDEX" or "SCHEMA" or "DATABASE" or "SYSTEM" ? command + 1
            : -1;
        var kind = WordAt(item);
        var name = (item < 0 ? command : item) + 1;
        while (WordAt(name) is "CONCURRENTLY" or "IF" or "NOT" or "EXISTS" or "ONLY" or "VERBOSE" or "FULL" or "FREEZE") name++;
        var hasName = word is not ("CHECKPOINT" or "COMMENT" or "GRANT" or "IMPORT" or "REASSIGN" or "REVOKE" or "SECURITY")
            && kind is not ("CAST" or "OWNED" or "PRIVILEGES" or "SYSTEM") && (item >= 0 || word is not ("ALTER" or "CREATE" or "DROP"))
            && WordAt(name) != "ON";

        var isWhole = kind is "DATABASE" or "SYSTEM" or "TABLESPACE";
        var isPermanent = word is "CHECKPOINT" or "VACUUM"
            || (word == "ALTER" && kind == "SYSTEM")
            || (word == "ALTER" && kind == "DATABASE" && FindReserved("TABLESPACE", item, end, anyDepth: false) >= 0)
            || (word is "CREATE" or "DROP" or "REINDEX" && isWhole)
            || (word != "REFRESH" && FindReserved("CONCURRENTLY", command, end, anyDepth: word == "REINDEX") >= 0);
        Add(new SqlStatement(
            isPermanent ? SqlStatementKind.Permanent : SqlStatementKind.Structure,
            item < 0 ? word : JoinWords(command, item),
            Tokens[command].Start,
            name: hasName ? ListNames(name, end) : null)
        {
            Destroys = Destroys(word, kind, command, end),
            IsServerWide = word != "REINDEX" && (isWhole || kind is "GROUP" or "ROLE" or "USER"),
            IsTemporary = word == "CREATE" && item > 0 && IsTemporary(command, item),
        });
    }

    private bool IsTemporary(int command, int item)
    {
        for (var i = command + 1; i < item; i++)
        {
            if (WordAt(i) is "TEMP" or "TEMPORARY") return true;
        }

        return false;
    }

    /// <summary>Apaga dados: tabelas, esquemas, bancos, linhas ou colunas. Com CASCADE, leva junto o que depende do item.</summary>
    private bool Destroys(string word, string kind, int command, int end)
    {
        if (word == "TRUNCATE") return true;
        if (word == "DROP") return kind is "DATABASE" or "OWNED" or "SCHEMA" or "TABLE" || FindReserved("CASCADE", command, end, anyDepth: false) >= 0;
        if (word != "ALTER" || kind != "TABLE") return false;

        // "ALTER TABLE t DROP c" apaga a coluna, mesmo sem a palavra COLUMN. "ALTER COLUMN c DROP DEFAULT" não.
        for (var i = FindReserved("DROP", command, end, anyDepth: false); i >= 0; i = FindReserved("DROP", i + 1, end, anyDepth: false))
        {
            if (WordAt(i - 2) is not ("ALTER" or "COLUMN") && WordAt(i + 1) != "CONSTRAINT") return true;
        }

        return false;
    }

    /// <summary>Os nomes em "DROP TABLE a, b".</summary>
    private string? ListNames(int index, int end)
    {
        var names = NameAt(index, end);
        while (names is not null)
        {
            while (IsSymbol(index + 1, '.') && IsName(index + 2)) index += 2;
            if (!IsSymbol(index + 1, ',') || NameAt(index + 2, end) is not { } next) break;
            names += ", " + next;
            index += 2;
        }

        return names;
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
        Add(new SqlStatement(
            SqlStatementKind.DataChange, word, Tokens[command].Start, missingWhere, NameAt(name, end), hidesRows: isNested));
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
}
