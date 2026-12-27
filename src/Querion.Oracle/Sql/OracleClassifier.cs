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
            case "ALTER" or "CREATE" or "DROP" or "TRUNCATE" or "FLASHBACK":
                var item = WordAt(command + 1);
                Add(SqlStatementKind.Structure, item.Length > 0 ? $"{word} {item}" : word, command);
                break;
            case "ADMINISTER" or "ANALYZE" or "ASSOCIATE" or "AUDIT" or "COMMENT" or "DISASSOCIATE" or "GRANT" or "NOAUDIT" or "PURGE"
                or "RENAME" or "REVOKE":
                Add(SqlStatementKind.Structure, word, command);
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
            if (WordAt(i) == "EXEC_DDL_STATEMENT") Add(SqlStatementKind.Structure, WordAt(i), i);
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
            if (statement.Kind is SqlStatementKind.Transaction or SqlStatementKind.Structure) Add(statement.Kind, statement.Command, index);
        }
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
            Add(SqlStatementKind.Structure, "ALTER SESSION", command);
        }
    }
}
