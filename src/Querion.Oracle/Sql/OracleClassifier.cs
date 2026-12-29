using System;
using System.Collections.Generic;
using Querion.Core.Sql;

namespace Querion.Oracle.Sql;

/// <summary>
/// Diz o que um comando do Oracle faz. Evita acidentes, não ataques: na dúvida, responde
/// <see cref="SqlStatementKind.Unknown"/>.
/// </summary>
/// <remarks>
/// Basta olhar o começo do comando: o servidor recusa dois comandos no mesmo envio. E um SELECT roda em transação somente
/// leitura, então um erro daqui não chega a alterar dados.
/// </remarks>
internal sealed class OracleClassifier : StatementReader
{
    /// <summary>O que um CREATE, ALTER ou DROP atinge.</summary>
    private static readonly HashSet<string> Items = new(
        ("CLUSTER CONTEXT DATABASE DIMENSION DIRECTORY FUNCTION INDEX INDEXTYPE JAVA LIBRARY OPERATOR OUTLINE PACKAGE PROCEDURE PROFILE " +
         "RECYCLEBIN DBA_RECYCLEBIN ROLE SEQUENCE SYNONYM SYSTEM TABLE TABLESPACE TRIGGER TYPE USER VIEW").Split(' '));

    private readonly string sql;

    private OracleClassifier(string sql)
        : base(sql, OracleLexer.Tokenize(sql)) => this.sql = sql;

    /// <param name="sql">Um comando só, sem o ponto e vírgula do fim, ou um bloco de PL/SQL.</param>
    public static IReadOnlyList<SqlStatement> Classify(string sql)
    {
        var classifier = new OracleClassifier(sql);
        if (classifier.Tokens.Count > 0) classifier.ReadCommand();
        return classifier.Statements;
    }

    private void ReadCommand()
    {
        var doubtful = Tokens.FindIndex(token => token.IsDoubtful);
        if (doubtful >= 0)
        {
            Add(SqlStatementKind.Unknown, TextAt(doubtful), doubtful);
            return;
        }

        var command = 0;
        while (IsSymbol(command, '(') && command + 1 < Tokens.Count) command++;
        var word = WordAt(command);
        switch (word)
        {
            case "WITH" when WordAt(command + 1) is "FUNCTION" or "PROCEDURE":
                ReadCode("WITH FUNCTION", command);
                break;

            // Um WITH só vem antes de SELECT. As alterações levam o WITH dentro delas.
            case "SELECT" or "WITH":
                Add(SqlStatementKind.Select, word, command);
                break;
            case "INSERT" or "UPDATE" or "DELETE" or "MERGE":
                ReadChange(word, command);
                break;
            case "CALL":
                Add(SqlStatementKind.Execute, word, command);
                break;
            case "BEGIN" or "DECLARE":
                ReadCode(word, command);
                break;
            case "" when IsSymbol(command, '<') && IsSymbol(command + 1, '<'):
                ReadCode("BEGIN", command);
                break;
            case "COMMIT" or "ROLLBACK" or "SAVEPOINT":
                Add(SqlStatementKind.Transaction, word, command);
                break;
            case "SET" when WordAt(command + 1) is "TRANSACTION" or "CONSTRAINT" or "CONSTRAINTS":
                Add(SqlStatementKind.Transaction, $"SET {WordAt(command + 1)}", command);
                break;
            case "SET" when WordAt(command + 1) == "ROLE":
                Add(SqlStatementKind.Unknown, "SET ROLE", command);
                break;
            case "ALTER" when WordAt(command + 1) == "SESSION":
                ReadAlterSession(command);
                break;
            case "ADMINISTER" or "ALTER" or "ANALYZE" or "ASSOCIATE" or "AUDIT" or "COMMENT" or "CREATE" or "DISASSOCIATE" or "DROP"
                or "FLASHBACK" or "GRANT" or "NOAUDIT" or "PURGE" or "RENAME" or "REVOKE" or "TRUNCATE":
                ReadStructure(word, command);
                break;
            default:
                Add(SqlStatementKind.Unknown, TextAt(command), command);
                break;
        }
    }

