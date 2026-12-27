namespace Querion.Core.Execution;

/// <summary>Situação da transação no servidor.</summary>
internal readonly struct TransactionState(bool isOpen, bool isDoomed, long? id)
{
    public bool IsOpen { get; } = isOpen;

    /// <summary>O servidor só aceita desfazer.</summary>
    public bool IsDoomed { get; } = isDoomed;

    /// <summary>Identifica a transação, para perceber quando ela foi trocada por outra.</summary>
    public long? Id { get; } = id;
}
