using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Querion.Core;
using Querion.Core.Catalog;
using Querion.Core.Execution;
using Querion.Core.Sql;
using Querion.Oracle.Protocol;
using Querion.Oracle.Sql;

namespace Querion.Oracle;

internal sealed class OracleProvider : IDatabaseProvider
{
    /// <summary>Esquemas que vêm com o Oracle 11. Do 12 em diante, o servidor diz quais são os dele.</summary>
    private const string OwnSchemas =
        "'ANONYMOUS','APPQOSSYS','CTXSYS','DBSNMP','DIP','EXFSYS','FLOWS_FILES','MDDATA','MDSYS','MGMT_VIEW','OLAPSYS','ORACLE_OCM',"
        + "'ORDDATA','ORDPLUGINS','ORDSYS','OUTLN','OWBSYS','OWBSYS_AUDIT','SI_INFORMTN_SCHEMA','SPATIAL_CSW_ADMIN_USR',"
        + "'SPATIAL_WFS_ADMIN_USR','SYS','SYSMAN','SYSTEM','WMSYS','XDB','XS$NULL'";

    public DatabaseProduct Product { get; } = new(
        "Oracle", OracleDialect.Instance, "conexoes-oracle.json", acceptsWindowsAccount: false, "servidor ou servidor:porta")
    {
        DatabaseField = "Serviço",
        DatabaseHint = "por exemplo, ORCL",
        PlaceName = "esquema",
    };

    public DatabaseCatalog Catalog { get; } = new OracleCatalog();

    /// <remarks>
    /// O campo do banco guarda o serviço, que é para onde conectar. O que muda durante o uso é o esquema.
    /// </remarks>
    public async Task<DbConnection> OpenAsync(
        ConnectionSettings settings, string? database, Action<string> onMessage, CancellationToken token) =>
        await OraConnection.OpenAsync(OraOptions.Create(settings), database, onMessage, token).ConfigureAwait(false);

    public async Task<IReadOnlyList<string>> ListDatabasesAsync(DbConnection connection, CancellationToken token)
    {
        const int hasOwnMark = 12;
        var open = (OraConnection)connection;
        using var command = connection.CreateCommand();
        command.CommandText =
            $"""
            SELECT username FROM all_users
            WHERE {(open.Session.ServerVersion >= hasOwnMark ? "oracle_maintained = 'N'" : $"username NOT IN ({OwnSchemas})")}
              OR username = SYS_CONTEXT('USERENV', 'SESSION_USER')
            ORDER BY username
            """;
        using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        var names = new List<string>();
        while (await reader.ReadAsync(token).ConfigureAwait(false)) names.Add(reader.GetString(0));
        return names;
    }

    public Task ChangeDatabaseAsync(DbConnection connection, string database, CancellationToken token) =>
        ((OraConnection)connection).ChangeSchemaAsync(database, token);

    /// <remarks>
    /// No Oracle, a transação só começa na primeira alteração. Aqui ela começa antes, para já ter um número: se ele mudar,
    /// algo no script gravou por conta própria.
    /// </remarks>
    public Task<TransactionState> BeginTransactionAsync(DbConnection connection, int commits, CancellationToken token) => Task.Run(
        () =>
        {
            var open = (OraConnection)connection;
            if (open.Session.HasTransaction) open.Session.Rollback();
            open.Session.Execute("DECLARE n VARCHAR2(200); BEGIN n := DBMS_TRANSACTION.LOCAL_TRANSACTION_ID(TRUE); END;", token);
            open.Guard = OraGuard.Change;
            return ReadState(open, token);
        },
        token);

    public Task PrepareImmediateAsync(DbConnection connection, CancellationToken token) => Task.Run(
        () =>
        {
            var open = (OraConnection)connection;
            if (open.Session.HasTransaction) open.Session.Rollback();
            open.Guard = OraGuard.Immediate;
        },
        token);

