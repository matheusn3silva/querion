using System;
using System.Collections.Generic;
using Querion.Core.Execution;

namespace Querion.Core.Sql;

/// <summary>Regras do SQL Server.</summary>
internal sealed class TSqlDialect : SqlDialect
{
    public static readonly TSqlDialect Instance = new();

    private TSqlDialect()
    {
    }

    public override bool CodeCanCommit => true;

    public override List<SqlToken> Tokenize(string sql) => SqlLexer.Tokenize(sql);

    public override bool IsKeyword(string word) => SqlKeywords.Contains(word);

    public override List<SqlBatch> Split(string script) => BatchSplitter.Split(script);

    public override IReadOnlyList<SqlStatement> Classify(string batch) => SqlClassifier.Classify(batch);

    public override QueryNote? Refuse(SqlStatement statement) => statement.Kind != SqlStatementKind.Structure
        ? null
        : new QueryNote(
            $"{statement.Command} está bloqueado no Querion",
            "O Querion consulta e altera dados, mas não muda a estrutura do banco. Nada deste script foi executado."
                + Environment.NewLine + Environment.NewLine + "Tabelas temporárias, como #teste, são permitidas.");
}
