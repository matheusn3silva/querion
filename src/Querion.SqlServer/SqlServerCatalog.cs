using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Querion.Core.Catalog;
using Querion.Core.Sql;

namespace Querion.SqlServer;

/// <summary>Tabelas e código do SQL Server, pelas visões sys, que mostram a cada usuário só o que ele pode ver.</summary>
internal sealed class SqlServerCatalog : DatabaseCatalog
{
    /// <summary>Uma alteração de estrutura à espera de confirmação trava estas visões. Melhor um erro do que uma espera sem fim.</summary>
    private const string Start = "SET LOCK_TIMEOUT 5000; ";

    protected override IReadOnlyList<CatalogKind> DatabaseFolders { get; } =
        [CatalogKind.Tables, CatalogKind.Views, CatalogKind.Procedures, CatalogKind.Functions];

    public override string WriteFirstRows(CatalogItem item) => $"SELECT TOP {FirstRows} *\r\nFROM {WriteName(item)}";

    /// <summary>
    /// O servidor guarda o texto do CREATE. Aqui ele vira ALTER, para executar de novo depois de mudar. Os ajustes que valiam
    /// quando o código foi criado são guardados com ele, então precisam ser os mesmos.
    /// </summary>
    public override async Task<string?> ReadCodeAsync(DbConnection connection, CatalogItem item, CancellationToken token)
    {
        var rows = await ReadAsync(connection, CreateCodeQuery(item), token).ConfigureAwait(false);
        if (rows.Count == 0 || rows[0][0].Length == 0) return null;
        var settings = "";
        if (rows[0][1] == "0") settings += "SET ANSI_NULLS OFF\r\n";
        if (rows[0][2] == "0") settings += "SET QUOTED_IDENTIFIER OFF\r\n";
        return (settings.Length > 0 ? settings + "GO\r\n" : "") + ToAlter(rows[0][0]);
    }

