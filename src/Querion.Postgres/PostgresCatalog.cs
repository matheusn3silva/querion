using System;
using System.Collections.Generic;
using System.Linq;
using Querion.Core.Catalog;
using Querion.Postgres.Sql;

namespace Querion.Postgres;

/// <summary>Tabelas e código do PostgreSQL, do 9.6 em diante. Os esquemas do próprio servidor ficam de fora.</summary>
internal sealed class PostgresCatalog : DatabaseCatalog
{
    private const string OwnSchemas = "n.nspname <> 'information_schema' AND n.nspname !~ '^pg_'";

    protected override IReadOnlyList<CatalogKind> DatabaseFolders { get; } =
        [CatalogKind.Tables, CatalogKind.Views, CatalogKind.Procedures, CatalogKind.Functions, CatalogKind.Sequences];

    public override string WriteFirstRows(CatalogItem item) => $"SELECT *\r\nFROM {WriteName(item)}\r\nLIMIT {FirstRows}";

    protected override string? WriteTemplate(CatalogKind kind, string database, string? table) => kind switch
    {
        CatalogKind.Database => "CREATE DATABASE novo_banco;",
        CatalogKind.Table =>
            """
            CREATE TABLE nova_tabela (
                id serial PRIMARY KEY,
                nome varchar(100) NOT NULL,
                criado timestamp NOT NULL DEFAULT now()
            );
            """,
        CatalogKind.Column => $"ALTER TABLE {table} ADD COLUMN nova_coluna varchar(100);",
        CatalogKind.Index => $"CREATE INDEX novo_indice ON {table} (coluna);",
        CatalogKind.Sequence => "CREATE SEQUENCE nova_sequence;",
        CatalogKind.View =>
            """
            CREATE OR REPLACE VIEW nova_view AS
            SELECT schemaname AS esquema, tablename AS tabela
            FROM pg_tables;
            """,
        CatalogKind.Procedure =>
            """
            CREATE OR REPLACE PROCEDURE nova_procedure(codigo integer)
            LANGUAGE plpgsql
            AS $$
            BEGIN
                RAISE NOTICE 'Código %', codigo;
            END;
            $$;
            """,
        CatalogKind.Function =>
            """
            CREATE OR REPLACE FUNCTION nova_function(valor numeric)
            RETURNS numeric
            LANGUAGE plpgsql
            AS $$
            BEGIN
                RETURN valor * 2;
            END;
            $$;
            """,

        // O código fica em uma function, e o trigger só a chama. EXECUTE PROCEDURE funciona em todas as versões.
        CatalogKind.Trigger when table is not null =>
            $"""
            CREATE OR REPLACE FUNCTION novo_trigger_codigo()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                -- A linha nova fica em NEW, e a antiga, em OLD.
                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER novo_trigger
            BEFORE INSERT OR UPDATE ON {table}
            FOR EACH ROW EXECUTE PROCEDURE novo_trigger_codigo();
            """,
        _ => null,
    };

