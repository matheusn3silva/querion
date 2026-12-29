using System;
using System.Collections.Generic;
using Querion.Core.Execution;
using Querion.Core.Sql;

namespace Querion.Postgres.Sql;

/// <summary>Regras do PostgreSQL.</summary>
internal sealed class PostgresDialect : SqlDialect
{
    public static readonly PostgresDialect Instance = new();

    private const string NothingRan = " Nada deste script foi executado.";

    private static readonly HashSet<string> Keywords = new(
        ("ALL AND ANY ARRAY AS ASC BEGIN BETWEEN BIGINT BOOLEAN BY BYTEA CALL CASE CAST CHAR CHARACTER COALESCE COLLATE COLUMN COMMIT " +
         "CONFLICT CONSTRAINT COPY COUNT CREATE CROSS CURRENT_DATE CURRENT_TIMESTAMP CURRENT_USER DATE DECIMAL DEFAULT DELETE DESC " +
         "DISTINCT DO DOUBLE DROP ELSE END ESCAPE EXCEPT EXECUTE EXISTS EXPLAIN EXTRACT FALSE FETCH FILTER FIRST FLOAT FOR FROM FULL " +
         "FUNCTION GRANT GREATEST GROUP HAVING ILIKE IN INDEX INNER INSERT INT INTEGER INTERSECT INTERVAL INTO IS ISNULL JOIN JSON " +
         "JSONB LAST LATERAL LEAST LEFT LIKE LIMIT LOCAL MATCHED MATERIALIZED MAX MERGE MIN NATURAL NEXT NOT NOTHING NOTNULL NOW NULL " +
         "NULLIF NULLS NUMERIC OFFSET ON ONLY OR ORDER OUTER OVER PARTITION PRECISION PROCEDURE REAL RECURSIVE REFERENCES RETURNING " +
         "REVOKE RIGHT ROLLBACK ROW ROWS SCHEMA SEARCH_PATH SELECT SERIAL SET SHOW SIMILAR SMALLINT SOME SUM TABLE TEXT THEN TIME " +
         "TIMESTAMP TIMESTAMPTZ TO TRANSACTION TRUE TRUNCATE UNION UNIQUE UPDATE USING UUID VALUES VARCHAR VIEW WHEN WHERE WINDOW WITH " +
         "WITHIN ZONE ALTER AVG").Split(' '),
        StringComparer.OrdinalIgnoreCase);

    private PostgresDialect()
    {
    }

    /// <summary>Dentro da transação do programa, o servidor recusa o COMMIT de uma procedure.</summary>
    public override bool CodeCanCommit => false;

    public override List<SqlToken> Tokenize(string sql) => PostgresLexer.Tokenize(sql);

    public override bool IsKeyword(string word) => Keywords.Contains(word);

    /// <summary>
    /// Um comando por envio, separados por ponto e vírgula. Se a separação errar, o servidor recusa o envio em vez de
    /// executar dois comandos.
    /// </summary>
    /// <remarks>
    /// Só um CREATE pode ter ponto e vírgula no meio: entre parênteses, em uma regra, ou entre BEGIN ATOMIC e END, no código de
    /// uma função. A conta de BEGIN, CASE e END é a mesma do psql.
    /// </remarks>
    public override List<SqlBatch> Split(string script)
    {
        var batches = new List<SqlBatch>();
        var start = -1;
        var line = 1;
        var counted = 0;
        var isCreate = false;
        var isCode = false;
        var words = 0;
        var parentheses = 0;
        var blocks = 0;
        foreach (var token in PostgresLexer.Tokenize(script))
        {
            if (token.Kind == SqlTokenKind.Symbol && script[token.Start] == ';' && parentheses <= 0 && blocks == 0)
            {
                Add(token.Start);
                start = -1;
            }
            else if (start < 0 && (token.IsDoubtful || token.Kind is not (SqlTokenKind.Whitespace or SqlTokenKind.Comment)))
            {
                start = token.Start;
                for (; counted < start; counted++)
                {
                    if (script[counted] == '\n') line++;
                }

                isCreate = IsWord(token, "CREATE");
                isCode = false;
                words = parentheses = blocks = 0;
            }

            if (isCreate) Follow(token);
        }

        Add(script.Length);
        return batches;

        void Follow(SqlToken token)
        {
            const int lastWordOfName = 4;
            if (token.Kind == SqlTokenKind.Symbol)
            {
                if (script[token.Start] == '(') parentheses++;
                else if (script[token.Start] == ')') parentheses--;
                return;
            }

            if (token.Kind != SqlTokenKind.Word) return;

            // CREATE [OR REPLACE] FUNCTION ou PROCEDURE.
            if (++words <= lastWordOfName && (IsWord(token, "FUNCTION") || IsWord(token, "PROCEDURE"))) isCode = true;
            if (!isCode || parentheses > 0) return;
            if (IsWord(token, "BEGIN") || (blocks > 0 && IsWord(token, "CASE"))) blocks++;
            else if (blocks > 0 && IsWord(token, "END")) blocks--;
        }

        bool IsWord(SqlToken token, string word) => token.Kind == SqlTokenKind.Word && token.Length == word.Length
            && string.Compare(script, token.Start, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0;

        void Add(int end)
        {
            if (start >= 0) batches.Add(new SqlBatch(script.Substring(start, end - start), line, 1));
        }
    }

    public override IReadOnlyList<SqlStatement> Classify(string batch) => PostgresClassifier.Classify(batch);

    public override QueryNote? Refuse(SqlStatement statement) => statement switch
    {
        { Kind: SqlStatementKind.Transaction } => new QueryNote(
            $"{statement.Command} está bloqueado no Querion",
            "O Querion já abre a transação por você, e quem grava é o botão Confirmar. Tire do script o BEGIN, o COMMIT e o ROLLBACK "
                + "e execute de novo." + NothingRan),
        { Kind: SqlStatementKind.Forbidden, Command: "COPY" } => new QueryNote(
            "COPY está bloqueado no Querion", "Para exportar, execute o SELECT e use o botão Exportar CSV." + NothingRan),
        { Kind: SqlStatementKind.Forbidden } => new QueryNote(
            $"{statement.Command} está bloqueado no Querion", "Esse comando carrega um programa dentro do servidor." + NothingRan),
        { Kind: SqlStatementKind.Unknown, Command: "\\" } => new QueryNote(
            "Os comandos do psql não funcionam aqui", @"Comandos como \d e \c são só do psql. Escreva um comando SQL." + NothingRan),
        _ => null,
    };
}
