namespace Querion.Core.Sql;

internal enum SqlTokenKind
{
    Whitespace,
    Comment,
    Text,
    QuotedName,
    Word,
    Number,
    Symbol,
}

/// <summary>Um pedaço do script. A soma de todos os pedaços é o script inteiro.</summary>
internal readonly struct SqlToken(SqlTokenKind kind, int start, int length, bool isDoubtful = false)
{
    public SqlTokenKind Kind { get; } = kind;

    public int Start { get; } = start;

    public int Length { get; } = length;

    public int End => Start + Length;

    /// <summary>
    /// O pedaço pode ser lido de outra forma pelo servidor: texto ou comentário sem fechar,
    /// ou número colado em uma palavra.
    /// </summary>
    public bool IsDoubtful { get; } = isDoubtful;
}
