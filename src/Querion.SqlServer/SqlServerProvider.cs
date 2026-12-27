using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Data.SqlClient;
using System.Threading;
using System.Threading.Tasks;
using Querion.Core;
using Querion.Core.Execution;

namespace Querion.SqlServer;

internal sealed class SqlServerProvider : IDatabaseProvider
{
    public async Task<DbConnection> OpenAsync(
        ConnectionSettings settings, string? database, Action<string> onMessage, CancellationToken token)
    {
        var connection = CreateConnection(settings, database);
        try
        {
            connection.InfoMessage += (_, e) => onMessage(e.Message);
            await connection.OpenAsync(token).ConfigureAwait(false);
            await ExecuteAsync(connection, $"SET TEXTSIZE {DatabaseSession.MaximumValueBytes}", token).ConfigureAwait(false);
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

    public DatabaseError Describe(Exception error, string? database) => SqlServerErrors.Describe(error, database);

    internal static SqlConnection CreateConnection(ConnectionSettings settings, string? database)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = settings.Server,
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
    /// O LocalDB roda dentro do próprio computador, sem passar pela rede, e não aceita criptografia.
    /// É a única exceção.
    /// </summary>
    private static bool IsLocalDb(string server) => server.StartsWith(@"(localdb)\", StringComparison.OrdinalIgnoreCase);

    private static async Task ExecuteAsync(DbConnection connection, string sql, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }
}
