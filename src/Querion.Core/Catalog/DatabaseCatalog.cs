using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Querion.Core.Catalog;

/// <summary>Um comando pronto para o usuário completar.</summary>
internal sealed class CatalogTemplate(string title, string text)
{
    /// <summary>Texto do menu, como "Nova tabela".</summary>
    public string Title { get; } = title;

    public string Text { get; } = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
}

/// <summary>Como cada banco lista as próprias tabelas, e como escreve o nome delas. Só lê.</summary>
internal abstract class DatabaseCatalog
{
    /// <summary>Linhas que "Ver as primeiras linhas" pede.</summary>
    public const int FirstRows = 1000;

    /// <summary>Pastas de um banco.</summary>
    protected abstract IReadOnlyList<CatalogKind> DatabaseFolders { get; }

    /// <summary>O que dá para listar sem perguntar ao servidor, ou nulo.</summary>
    public IReadOnlyList<CatalogItem>? ListFolders(CatalogItem parent)
    {
        IReadOnlyList<CatalogKind> kinds = parent.Kind switch
        {
            CatalogKind.Database => DatabaseFolders,
            CatalogKind.Table => [CatalogKind.Columns, CatalogKind.Keys, CatalogKind.Indexes, CatalogKind.TableTriggers],
            CatalogKind.View => [CatalogKind.Columns, CatalogKind.TableTriggers],
            _ => [],
        };
        if (kinds.Count == 0) return null;

        var table = parent.Kind == CatalogKind.Database ? null : parent;
        var folders = new List<CatalogItem>();
        foreach (var kind in kinds) folders.Add(new CatalogItem(kind, parent.Database, "", NameOf(kind), table: table));
        return folders;
    }

    /// <summary>Itens de uma pasta.</summary>
    /// <param name="connection">Conexão que já está no banco da pasta.</param>
    public async Task<IReadOnlyList<CatalogItem>> ListAsync(DbConnection connection, CatalogItem folder, CancellationToken token)
    {
        var kind = ItemOf(folder.Kind);
        var items = new List<CatalogItem>();
        foreach (var row in await ReadAsync(connection, CreateQuery(folder), token).ConfigureAwait(false))
        {
            items.Add(new CatalogItem(kind, folder.Database, row[0], row[1], row[2], row[3], folder.Table));
        }

        return items;
    }

    /// <summary>Código de uma view, procedure, function ou trigger, ou nulo se o servidor não o mostrar.</summary>
    public virtual async Task<string?> ReadCodeAsync(DbConnection connection, CatalogItem item, CancellationToken token)
    {
        var code = new StringBuilder();
        foreach (var row in await ReadAsync(connection, CreateCodeQuery(item), token).ConfigureAwait(false)) code.Append(row[0]);
        return code.Length > 0 ? code.ToString() : null;
    }

    /// <summary>Nome para usar em um comando no banco do item, com aspas se precisar.</summary>
    public virtual string WriteName(CatalogItem item) => item.Kind switch
    {
        CatalogKind.Database or CatalogKind.Column or CatalogKind.Key or CatalogKind.Index => Quote(item.Name),
        _ when item.Schema.Length > 0 => $"{Quote(item.Schema)}.{Quote(item.Name)}",
        _ => Quote(item.Name),
    };

    /// <summary>SELECT das primeiras linhas de uma tabela ou view.</summary>
    public abstract string WriteFirstRows(CatalogItem item);

