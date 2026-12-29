using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Querion.Core.Catalog;
using Querion.Oracle.Sql;

namespace Querion.Oracle;

/// <summary>Tabelas e código do Oracle, pelas visões ALL_, que mostram a cada usuário só o que ele pode ver.</summary>
internal sealed class OracleCatalog : DatabaseCatalog
{
    protected override IReadOnlyList<CatalogKind> DatabaseFolders { get; } =
    [
        CatalogKind.Tables, CatalogKind.Views, CatalogKind.Procedures, CatalogKind.Functions, CatalogKind.Packages, CatalogKind.Triggers,
        CatalogKind.Sequences,
    ];

    public override string WriteName(CatalogItem item) => item.Kind is CatalogKind.Column or CatalogKind.Key or CatalogKind.Index or CatalogKind.Database
        ? Quote(item.Name)
        : $"{Quote(item.Database)}.{Quote(item.Name)}";

    public override string WriteFirstRows(CatalogItem item) => $"SELECT *\r\nFROM {WriteName(item)}\r\nWHERE ROWNUM <= {FirstRows}";

    /// <summary>
    /// O texto fica em linhas, na ordem. Um package tem duas partes, a declaração e o corpo, e cada uma é um comando.
    /// </summary>
    public override async Task<string?> ReadCodeAsync(DbConnection connection, CatalogItem item, CancellationToken token)
    {
        var rows = await ReadAsync(connection, CreateCodeQuery(item), token).ConfigureAwait(false);
        if (rows.Count == 0) return null;
        if (item.Kind == CatalogKind.View) return $"CREATE OR REPLACE VIEW {WriteName(item)} AS\n{rows[0][0]}";

        var code = new StringBuilder();
        var part = "";
        foreach (var row in rows)
        {
            if (row[1] != part)
            {
                if (part.Length > 0) code.Append("\n/\n\n");
                code.Append("CREATE OR REPLACE ");
                part = row[1];
            }

            code.Append(row[0]);
        }

        return code.Append("\n/\n").ToString();
    }

    protected override string? WriteTemplate(CatalogKind kind, string database, string? table)
    {
        var schema = Quote(database);
        return kind switch
        {
            CatalogKind.Table =>
                $"""
                CREATE TABLE {schema}.NOVA_TABELA (
                    ID NUMBER(10) NOT NULL PRIMARY KEY,
                    NOME VARCHAR2(100) NOT NULL,
                    CRIADO DATE DEFAULT SYSDATE NOT NULL
                );
                """,
            CatalogKind.Column => $"ALTER TABLE {table} ADD (NOVA_COLUNA VARCHAR2(100));",
            CatalogKind.Index => $"CREATE INDEX {schema}.NOVO_INDICE ON {table} (COLUNA);",
            CatalogKind.Sequence => $"CREATE SEQUENCE {schema}.NOVA_SEQUENCE;",
            CatalogKind.View =>
                $"""
                CREATE OR REPLACE VIEW {schema}.NOVA_VIEW AS
                SELECT table_name AS TABELA
                FROM user_tables;
                """,
            CatalogKind.Procedure =>
                $"""
                CREATE OR REPLACE PROCEDURE {schema}.NOVA_PROCEDURE (P_ID IN NUMBER) IS
                BEGIN
                    DBMS_OUTPUT.PUT_LINE('Código ' || P_ID);
                END;
                /
                """,
            CatalogKind.Function =>
                $"""
                CREATE OR REPLACE FUNCTION {schema}.NOVA_FUNCTION (P_VALOR IN NUMBER) RETURN NUMBER IS
                BEGIN
                    RETURN P_VALOR * 2;
                END;
                /
                """,
            CatalogKind.Package =>
                $"""
                CREATE OR REPLACE PACKAGE {schema}.NOVO_PACKAGE IS
                    FUNCTION DOBRO (P_VALOR IN NUMBER) RETURN NUMBER;
                END;
                /

                CREATE OR REPLACE PACKAGE BODY {schema}.NOVO_PACKAGE IS
                    FUNCTION DOBRO (P_VALOR IN NUMBER) RETURN NUMBER IS
                    BEGIN
                        RETURN P_VALOR * 2;
                    END;
                END;
                /
                """,
            CatalogKind.Trigger =>
                $"""
                CREATE OR REPLACE TRIGGER {schema}.NOVO_TRIGGER
                BEFORE INSERT OR UPDATE ON {table ?? schema + ".TABELA"}
                FOR EACH ROW
                BEGIN
                    -- A linha nova fica em :NEW, e a antiga, em :OLD.
                    NULL;
                END;
                /
                """,
            _ => null,
        };
    }

