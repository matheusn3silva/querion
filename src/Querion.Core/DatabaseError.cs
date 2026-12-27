namespace Querion.Core;

internal enum DatabaseErrorKind
{
    Other,

    /// <summary>A identidade do servidor não pôde ser confirmada. O usuário decide se continua.</summary>
    UntrustedCertificate,
}

/// <summary>Um erro explicado em português, com o texto original do banco.</summary>
internal sealed class DatabaseError(string message, string original, int? line = null, DatabaseErrorKind kind = DatabaseErrorKind.Other)
{
    public string Message { get; } = message;

    public string Original { get; } = original;

    /// <summary>Linha dentro do lote, contando de 1.</summary>
    public int? Line { get; } = line;

    public DatabaseErrorKind Kind { get; } = kind;
}