    /// <summary>O que dá para criar a partir de um item da árvore. O texto só vai para o editor.</summary>
    /// <remarks>O comando passa pelos mesmos avisos e pela mesma confirmação que qualquer outro.</remarks>
    public IReadOnlyList<CatalogTemplate> ListTemplates(CatalogItem item)
    {
        var templates = new List<CatalogTemplate>();
        switch (item.Kind)
        {
            case CatalogKind.Database:
                Add("Novo banco", CatalogKind.Database);
                break;
            case CatalogKind.Tables:
                Add("Nova tabela", CatalogKind.Table);
                break;
            case CatalogKind.Views:
                Add("Nova view", CatalogKind.View);
                break;
            case CatalogKind.Procedures:
                Add("Nova procedure", CatalogKind.Procedure);
                break;
            case CatalogKind.Functions:
                Add("Nova function", CatalogKind.Function);
                break;
            case CatalogKind.Packages:
                Add("Novo package", CatalogKind.Package);
                break;
            case CatalogKind.Sequences:
                Add("Nova sequence", CatalogKind.Sequence);
                break;
            case CatalogKind.Triggers or CatalogKind.TableTriggers:
                Add("Novo trigger", CatalogKind.Trigger);
                break;
            case CatalogKind.Table or CatalogKind.Columns when item.Kind == CatalogKind.Table || item.Table?.Kind == CatalogKind.Table:
                Add("Nova coluna", CatalogKind.Column);
                break;
            case CatalogKind.Indexes:
                Add("Novo índice", CatalogKind.Index);
                break;
        }

        return templates;

        void Add(string title, CatalogKind kind)
        {
            var table = item.Kind == CatalogKind.Table ? item : item.Table;
            if (WriteTemplate(kind, item.Database, table is null ? null : WriteName(table)) is { } text) templates.Add(new CatalogTemplate(title, text));
        }
    }

    /// <summary>
    /// Um CREATE de exemplo, que funciona como está, ou nulo se não faz sentido neste banco. Só o índice precisa de uma troca:
    /// a palavra COLUNA pelo nome de uma coluna da tabela.
    /// </summary>
    /// <param name="database">Banco ou, no Oracle, esquema.</param>
    /// <param name="table">Nome da tabela escolhida, já com aspas se precisar, ou nulo.</param>
    protected abstract string? WriteTemplate(CatalogKind kind, string database, string? table);

    protected abstract string Quote(string name);

    /// <summary>Consulta que devolve quatro textos por linha: esquema, nome, complemento e número do item.</summary>
    protected abstract string CreateQuery(CatalogItem folder);

    /// <summary>Consulta que devolve o código em uma ou mais linhas de um texto só.</summary>
    protected abstract string CreateCodeQuery(CatalogItem item);

    /// <summary>O número de um item vai direto na consulta, então só pode ter algarismos.</summary>
    protected static string NumberOf(CatalogItem? item)
    {
        var id = item?.Id ?? "";
        foreach (var character in id)
        {
            if (character is < '0' or > '9') throw new ArgumentException("O item não tem um número válido.", nameof(item));
        }

        return id.Length > 0 ? id : throw new ArgumentException("O item não tem um número.", nameof(item));
    }

    protected static async Task<List<string[]>> ReadAsync(DbConnection connection, string sql, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var registration = token.Register(command.Cancel);
        using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        var rows = new List<string[]>();
        while (await reader.ReadAsync(token).ConfigureAwait(false))
        {
            var row = new string[reader.FieldCount];
            for (var i = 0; i < row.Length; i++)
            {
                row[i] = reader.IsDBNull(i) ? "" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? "";
            }

            rows.Add(row);
        }

        return rows;
    }

    private static CatalogKind ItemOf(CatalogKind folder) => folder switch
    {
        CatalogKind.Tables => CatalogKind.Table,
        CatalogKind.Views => CatalogKind.View,
        CatalogKind.Procedures => CatalogKind.Procedure,
        CatalogKind.Functions => CatalogKind.Function,
        CatalogKind.Packages => CatalogKind.Package,
        CatalogKind.Triggers or CatalogKind.TableTriggers => CatalogKind.Trigger,
        CatalogKind.Sequences => CatalogKind.Sequence,
        CatalogKind.Columns => CatalogKind.Column,
        CatalogKind.Keys => CatalogKind.Key,
        CatalogKind.Indexes => CatalogKind.Index,
        _ => throw new ArgumentOutOfRangeException(nameof(folder)),
    };

    private static string NameOf(CatalogKind folder) => folder switch
    {
        CatalogKind.Tables => "Tabelas",
        CatalogKind.Views => "Views",
        CatalogKind.Procedures => "Procedures",
        CatalogKind.Functions => "Functions",
        CatalogKind.Packages => "Packages",
        CatalogKind.Triggers or CatalogKind.TableTriggers => "Triggers",
        CatalogKind.Sequences => "Sequences",
        CatalogKind.Columns => "Colunas",
        CatalogKind.Keys => "Chaves",
        CatalogKind.Indexes => "Índices",
        _ => throw new ArgumentOutOfRangeException(nameof(folder)),
    };
}