    /// <remarks>
    /// Uma regra adiada (DEFERRABLE) só seria conferida ao gravar, e o erro apareceria depois da confirmação. Aqui o
    /// servidor confere antes.
    /// </remarks>
    public Task<TransactionState> ReadTransactionAsync(DbConnection connection, CancellationToken token) => Task.Run(
        () =>
        {
            var open = (OraConnection)connection;
            open.Guard = OraGuard.Change;
            var state = ReadState(open, token);
            if (state.IsOpen) open.Session.Execute("SET CONSTRAINTS ALL IMMEDIATE", token);
            return state;
        },
        token);

    public Task PrepareCheckAsync(DbConnection connection, CancellationToken token)
    {
        ((OraConnection)connection).Guard = OraGuard.Check;
        return Task.CompletedTask;
    }

    public Task<bool> CommitAsync(DbConnection connection, CancellationToken token) => Task.Run(() =>
    {
        var open = (OraConnection)connection;
        try
        {
            open.Session.Commit();
            if (open.Session.HasTransaction) throw new InvalidOperationException("O servidor não confirmou que gravou.");
            return true;
        }
        catch (OraException) when (open.Session is { IsOpen: true, HasTransaction: false })
        {
            // O servidor recusou e continua no ar: ele desfez.
            return false;
        }
        finally
        {
            open.Guard = OraGuard.ReadOnly;
        }
    });

    public Task RollbackAsync(DbConnection connection, CancellationToken token) => Task.Run(() =>
    {
        var open = (OraConnection)connection;
        open.Session.Rollback();
        if (open.Session.HasTransaction) throw new InvalidOperationException("O servidor não confirmou que desfez.");
        open.Guard = OraGuard.ReadOnly;
    });

    public Task<CodeError?> FindCodeErrorAsync(DbConnection connection, CodeReference code, CancellationToken token) => Task.Run(
        () =>
        {
            var open = (OraConnection)connection;
            var text = open.Query(
                $"""
                SELECT found FROM (
                  SELECT line || ' ' || SUBSTR(text, 1, 3000) AS found FROM all_errors
                  WHERE owner = {Quote(code.Schema ?? open.Database)} AND name = {Quote(code.Name)} AND type = {Quote(code.Type)}
                    AND attribute = 'ERROR'
                  ORDER BY sequence)
                WHERE ROWNUM = 1
                """,
                token);
            if (text is null) return null;
            var separator = text.IndexOf(' ');
            var line = int.Parse(text.Substring(0, separator), NumberStyles.None, CultureInfo.InvariantCulture);

            // O servidor esperava outra coisa. Muitas vezes é o comando seguinte, que entrou no código por falta da barra.
            var advice = text.Contains("PLS-00103") ? "Se há outro comando depois deste código, separe os dois com uma linha só com a barra (/)." : "";
            return new CodeError(Math.Max(line, 1), text.Substring(separator + 1).Trim(), advice);
        },
        token);

    public DatabaseError Describe(Exception error, string? database) => OracleErrors.Describe(error, database);

    private static string Quote(string text) => $"'{text.Replace("'", "''")}'";

    private static TransactionState ReadState(OraConnection connection, CancellationToken token)
    {
        var text = connection.Query("SELECT DBMS_TRANSACTION.LOCAL_TRANSACTION_ID FROM dual", token);
        return text is null ? new TransactionState(false, false, null) : new TransactionState(true, false, ToNumber(text));
    }

    /// <summary>"segmento.posição.sequência" em um número só. As duas primeiras partes têm 16 bits, e a última, 32.</summary>
    private static long ToNumber(string text)
    {
        var parts = text.Split('.').Select(part => long.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture)).ToArray();
        return parts.Length == 3
            ? (parts[2] << 32) | ((parts[0] & 0xFFFF) << 16) | (parts[1] & 0xFFFF)
            : throw new FormatException("O servidor informou um número de transação desconhecido.");
    }
}
