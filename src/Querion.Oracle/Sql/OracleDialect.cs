using System;
using System.Collections.Generic;
using Querion.Core.Execution;
using Querion.Core.Sql;

namespace Querion.Oracle.Sql;

/// <summary>Regras do Oracle.</summary>
internal sealed class OracleDialect : SqlDialect
{
    public static readonly OracleDialect Instance = new();

    private const string NothingRan = " Nada deste script foi executado.";

    private static readonly HashSet<string> Keywords = new(
        ("ALL ALTER AND ANY AS ASC AVG BEGIN BETWEEN BINARY_DOUBLE BINARY_FLOAT BLOB BY CALL CASE CAST CHAR CLOB COALESCE COMMIT CONNECT " +
         "CONSTRAINT COUNT CREATE CROSS CURRENT_DATE CURRENT_SCHEMA CURRENT_TIMESTAMP DATE DECLARE DECODE DEFAULT DELETE DESC DISTINCT " +
         "DROP ELSE END ESCAPE EXCEPT EXCEPTION EXISTS EXTRACT FETCH FIRST FOR FROM FULL GRANT GREATEST GROUP HAVING IF IN INDEX INNER " +
         "INSERT INTERSECT INTERVAL INTO IS JOIN LAST LEAST LEFT LEVEL LIKE LISTAGG LOOP MATCHED MAX MERGE MIN MINUS NATURAL NEXT NOT " +
         "NOWAIT NULL NULLIF NULLS NUMBER NVARCHAR2 NVL NVL2 OFFSET ON ONLY OR ORDER OUTER OVER PARTITION PIVOT PRIOR PROCEDURE RAW " +
         "RETURN RETURNING REVOKE RIGHT ROLLBACK ROW ROWID ROWNUM ROWS SELECT SESSION SET SIBLINGS START SUM SYSDATE SYSTIMESTAMP TABLE " +
         "THEN TIMESTAMP TO TO_CHAR TO_DATE TO_NUMBER TRUNC TRUNCATE UNION UNIQUE UNPIVOT UPDATE USER USING VALUES VARCHAR2 VIEW WHEN " +
         "WHERE WHILE WITH ZONE").Split(' '),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>Comandos que só existem no SQL*Plus e no SQL Developer.</summary>
    private static readonly HashSet<string> ToolCommands = new(
        ("@ ACCEPT BREAK CLEAR COLUMN COMPUTE CONN CONNECT COPY DEFINE DESC DESCRIBE DISC DISCONNECT EXEC EXECUTE EXIT HOST PAUSE PRINT PROMPT " +
         "QUIT REM REMARK SHO SHOW SHUTDOWN SPOOL SPO START STARTUP TIMING TTITLE UNDEFINE VAR VARIABLE WHENEVER").Split(' '),
        StringComparer.OrdinalIgnoreCase);

    private OracleDialect()
    {
    }

    /// <summary>A sessão proíbe gravar dentro de uma procedure, mas uma transação autônoma pode escapar.</summary>
    public override bool CodeCanCommit => true;

    public override List<SqlToken> Tokenize(string sql) => OracleLexer.Tokenize(sql);

    public override bool IsKeyword(string word) => Keywords.Contains(word);

    /// <summary>
    /// Um comando por envio, separados por ponto e vírgula ou por uma linha só com a barra. Um bloco de PL/SQL, e o código de
    /// uma procedure, trigger ou outro item, tem ponto e vírgula dentro dele, então só a barra ou o fim do script o encerram.
    /// </summary>
    public override List<SqlBatch> Split(string script)
    {
        var batches = new List<SqlBatch>();
        var tokens = OracleLexer.Tokenize(script).FindAll(t => t.IsDoubtful || t.Kind is not (SqlTokenKind.Whitespace or SqlTokenKind.Comment));
        var line = 1;
        var counted = 0;
        var first = 0;
        for (var i = 0; i <= tokens.Count; i++)
        {
            var isEnd = i == tokens.Count;
            var isSlash = !isEnd && IsSymbol(i, '/') && IsAlone(script, tokens[i].Start);
            if (!isEnd && !isSlash && !(IsSymbol(i, ';') && !IsBlock(first))) continue;
            if (i > first)
            {
                var start = tokens[first].Start;
                for (; counted < start; counted++)
                {
                    if (script[counted] == '\n') line++;
                }

                batches.Add(new SqlBatch(script.Substring(start, tokens[i - 1].End - start), line, 1));
            }

            first = i + 1;
        }

        return batches;

        bool IsSymbol(int index, char symbol) => tokens[index].Kind == SqlTokenKind.Symbol && script[tokens[index].Start] == symbol;

        string Word(int index) => index < tokens.Count && tokens[index].Kind == SqlTokenKind.Word
            ? script.Substring(tokens[index].Start, tokens[index].Length).ToUpperInvariant()
            : "";

        bool IsBlock(int index) => Word(index) switch
        {
            "BEGIN" or "DECLARE" => true,
            "WITH" => Word(index + 1) is "FUNCTION" or "PROCEDURE",
            "CREATE" => IsCode(index + 1),
            _ => index + 1 < tokens.Count && IsSymbol(index, '<') && IsSymbol(index + 1, '<'),
        };

        // CREATE [OR REPLACE] [EDITIONABLE | NONEDITIONABLE] PROCEDURE. No JAVA, há outras opções no meio.
        bool IsCode(int index)
        {
            while (Word(index) is "OR" or "REPLACE" or "EDITIONABLE" or "NONEDITIONABLE" or "AND" or "RESOLVE" or "COMPILE" or "NOFORCE") index++;
            return Word(index) is "FUNCTION" or "JAVA" or "LIBRARY" or "PACKAGE" or "PROCEDURE" or "TRIGGER" or "TYPE";
        }
    }

    public override IReadOnlyList<SqlStatement> Classify(string batch) => OracleClassifier.Classify(batch);

    public override QueryNote? Refuse(SqlStatement statement) => statement switch
    {
        { Kind: SqlStatementKind.Transaction } => new QueryNote(
            $"{statement.Command} está bloqueado no Querion",
            "O Querion já abre a transação por você, e quem grava é o botão Confirmar. Tire do script o COMMIT e o ROLLBACK e execute "
                + "de novo." + NothingRan),
        { Kind: SqlStatementKind.Forbidden, Command: "ALTER SESSION" } => new QueryNote(
            "Esta opção do ALTER SESSION está bloqueada no Querion",
            "Só dá para trocar, uma de cada vez, o CURRENT_SCHEMA e as opções de idioma e formato, como NLS_DATE_FORMAT." + NothingRan),
        { Kind: SqlStatementKind.Forbidden } => new QueryNote(
            $"{statement.Command} está bloqueado no Querion",
            "Dentro de um bloco, esse comando gravaria na hora as alterações que ainda esperam a sua confirmação. Execute-o sozinho, "
                + "fora do BEGIN e do END." + NothingRan),
        { Kind: SqlStatementKind.Unknown } when statement.Command.ToUpperInvariant() is "EXEC" or "EXECUTE" => new QueryNote(
            "EXEC só existe no SQL*Plus e no SQL Developer", "Para chamar uma procedure, escreva BEGIN nome_da_procedure; END;" + NothingRan),
        { Kind: SqlStatementKind.Unknown } when statement.Command.ToUpperInvariant() == "SET" || ToolCommands.Contains(statement.Command) => new QueryNote(
            $"{statement.Command.ToUpperInvariant()} só existe no SQL*Plus e no SQL Developer", "Tire esta linha e execute de novo." + NothingRan),
        _ => null,
    };

    /// <summary>Não há mais nada na linha.</summary>
    private static bool IsAlone(string script, int position)
    {
        for (var i = position - 1; i >= 0 && script[i] != '\n'; i--)
        {
            if (!char.IsWhiteSpace(script[i])) return false;
        }

        for (var i = position + 1; i < script.Length && script[i] != '\n'; i++)
        {
            if (!char.IsWhiteSpace(script[i])) return false;
        }

        return true;
    }
}