    /// <summary>Sem aspas quando dá, como todo mundo escreve. O servidor passa para minúsculas o que vem sem elas.</summary>
    protected override string Quote(string name) =>
        name.Length > 0 && name[0] is (>= 'a' and <= 'z') or '_'
            && name.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_')
            && !PostgresDialect.Instance.IsKeyword(name) && !Reserved.Contains(name)
            ? name
            : $"\"{name.Replace("\"", "\"\"")}\"";

    /// <summary>Reservadas que o editor não destaca.</summary>
    private static readonly HashSet<string> Reserved = new(
        ("analyse analyze asymmetric authorization binary both check collation concurrently current_catalog current_role current_schema current_time " +
         "deferrable do foreign freeze initially leading localtime localtimestamp overlaps placing primary session_user symmetric system_user " +
         "tablesample trailing user variadic verbose").Split(' '),
        StringComparer.Ordinal);

    /// <remarks>
    /// O tipo de uma função mudou de coluna no PostgreSQL 11 (de proisagg para prokind). Passar a linha para JSON serve às duas.
    /// </remarks>
    protected override string CreateQuery(CatalogItem folder) => folder.Kind switch
    {
        CatalogKind.Tables => ListRelations("'r','p','f'", "CASE c.relkind WHEN 'p' THEN 'particionada' WHEN 'f' THEN 'externa' ELSE '' END"),
        CatalogKind.Views => ListRelations("'v','m'", "CASE c.relkind WHEN 'm' THEN 'materializada' ELSE '' END"),
        CatalogKind.Sequences => ListRelations("'S'", "''"),
        CatalogKind.Procedures => ListRoutines("= 'p'"),
        CatalogKind.Functions => ListRoutines("IN ('f','w')"),
        CatalogKind.TableTriggers =>
            $"""
            SELECT '', tgname::text, CASE tgenabled WHEN 'D' THEN 'desativada' ELSE '' END, oid::text
            FROM pg_catalog.pg_trigger WHERE tgrelid = {NumberOf(folder.Table)} AND NOT tgisinternal ORDER BY tgname
            """,
        CatalogKind.Columns =>
            $"""
            SELECT '', a.attname::text,
                CASE WHEN EXISTS (SELECT 1 FROM pg_catalog.pg_constraint k WHERE k.conrelid = a.attrelid AND k.contype = 'p' AND a.attnum = ANY (k.conkey))
                    THEN 'PK, ' ELSE '' END
                || CASE WHEN EXISTS (SELECT 1 FROM pg_catalog.pg_constraint k WHERE k.conrelid = a.attrelid AND k.contype = 'f' AND a.attnum = ANY (k.conkey))
                    THEN 'FK, ' ELSE '' END
                || pg_catalog.format_type(a.atttypid, a.atttypmod)
                || CASE WHEN a.attnotnull THEN ', não nulo' ELSE ', nulo' END,
                ''
            FROM pg_catalog.pg_attribute a
            WHERE a.attrelid = {NumberOf(folder.Table)} AND a.attnum > 0 AND NOT a.attisdropped ORDER BY a.attnum
            """,
        CatalogKind.Keys =>
            $"""
            SELECT '', conname::text, pg_catalog.pg_get_constraintdef(oid, true), ''
            FROM pg_catalog.pg_constraint WHERE conrelid = {NumberOf(folder.Table)} AND contype IN ('p','u','f','c','x')
            ORDER BY pg_catalog.array_position(ARRAY['p','u','f','c','x'], contype::text), conname
            """,
        CatalogKind.Indexes =>
            $"""
            SELECT '', c.relname::text,
                CASE WHEN i.indisunique THEN 'único ' ELSE '' END || pg_catalog.substring(pg_catalog.pg_get_indexdef(i.indexrelid), '[(].*$'), ''
            FROM pg_catalog.pg_index i JOIN pg_catalog.pg_class c ON c.oid = i.indexrelid
            WHERE i.indrelid = {NumberOf(folder.Table)} ORDER BY c.relname
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(folder)),
    };

    protected override string CreateCodeQuery(CatalogItem item) => item.Kind switch
    {
        CatalogKind.View =>
            $"""
            SELECT CASE relkind WHEN 'm' THEN 'CREATE MATERIALIZED VIEW ' ELSE 'CREATE OR REPLACE VIEW ' END
                || oid::regclass::text || ' AS' || pg_catalog.chr(10) || pg_catalog.pg_get_viewdef(oid, true)
            FROM pg_catalog.pg_class WHERE oid = {NumberOf(item)}
            """,
        // O que o trigger faz está em uma function. Ele mesmo não tem ALTER em todas as versões, então sai e entra de novo.
        CatalogKind.Trigger =>
            $"""
            SELECT CASE WHEN l.lanname IN ('sql', 'plpgsql') THEN pg_catalog.rtrim(pg_catalog.pg_get_functiondef(p.oid), pg_catalog.chr(10)) || ';' || pg_catalog.repeat(pg_catalog.chr(10), 2) ELSE '' END
                || 'DROP TRIGGER IF EXISTS ' || pg_catalog.quote_ident(t.tgname) || ' ON ' || t.tgrelid::regclass::text || ';' || pg_catalog.chr(10)
                || pg_catalog.pg_get_triggerdef(t.oid, true) || ';'
            FROM pg_catalog.pg_trigger t JOIN pg_catalog.pg_proc p ON p.oid = t.tgfoid JOIN pg_catalog.pg_language l ON l.oid = p.prolang
            WHERE t.oid = {NumberOf(item)}
            """,
        _ => $"SELECT pg_catalog.pg_get_functiondef({NumberOf(item)})",
    };

    private static string ListRelations(string kinds, string detail) =>
        $"""
        SELECT n.nspname::text, c.relname::text, {detail}, c.oid::text
        FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind IN ({kinds}) AND {OwnSchemas} ORDER BY 1, 2
        """;

    /// <summary>O que uma extensão criou é dela, e não do usuário.</summary>
    private static string ListRoutines(string kind) =>
        $"""
        SELECT n.nspname::text, p.proname::text, '(' || pg_catalog.pg_get_function_identity_arguments(p.oid) || ')', p.oid::text
        FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
        WHERE {OwnSchemas}
            AND COALESCE(pg_catalog.to_jsonb(p) ->> 'prokind', CASE pg_catalog.to_jsonb(p) ->> 'proisagg' WHEN 'true' THEN 'a' ELSE 'f' END) {kind}
            AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_depend d
                WHERE d.classid = 'pg_catalog.pg_proc'::regclass AND d.objid = p.oid AND d.deptype = 'e')
        ORDER BY 1, 2, 3
        """;
}
