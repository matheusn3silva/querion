namespace Querion.Core.Catalog;

/// <summary>O que existe em um banco, na árvore ao lado da consulta.</summary>
internal enum CatalogKind
{
    /// <summary>Banco ou, no Oracle, esquema.</summary>
    Database,

    // Pastas do banco.
    Tables,
    Views,
    Procedures,
    Functions,
    Packages,
    Triggers,
    Sequences,

    // Pastas de uma tabela.
    Columns,
    Keys,
    Indexes,
    TableTriggers,

    Table,
    View,
    Procedure,
    Function,
    Package,
    Trigger,
    Sequence,
    Column,
    Key,
    Index,
}

/// <param name="kind">O que é.</param>
/// <param name="database">Banco ou, no Oracle, esquema em que está.</param>
/// <param name="schema">Esquema, ou vazio.</param>
/// <param name="name">Nome sem aspas.</param>
/// <param name="detail">Complemento em cinza, como o tipo de uma coluna.</param>
/// <param name="id">Número do servidor para este item. Vai nas consultas no lugar do nome.</param>
/// <param name="table">Tabela ou view dona desta pasta ou deste item, ou nulo.</param>
internal sealed class CatalogItem(
    CatalogKind kind, string database, string schema, string name, string detail = "", string id = "", CatalogItem? table = null)
{
    public CatalogKind Kind { get; } = kind;

    public string Database { get; } = database;

    public string Schema { get; } = schema;

    public string Name { get; } = name;

    public string Detail { get; } = detail;

    public string Id { get; } = id;

    public CatalogItem? Table { get; } = table;

    /// <summary>Tem linhas para mostrar.</summary>
    public bool HasRows => Kind is CatalogKind.Table or CatalogKind.View;

    /// <summary>Tem um código que o servidor guarda.</summary>
    public bool HasCode => Kind is CatalogKind.View or CatalogKind.Procedure or CatalogKind.Function or CatalogKind.Package or CatalogKind.Trigger;

    public bool CanExpand => Kind is not (CatalogKind.Procedure or CatalogKind.Function or CatalogKind.Package or CatalogKind.Trigger
        or CatalogKind.Sequence or CatalogKind.Column or CatalogKind.Key or CatalogKind.Index);

    /// <summary>Nome na árvore. O esquema aparece quando há mais de um no mesmo banco.</summary>
    public string Title => Schema.Length > 0 && Table is null ? $"{Schema}.{Name}" : Name;
}
