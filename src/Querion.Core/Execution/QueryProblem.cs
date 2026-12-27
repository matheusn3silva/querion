namespace Querion.Core.Execution;

/// <summary>Por que uma execução falhou ou foi recusada.</summary>
internal sealed class QueryProblem(string title, string advice, string? original = null, int? line = null)
{
    public string Title { get; } = title;

    public string Advice { get; } = advice;

    /// <summary>Texto original do banco, ou nulo quando o próprio programa recusou o script.</summary>
    public string? Original { get; } = original;

    /// <summary>Linha do editor, contando de 1.</summary>
    public int? Line { get; } = line;
}