    /// <summary>
    /// Código PL/SQL escrito no script. Se ele tiver um COMMIT, um ROLLBACK ou um comando de estrutura, já dá para saber que
    /// tentaria encerrar a transação do programa. Dentro de uma procedure, quem impede é o servidor. Em um bloco solto, ele
    /// não impede.
    /// </summary>
    private void ReadCode(string name, int first)
    {
        Add(SqlStatementKind.Execute, name, first);
        for (var i = first; i < Tokens.Count; i++)
        {
            if (WordAt(i) == "IMMEDIATE" && WordAt(i - 1) == "EXECUTE") ReadDynamic(i + 1);
            if (WordAt(i) == "EXEC_DDL_STATEMENT") Add(SqlStatementKind.Forbidden, WordAt(i), i);
            if (WordAt(i) is not ("COMMIT" or "ROLLBACK") || (IsSymbol(i - 1, '.') && WordAt(i - 2) != "DBMS_TRANSACTION")) continue;
            if (IsSymbol(i + 1, ';') || WordAt(i + 1) is "WORK" or "COMMENT" or "WRITE" or "FORCE") Add(SqlStatementKind.Transaction, WordAt(i), i);
        }
    }

    /// <summary>O comando em texto de um EXECUTE IMMEDIATE. Se ele vier de uma variável, só resta o aviso.</summary>
    private void ReadDynamic(int index)
    {
        while (IsSymbol(index, '(')) index++;
        if (index >= Tokens.Count || Tokens[index].Kind != SqlTokenKind.Text) return;
        foreach (var statement in Classify(OracleLexer.ReadText(sql, Tokens[index])))
        {
            if (statement.Kind == SqlStatementKind.Transaction) Add(SqlStatementKind.Transaction, statement.Command, index);
            else if (statement.Kind is SqlStatementKind.Permanent or SqlStatementKind.Forbidden) Add(SqlStatementKind.Forbidden, statement.Command, index);
        }
    }

    /// <summary>No Oracle, toda mudança de estrutura vale na hora, e não há como desfazer.</summary>
    private void ReadStructure(string word, int command)
    {
        var item = word is "ALTER" or "CREATE" or "DROP" or "FLASHBACK" or "PURGE" or "TRUNCATE" ? FindItem(Items, command) : -1;
        if (WordAt(item) == "DATABASE" && WordAt(item + 1) == "LINK") item++;
        if (WordAt(item) == "VIEW" && WordAt(item + 1) == "LOG") item++;
        if (WordAt(item) is "PACKAGE" or "TYPE" && WordAt(item + 1) == "BODY") item++;
        var kind = WordAt(item) == "BODY" ? JoinWords(item - 1, item) : WordAt(item);

        var name = (item < 0 ? command : item) + 1;
        if (WordAt(name) == "IF") name += WordAt(name + 1) == "NOT" ? 3 : 2;
        var hasName = item > 0
            ? kind is not ("DBA_RECYCLEBIN" or "JAVA" or "LOG" or "RECYCLEBIN" or "SYSTEM")
            : word is "RENAME" or "ANALYZE";
        var isNamed = hasName && IsName(name);
        var hasSchema = isNamed && IsSymbol(name + 1, '.') && IsName(name + 2);
        var isWhole = kind is "DATABASE" or "DIRECTORY" or "PROFILE" or "ROLE" or "SYSTEM" or "TABLESPACE" or "USER";
        Add(new SqlStatement(
            SqlStatementKind.Permanent,
            item < 0 ? word : JoinWords(command, item),
            Tokens[command].Start,
            name: isNamed ? NameAt(name, Tokens.Count) : null,
            database: hasSchema ? SchemaAt(name) : null)
        {
            Destroys = Destroys(word, kind, command),
            IsServerWide = isWhole,
            Code = isNamed ? FindCode(word, kind, name, hasSchema) : null,
        });
    }

    /// <summary>Apaga dados, ou troca os de agora pelos de antes, como o FLASHBACK.</summary>
    private bool Destroys(string word, string kind, int command)
    {
        switch (word)
        {
            case "PURGE" or "TRUNCATE":
                return true;
            case "FLASHBACK":
                return FindReserved("BEFORE", command, Tokens.Count, anyDepth: false) < 0;
            case "DROP":
                return kind is "CLUSTER" or "DATABASE" or "TABLE" or "TABLESPACE" or "USER" || FindReserved("CASCADE", command, Tokens.Count, anyDepth: false) >= 0;
            case "ALTER" when kind is "TABLE" or "DATABASE" or "TABLESPACE":
                // DROP COLUMN, DROP (coluna), DROP PARTITION, TRUNCATE PARTITION e SET UNUSED. DROP CONSTRAINT só tira uma regra.
                for (var i = command + 1; i < Tokens.Count; i++)
                {
                    if (WordAt(i) is "TRUNCATE" or "UNUSED") return true;
                    if (WordAt(i) == "DROP" && WordAt(i + 1) is not ("CONSTRAINT" or "PRIMARY" or "UNIQUE" or "SUPPLEMENTAL")) return true;
                }

                return false;
            default:
                return false;
        }
    }