    /// <summary>Troca o primeiro CREATE por ALTER. "CREATE OR ALTER" já serve para as duas coisas.</summary>
    internal static string ToAlter(string code)
    {
        const string create = "CREATE";
        var words = SqlLexer.Tokenize(code).FindAll(token => token.Kind is not (SqlTokenKind.Whitespace or SqlTokenKind.Comment));
        if (words.Count < 2 || !Is(0, create) || Is(1, "OR")) return code;
        return code.Substring(0, words[0].Start) + "ALTER" + code.Substring(words[0].Start + create.Length);

        bool Is(int index, string word) => words[index].Length == word.Length
            && string.Compare(code, words[index].Start, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0;
    }

    protected override string? WriteTemplate(CatalogKind kind, string database, string? table) => kind switch
    {
        CatalogKind.Database => "CREATE DATABASE NovoBanco",
        CatalogKind.Table =>
            """
            CREATE TABLE dbo.NovaTabela (
                Id int IDENTITY(1, 1) NOT NULL PRIMARY KEY,
                Nome varchar(100) NOT NULL,
                Criado datetime NOT NULL DEFAULT GETDATE()
            )
            """,
        CatalogKind.Column => $"ALTER TABLE {table} ADD NovaColuna varchar(100) NULL",
        CatalogKind.Index => $"CREATE INDEX IX_NovoIndice ON {table} (Coluna)",
        CatalogKind.View =>
            """
            CREATE VIEW dbo.NovaView
            AS
            SELECT name AS Nome, create_date AS Criado
            FROM sys.tables
            """,
        CatalogKind.Procedure =>
            """
            CREATE PROCEDURE dbo.NovaProcedure
                @Id int
            AS
            BEGIN
                SET NOCOUNT ON;

                SELECT @Id AS Id;
            END
            """,
        CatalogKind.Function =>
            """
            CREATE FUNCTION dbo.NovaFunction (@Valor decimal(10, 2))
            RETURNS decimal(10, 2)
            AS
            BEGIN
                RETURN @Valor * 2;
            END
            """,
        CatalogKind.Trigger when table is not null =>
            $"""
            CREATE TRIGGER NovoTrigger ON {table}
            AFTER INSERT, UPDATE
            AS
            BEGIN
                SET NOCOUNT ON;

                -- As linhas novas ficam em inserted, e as antigas, em deleted.
            END
            """,
        _ => null,
    };

    protected override string Quote(string name) => $"[{name.Replace("]", "]]")}]";

    protected override string CreateQuery(CatalogItem folder) => Start + folder.Kind switch
    {
        CatalogKind.Tables => ListObjects("'U'"),
        CatalogKind.Views => ListObjects("'V'"),
        CatalogKind.Procedures => ListObjects("'P','PC'"),
        CatalogKind.Functions => ListObjects("'FN','IF','TF','FS','FT'"),
        CatalogKind.TableTriggers =>
            $"""
            SELECT '', name, CASE WHEN is_disabled = 1 THEN 'desativada' ELSE '' END, CAST(object_id AS varchar(20))
            FROM sys.triggers WHERE parent_id = {NumberOf(folder.Table)} ORDER BY name
            """,
        CatalogKind.Columns =>
            $"""
            SELECT '', c.name,
                CASE WHEN EXISTS (SELECT 1 FROM sys.indexes i JOIN sys.index_columns k ON k.object_id = i.object_id AND k.index_id = i.index_id
                    WHERE i.object_id = c.object_id AND i.is_primary_key = 1 AND k.column_id = c.column_id) THEN N'PK, ' ELSE N'' END
                + CASE WHEN EXISTS (SELECT 1 FROM sys.foreign_key_columns f
                    WHERE f.parent_object_id = c.object_id AND f.parent_column_id = c.column_id) THEN N'FK, ' ELSE N'' END
                + t.name
                + CASE
                    WHEN t.is_user_defined = 1 THEN N''
                    WHEN t.name IN (N'varchar', N'char', N'varbinary', N'binary', N'nvarchar', N'nchar') THEN
                        CASE WHEN c.max_length = -1 THEN N'(max)'
                            ELSE N'(' + CAST(c.max_length / CASE WHEN t.name LIKE N'n%' THEN 2 ELSE 1 END AS nvarchar(10)) + N')' END
                    WHEN t.name IN (N'decimal', N'numeric') THEN
                        N'(' + CAST(c.precision AS nvarchar(10)) + N',' + CAST(c.scale AS nvarchar(10)) + N')'
                    WHEN t.name IN (N'datetime2', N'datetimeoffset', N'time') THEN N'(' + CAST(c.scale AS nvarchar(10)) + N')'
                    ELSE N'' END
                + CASE WHEN c.is_identity = 1 THEN N', identity' ELSE N'' END
                + CASE WHEN c.is_computed = 1 THEN N', calculada' ELSE N'' END
                + CASE WHEN c.is_nullable = 1 THEN N', nulo' ELSE N', não nulo' END,
                ''
            FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
            WHERE c.object_id = {NumberOf(folder.Table)} ORDER BY c.column_id
            """,
        CatalogKind.Keys =>
            $"""
            SELECT '', x.name, x.detail, '' FROM (
            SELECT CASE k.type WHEN 'PK' THEN 1 ELSE 2 END AS place, k.name,
                CASE k.type WHEN 'PK' THEN N'PK (' ELSE N'única (' END + {ColumnsOf("i.object_id", "i.index_id")} + N')' AS detail
            FROM sys.key_constraints k JOIN sys.indexes i ON i.object_id = k.parent_object_id AND i.index_id = k.unique_index_id
            WHERE k.parent_object_id = {NumberOf(folder.Table)}
            UNION ALL
            SELECT 3, f.name, N'FK (' + STUFF((SELECT N', ' + COL_NAME(c.parent_object_id, c.parent_column_id)
                    FROM sys.foreign_key_columns c WHERE c.constraint_object_id = f.object_id ORDER BY c.constraint_column_id
                    FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, N'')
                + N') -> ' + s.name + N'.' + o.name
            FROM sys.foreign_keys f JOIN sys.objects o ON o.object_id = f.referenced_object_id JOIN sys.schemas s ON s.schema_id = o.schema_id
            WHERE f.parent_object_id = {NumberOf(folder.Table)}) x
            ORDER BY x.place, x.name
            """,
        CatalogKind.Indexes =>
            $"""
            SELECT '', i.name, CASE WHEN i.is_unique = 1 THEN N'único ' ELSE N'' END + N'(' + {ColumnsOf("i.object_id", "i.index_id")} + N')', ''
            FROM sys.indexes i WHERE i.object_id = {NumberOf(folder.Table)} AND i.name IS NOT NULL ORDER BY i.name
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(folder)),
    };

    protected override string CreateCodeQuery(CatalogItem item) =>
        $"{Start}SELECT definition, CAST(uses_ansi_nulls AS int), CAST(uses_quoted_identifier AS int) FROM sys.sql_modules WHERE object_id = {NumberOf(item)}";

    private static string ListObjects(string types) =>
        $"""
        SELECT s.name, o.name, '', CAST(o.object_id AS varchar(20))
        FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id
        WHERE o.type IN ({types}) AND o.is_ms_shipped = 0 ORDER BY s.name, o.name
        """;

    /// <summary>Colunas de um índice, separadas por vírgula. STRING_AGG só existe do SQL Server 2017 em diante.</summary>
    private static string ColumnsOf(string table, string index) =>
        $"""
        ISNULL(STUFF((SELECT N', ' + COL_NAME(c.object_id, c.column_id) FROM sys.index_columns c
            WHERE c.object_id = {table} AND c.index_id = {index} AND c.is_included_column = 0 ORDER BY c.key_ordinal
            FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, N''), N'')
        """;
}