    /// <summary>Sem aspas quando dá. O servidor passa para maiúsculas o que vem sem elas.</summary>
    protected override string Quote(string name) =>
        name.Length > 0 && name[0] is >= 'A' and <= 'Z'
            && name.All(c => c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_' or '$' or '#')
            && !OracleDialect.Instance.IsKeyword(name) && !Reserved.Contains(name)
            ? name
            : $"\"{name}\"";

    /// <summary>Reservadas que o editor não destaca.</summary>
    private static readonly HashSet<string> Reserved = new(
        ("ACCESS ADD AUDIT CHECK CLUSTER COLUMN COLUMN_VALUE COMMENT COMPRESS CURRENT DECIMAL EXCLUSIVE FILE FLOAT IDENTIFIED IMMEDIATE " +
         "INCREMENT INITIAL INTEGER LOCK LONG MAXEXTENTS MLSLABEL MODE MODIFY NOAUDIT NOCOMPRESS OF OFFLINE ONLINE OPTION PCTFREE PUBLIC " +
         "RENAME RESOURCE SHARE SIZE SMALLINT SUCCESSFUL SYNONYM TRIGGER UID VALIDATE VARCHAR WHENEVER").Split(' '),
        StringComparer.Ordinal);

    protected override string CreateQuery(CatalogItem folder) => folder.Kind switch
    {
        CatalogKind.Tables =>
            $"""
            SELECT '', table_name, DECODE(temporary, 'Y', 'temporária', DECODE(partitioned, 'YES', 'particionada')), ''
            FROM all_tables
            WHERE owner = {Text(folder.Database)} AND nested = 'NO' AND secondary = 'N' AND dropped = 'NO' AND NVL(iot_type, 'IOT') = 'IOT'
            ORDER BY table_name
            """,
        CatalogKind.Views => $"SELECT '', view_name, '', '' FROM all_views WHERE owner = {Text(folder.Database)} ORDER BY view_name",
        CatalogKind.Procedures => ListObjects(folder, "PROCEDURE"),
        CatalogKind.Functions => ListObjects(folder, "FUNCTION"),
        CatalogKind.Packages => ListObjects(folder, "PACKAGE"),
        CatalogKind.Sequences =>
            $"SELECT '', sequence_name, '', '' FROM all_sequences WHERE sequence_owner = {Text(folder.Database)} ORDER BY sequence_name",
        CatalogKind.Triggers =>
            $"""
            SELECT '', trigger_name, table_name || DECODE(status, 'DISABLED', ', desativada'), ''
            FROM all_triggers WHERE owner = {Text(folder.Database)} ORDER BY trigger_name
            """,
        CatalogKind.TableTriggers =>
            $"""
            SELECT '', trigger_name, DECODE(status, 'DISABLED', 'desativada'), ''
            FROM all_triggers
            WHERE owner = {Text(folder.Database)} AND table_owner = {Text(folder.Database)} AND table_name = {Text(folder.Table!.Name)}
            ORDER BY trigger_name
            """,
        CatalogKind.Columns =>
            $"""
            SELECT '', c.column_name,
                k.marks || c.data_type
                || CASE
                    WHEN c.data_type IN ('VARCHAR2', 'CHAR', 'NVARCHAR2', 'NCHAR') THEN '(' || c.char_length || DECODE(c.char_used, 'C', ' CHAR') || ')'
                    WHEN c.data_type = 'RAW' THEN '(' || c.data_length || ')'
                    WHEN c.data_type IN ('NUMBER', 'FLOAT') AND c.data_precision IS NOT NULL THEN
                        '(' || c.data_precision || CASE WHEN c.data_scale > 0 THEN ',' || c.data_scale END || ')'
                    WHEN c.data_type = 'NUMBER' AND c.data_scale = 0 THEN '(38)'
                END
                || DECODE(c.nullable, 'N', ', não nulo', ', nulo'),
                ''
            FROM all_tab_columns c LEFT JOIN (
                SELECT l.column_name, MAX(DECODE(t.constraint_type, 'P', 'PK, ')) || MAX(DECODE(t.constraint_type, 'R', 'FK, ')) AS marks
                FROM all_constraints t JOIN all_cons_columns l ON l.owner = t.owner AND l.constraint_name = t.constraint_name
                WHERE t.owner = {Text(folder.Database)} AND t.table_name = {Text(folder.Table!.Name)} AND t.constraint_type IN ('P', 'R')
                GROUP BY l.column_name) k ON k.column_name = c.column_name
            WHERE c.owner = {Text(folder.Database)} AND c.table_name = {Text(folder.Table!.Name)} ORDER BY c.column_id
            """,
        CatalogKind.Keys =>
            $"""
            SELECT '', t.constraint_name,
                DECODE(t.constraint_type, 'P', 'PK (', 'U', 'única (', 'FK (')
                || (SELECT LISTAGG(l.column_name, ', ') WITHIN GROUP (ORDER BY l.position) FROM all_cons_columns l
                    WHERE l.owner = t.owner AND l.constraint_name = t.constraint_name)
                || ')' || CASE WHEN r.table_name IS NOT NULL THEN ' -> ' || DECODE(r.owner, t.owner, '', r.owner || '.') || r.table_name END,
                ''
            FROM all_constraints t LEFT JOIN all_constraints r ON r.owner = t.r_owner AND r.constraint_name = t.r_constraint_name
            WHERE t.owner = {Text(folder.Database)} AND t.table_name = {Text(folder.Table!.Name)} AND t.constraint_type IN ('P', 'U', 'R')
            ORDER BY DECODE(t.constraint_type, 'P', 1, 'U', 2, 3), t.constraint_name
            """,
        CatalogKind.Indexes =>
            $"""
            SELECT '', i.index_name,
                DECODE(i.uniqueness, 'UNIQUE', 'único ') || '('
                || (SELECT LISTAGG(c.column_name, ', ') WITHIN GROUP (ORDER BY c.column_position) FROM all_ind_columns c
                    WHERE c.index_owner = i.owner AND c.index_name = i.index_name)
                || ')',
                ''
            FROM all_indexes i
            WHERE i.table_owner = {Text(folder.Database)} AND i.table_name = {Text(folder.Table!.Name)} AND i.index_type <> 'LOB'
            ORDER BY i.index_name
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(folder)),
    };

    protected override string CreateCodeQuery(CatalogItem item) => item.Kind == CatalogKind.View
        ? $"SELECT text FROM all_views WHERE owner = {Text(item.Database)} AND view_name = {Text(item.Name)}"
        : $"""
        SELECT text, type FROM all_source
        WHERE owner = {Text(item.Database)} AND name = {Text(item.Name)} AND type IN ({TypesOf(item.Kind)}) ORDER BY type, line
        """;

    private static string TypesOf(CatalogKind kind) => kind switch
    {
        CatalogKind.Package => "'PACKAGE', 'PACKAGE BODY'",
        CatalogKind.Procedure => "'PROCEDURE'",
        CatalogKind.Function => "'FUNCTION'",
        _ => "'TRIGGER'",
    };

    private static string ListObjects(CatalogItem folder, string type) =>
        $"""
        SELECT '', object_name, DECODE(status, 'INVALID', 'com erro'), ''
        FROM all_objects WHERE owner = {Text(folder.Database)} AND object_type = '{type}' ORDER BY object_name
        """;

    private static string Text(string value) => $"'{value.Replace("'", "''")}'";
}