    /// <summary>
    /// O servidor guarda um código com erro sem reclamar. Isto diz onde procurar os erros depois. Em um trigger, ele conta as
    /// linhas a partir do corpo; nos outros, a partir da palavra que diz o tipo.
    /// </summary>
    private CodeReference? FindCode(string word, string kind, int name, bool hasSchema)
    {
        if (word is not ("ALTER" or "CREATE") || kind is not ("FUNCTION" or "PACKAGE" or "PACKAGE BODY" or "PROCEDURE" or "TRIGGER" or "TYPE" or "TYPE BODY")) return null;
        var schema = hasSchema ? SchemaAt(name) : null;
        var item = SchemaAt(hasSchema ? name + 2 : name);
        if (word == "ALTER")
        {
            if (FindReserved("COMPILE", name, Tokens.Count, anyDepth: false) < 0) return null;
            var isBody = kind == "PACKAGE" && WordAt(Tokens.Count - 1) == "BODY";
            return new CodeReference(isBody ? "PACKAGE BODY" : kind, schema, item, -1);
        }

        var start = kind.EndsWith(" BODY", StringComparison.Ordinal) ? name - 2 : name - 1;
        if (kind == "TRIGGER")
        {
            var body = Tokens.FindIndex(name, token => token.Kind == SqlTokenKind.Word && sql.Substring(token.Start, token.Length).ToUpperInvariant() is "BEGIN" or "DECLARE" or "COMPOUND" or "CALL");
            if (body > 0) start = body;
        }

        return new CodeReference(kind, schema, item, Tokens[start].Start);
    }

    private void ReadChange(string word, int command)
    {
        // INSERT ALL e INSERT FIRST podem gravar em várias tabelas.
        var isMany = word == "INSERT" && WordAt(command + 1) is "ALL" or "FIRST";
        var name = command + 1;
        if (WordAt(name) is "INTO" or "FROM") name++;
        if (WordAt(name) == "ONLY")
        {
            name++;
            if (IsSymbol(name, '(')) name++;
        }

        var missingWhere = word is "UPDATE" or "DELETE" && FindReserved("WHERE", command, Tokens.Count, anyDepth: false) < 0;
        var table = isMany ? null : NameAt(name, Tokens.Count);
        string? place = null;
        if (table is not null)
        {
            var last = name;
            while (IsSymbol(last + 1, '.') && IsName(last + 2)) last += 2;
            if (last > name) place = SchemaAt(name);

            // Um DBLINK leva a alteração para outro banco. Quem confirma precisa ver isso.
            if (IsSymbol(last + 1, '@'))
            {
                var link = NameAt(last + 2, Tokens.Count) ?? "?";
                table += "@" + link;
                place = "link " + link.ToUpperInvariant();
            }
        }

        Add(new SqlStatement(SqlStatementKind.DataChange, word, Tokens[command].Start, missingWhere, table, place));
    }

    /// <summary>O esquema como o servidor o mostra: sem aspas, sempre em maiúsculas.</summary>
    private string SchemaAt(int index) => Tokens[index].Kind == SqlTokenKind.QuotedName ? Unquote(index) : Unquote(index).ToUpperInvariant();

    /// <summary>
    /// Trocar o esquema ou o formato das datas não altera dados. Outras opções são recusadas: uma delas desliga a
    /// proteção que impede uma procedure de gravar sozinha.
    /// </summary>
    private void ReadAlterSession(int command)
    {
        var option = WordAt(command + 3);
        var isSingle = WordAt(command + 2) == "SET" && IsSymbol(command + 4, '=') && Tokens.Count == command + 6;
        if (isSingle && (option == "CURRENT_SCHEMA" || option.StartsWith("NLS_", StringComparison.Ordinal)))
        {
            var schema = option == "CURRENT_SCHEMA" && IsName(command + 5) ? SchemaAt(command + 5) : null;
            Add(new SqlStatement(SqlStatementKind.Setup, $"ALTER SESSION SET {option}", Tokens[command].Start, name: schema));
        }
        else
        {
            Add(SqlStatementKind.Forbidden, "ALTER SESSION", command);
        }
    }
}
