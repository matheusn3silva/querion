using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Data.SqlClient;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Querion.Core;
using Querion.Core.Catalog;
using Querion.Core.Execution;
using Querion.Core.Sql;

namespace Querion.SqlServer;

internal sealed class SqlServerProvider : IDatabaseProvider
{
    /// <summary>Níveis de transação para os COMMIT que o programa não enxerga, dentro de uma procedure.</summary>
    private const int SpareLevels = 5;

    /// <summary>Avisos que o servidor envia a cada USE, e que a tela já mostra de outro jeito.</summary>
    private const int DatabaseChanged = 5701;
    private const int LanguageChanged = 5703;

    public DatabaseProduct Product { get; } = new(
        "SQL Server", TSqlDialect.Instance, "conexoes.json", acceptsWindowsAccount: true, "servidor ou servidor,porta");

    public DatabaseCatalog Catalog { get; } = new SqlServerCatalog();

    public async Task<DbConnection> OpenAsync(
        ConnectionSettings settings, string? database, Action<string> onMessage, CancellationToken token)
    {
        var connection = CreateConnection(settings, database ?? settings.Database);
        try
        {
            try
            {
                await connection.OpenAsync(token).ConfigureAwait(false);
            }
            catch (SqlException error)
            {
                error.Data[SqlServerErrors.Opening] = true;
                throw;
            }

            await ExecuteAsync(connection, $"SET TEXTSIZE {DatabaseSession.MaximumValueBytes}", token).ConfigureAwait(false);
            connection.InfoMessage += (_, e) =>
            {
                foreach (SqlError message in e.Errors)
                {
                    if (message.Number is not (DatabaseChanged or LanguageChanged)) onMessage(message.Message);
                }
            };
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public async Task<IReadOnlyList<string>> ListDatabasesAsync(DbConnection connection, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sys.databases WHERE state = 0 AND HAS_DBACCESS(name) = 1 ORDER BY name";
        using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        var names = new List<string>();
        while (await reader.ReadAsync(token).ConfigureAwait(false)) names.Add(reader.GetString(0));
        return names;
    }

    // SqlConnection.ChangeDatabase não tem versão assíncrona nem pode ser cancelado.
    public Task ChangeDatabaseAsync(DbConnection connection, string database, CancellationToken token) =>
        ExecuteAsync(connection, $"USE [{database.Replace("]", "]]")}]", token);

    /// <remarks>
    /// Um COMMIT fecha um nível, e só o último grava. Por isso há um nível para cada COMMIT do script, mesmo que o
    /// BEGIN TRAN dele esteja em um IF que não rode, e mais os de reserva. IMPLICIT_TRANSACTIONS faz com que uma
    /// alteração depois de um ROLLBACK caia em outra transação, em vez de ser gravada direto. NOCOUNT pode ter ficado
    /// ligado por um script anterior e esconderia a quantidade de linhas.
    /// </remarks>
    public Task<TransactionState> BeginTransactionAsync(DbConnection connection, int commits, CancellationToken token) => ReadStateAsync(
        connection,
        $"""
        SET NOCOUNT OFF;
        SET XACT_ABORT ON;
        DECLARE @levels int = {commits + SpareLevels};
        WHILE @levels > 0 BEGIN BEGIN TRAN; SET @levels -= 1; END;
        SET IMPLICIT_TRANSACTIONS ON;
        SELECT @@TRANCOUNT, XACT_STATE(),
            (SELECT MAX(transaction_id) FROM sys.dm_exec_requests WHERE session_id = @@SPID);
        """,
        token);

    // Sem transação aberta, cada comando já vale por si. NOCOUNT pode ter ficado ligado por um script anterior.
    public Task PrepareImmediateAsync(DbConnection connection, CancellationToken token) => ExecuteAsync(connection, "SET NOCOUNT OFF", token);

    // Todo usuário pode ver a própria sessão em sys.dm_exec_requests, sem permissão especial.
    public Task<TransactionState> ReadTransactionAsync(DbConnection connection, CancellationToken token) => ReadStateAsync(
        connection,
        """
        DECLARE @open int, @state int;
        SELECT @open = @@TRANCOUNT, @state = XACT_STATE();
        SET IMPLICIT_TRANSACTIONS OFF;
        SELECT @open, @state,
            (SELECT MAX(transaction_id) FROM sys.dm_exec_requests WHERE session_id = @@SPID);
        """,
        token);

    // Com XACT_ABORT ligado, até um cancelamento no SELECT desfaria a alteração. Ver docs/telas.md.
    public Task PrepareCheckAsync(DbConnection connection, CancellationToken token) =>
        ExecuteAsync(connection, "SET XACT_ABORT OFF", token);

    public async Task<bool> CommitAsync(DbConnection connection, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            WHILE @@TRANCOUNT > 0 COMMIT;
            SET IMPLICIT_TRANSACTIONS OFF;
            SET XACT_ABORT OFF;
            SELECT @@TRANCOUNT;
            """;
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is not 0)
        {
            throw new InvalidOperationException("O servidor não confirmou a gravação.");
        }

        return true;
    }

    public async Task RollbackAsync(DbConnection connection, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            IF @@TRANCOUNT > 0 ROLLBACK;
            SET IMPLICIT_TRANSACTIONS OFF;
            SET XACT_ABORT OFF;
            SELECT @@TRANCOUNT;
            """;

        // Desfazer uma alteração grande demora tanto quanto ela demorou.
        command.CommandTimeout = 0;
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is not 0)
        {
            throw new InvalidOperationException("O servidor não confirmou que desfez.");
        }
    }

    public Task<CodeError?> FindCodeErrorAsync(DbConnection connection, CodeReference code, CancellationToken token) =>
        Task.FromResult<CodeError?>(null);

    public DatabaseError Describe(Exception error, string? database) => SqlServerErrors.Describe(error, database);

    internal static SqlConnection CreateConnection(ConnectionSettings settings, string? database)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = UseCommaBeforePort(settings.Server),
            InitialCatalog = database ?? "",
            IntegratedSecurity = settings.User is null,
            Encrypt = !IsLocalDb(settings.Server),
            TrustServerCertificate = settings.TrustsAnyCertificate,
            Pooling = false,
            ApplicationName = "Querion",
        };

        // A senha vai fora da string de conexão.
        var credential = settings.User is null ? null : new SqlCredential(settings.User, settings.Password);
        return new SqlConnection(builder.ConnectionString, credential);
    }

    /// <summary>
    /// O SQL Server separa a porta com vírgula, mas "servidor:1433" é o costume nos outros programas. Um endereço IPv6
    /// tem mais de um ":" e só leva porta entre colchetes. "tcp:" no começo é o protocolo.
    /// </summary>
    private static string UseCommaBeforePort(string server) =>
        Regex.Replace(server, @"^((?:tcp:)?(?:[^:,;\[\]]+|\[[^\[\]]+\])):([0-9]{1,5})$", "$1,$2", RegexOptions.IgnoreCase);

    /// <summary>
    /// O LocalDB roda dentro do próprio computador, sem passar pela rede, e não aceita criptografia.
    /// É a única exceção.
    /// </summary>
    private static bool IsLocalDb(string server) => server.StartsWith(@"(localdb)\", StringComparison.OrdinalIgnoreCase);

    private static async Task<TransactionState> ReadStateAsync(DbConnection connection, string sql, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
        {
            throw new InvalidOperationException("O servidor não informou a situação da transação.");
        }

        long? id = reader.IsDBNull(2) ? null : reader.GetInt64(2);
        return new TransactionState(reader.GetInt32(0) > 0, Convert.ToInt32(reader.GetValue(1)) < 0, id);
    }

    private static async Task ExecuteAsync(DbConnection connection, string sql, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }
}
