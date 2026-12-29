namespace Querion.Core;

internal enum DatabaseErrorKind
{
    Other,

    /// <summary>A identidade do servidor não pôde ser confirmada. O usuário decide se continua.</summary>
    UntrustedCertificate,

    /// <summary>O servidor não tem criptografia. O usuário decide se continua.</summary>
    Unencrypted,

    /// <summary>Uma consulta tentou alterar dados, e o servidor recusou.</summary>
    NeedsWriting,

    /// <summary>O servidor só executa o comando fora de uma transação, sem como desfazer.</summary>
    RefusesTransaction,
}

/// <summary>Um erro em três partes: o que houve, o que fazer e o texto original do banco.</summary>
internal sealed class DatabaseError(
    string title, string advice, string original, int? line = null, DatabaseErrorKind kind = DatabaseErrorKind.Other, string? codeName = null)
{
    public string Title { get; } = title;

    public string Advice { get; } = advice;

    public string Original { get; } = original;

    /// <summary>Linha dentro do lote, contando de 1.</summary>
    public int? Line { get; } = line;

    public DatabaseErrorKind Kind { get; } = kind;

    /// <summary>Procedure, função, trigger ou view em que a linha está, ou nulo se ela é do próprio comando.</summary>
    public string? CodeName { get; } = codeName;
}
