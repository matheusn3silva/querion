using System.Collections.Generic;
using Querion.Core.Execution;

namespace Querion.Core.Sql;

/// <summary>Como ler um script de um banco: onde cada comando começa e o que ele faz.</summary>
internal abstract class SqlDialect
{
    /// <summary>Uma procedure pode gravar por conta própria, sem esperar a confirmação.</summary>
    public abstract bool CodeCanCommit { get; }

    /// <summary>Separa o texto em pedaços. A soma de todos é o texto inteiro.</summary>
    public abstract List<SqlToken> Tokenize(string sql);

    /// <summary>Palavra que o editor destaca. Só afeta a cor.</summary>
    public abstract bool IsKeyword(string word);

    /// <summary>Separa o script nas partes que vão ao servidor, uma por envio.</summary>
    public abstract List<SqlBatch> Split(string script);

    /// <summary>Diz o que cada comando de uma parte faz. Na dúvida, "não reconhecido".</summary>
    public abstract IReadOnlyList<SqlStatement> Classify(string batch);

    /// <summary>Por que este comando nunca é executado, ou nulo.</summary>
    public abstract QueryNote? Refuse(SqlStatement statement);

    /// <param name="firstLine">Linha do editor em que o script começa, contando de 1.</param>
    public ScriptPlan CreatePlan(string script, int firstLine) => new(this, script, firstLine);
}
