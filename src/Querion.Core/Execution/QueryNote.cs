namespace Querion.Core.Execution;

/// <summary>Outra forma de executar o mesmo script, que o usuário pode aceitar.</summary>
internal enum RetryOffer
{
    None,

    /// <summary>O servidor recusou um SELECT porque ele altera dados. Dá para executar com confirmação.</summary>
    AsChange,

    /// <summary>O servidor não aceita o comando em uma transação. Dá para executar sem ela, sem poder desfazer.</summary>
    WithoutTransaction,
}

/// <summary>O que dizer ao usuário no fim de uma execução.</summary>
internal sealed class QueryNote(string title, string advice, string? original = null, int? line = null, bool isProblem = true)
{
    public string Title { get; } = title;

    public string Advice { get; } = advice;

    /// <summary>Texto original do banco, ou nulo quando quem fala é o próprio programa.</summary>
    public string? Original { get; } = original;

    /// <summary>Linha do editor, contando de 1.</summary>
    public int? Line { get; } = line;

    /// <summary>Falso quando é só um resumo do que aconteceu.</summary>
    public bool IsProblem { get; } = isProblem;

    public RetryOffer Offer { get; set; }

    /// <summary>A mesma mensagem, apontando para uma linha do editor.</summary>
    public QueryNote At(int editorLine) => new(Title, Advice, Original, editorLine, IsProblem);
}
