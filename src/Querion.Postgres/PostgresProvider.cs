using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Querion.Core;
using Querion.Core.Catalog;
using Querion.Core.Execution;
using Querion.Core.Sql;
using Querion.Postgres.Protocol;
using Querion.Postgres.Sql;

namespace Querion.Postgres;

internal sealed class PostgresProvider : IDatabaseProvider
{
    public DatabaseProduct Product { get; } = new(
        "PostgreSQL", PostgresDialect.Instance, "conexoes-postgresql.json", acceptsWindowsAccount: false, "servidor ou servidor:porta");

    public DatabaseCatalog Catalog { get; } = new PostgresCatalog();

    public async Task<DbConnection> OpenAsync(
        ConnectionSettings settings, string? database, Action<string> onMessage, CancellationToken token) =>
        new PgConnection(await PgSession.OpenAsync(PgOptions.Create(settings, database ?? settings.Database), onMessage, token).ConfigureAwait(false), onMessage);

    public async Task<IReadOnlyList<string>> ListDatabasesAsync(DbConnection connection, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT datname::text FROM pg_catalog.pg_database
            WHERE datallowconn AND NOT datistemplate AND pg_catalog.has_database_privilege(oid, 'CONNECT')
            ORDER BY datname
            """;
        using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        var names = new List<string>();
        while (await reader.ReadAsync(token).ConfigureAwait(false)) names.Add(reader.GetString(0));
        return names;
    }

    public Task ChangeDatabaseAsync(DbConnection connection, string database, CancellationToken token) =>
        ((PgConnection)connection).SwitchDatabaseAsync(database, token);

    /// <remarks>
    /// Não há níveis de transação, então um COMMIT no script gravaria na hora: o dialeto recusa todos. Dentro de uma
    /// procedure, quem recusa é o servidor.
    /// </remarks>
    public async Task<TransactionState> BeginTransactionAsync(DbConnection connection, int commits, CancellationToken token)
    {
        var session = ((PgConnection)connection).Session;
        await session.ExecuteAsync("BEGIN", token).ConfigureAwait(false);
        session.Guard = PgGuard.Change;
        return Describe(session);
    }

    public Task PrepareImmediateAsync(DbConnection connection, CancellationToken token)
    {
        var session = ((PgConnection)connection).Session;
        session.Guard = PgGuard.Immediate;
        return session.UseStandardTextsAsync(token);
    }

    /// <remarks>
    /// Uma regra adiada (DEFERRABLE) só seria conferida ao gravar, e o erro apareceria depois da confirmação. Aqui o
    /// servidor confere antes. O comando também prova que a conexão continua viva.
    /// </remarks>
    public async Task<TransactionState> ReadTransactionAsync(DbConnection connection, CancellationToken token)
    {
        var session = ((PgConnection)connection).Session;
        session.Guard = PgGuard.Change;
        await session.ExecuteAsync(session.IsTransactionBroken ? "" : "SET CONSTRAINTS ALL IMMEDIATE", token).ConfigureAwait(false);
        return Describe(session);
    }

    public Task PrepareCheckAsync(DbConnection connection, CancellationToken token)
    {
        ((PgConnection)connection).Session.Guard = PgGuard.Check;
        return Task.CompletedTask;
    }

    public async Task<bool> CommitAsync(DbConnection connection, CancellationToken token)
    {
        var session = ((PgConnection)connection).Session;
        try
        {
            // Se a transação tiver um erro, o servidor aceita o COMMIT, desfaz tudo e responde ROLLBACK.
            return await session.ExecuteAsync("COMMIT", token).ConfigureAwait(false) == "COMMIT";
        }
        catch (PgException) when (session is { IsOpen: true, HasTransaction: false })
        {
            // O servidor recusou e continua no ar: ele desfez.
            return false;
        }
        finally
        {
            session.Guard = PgGuard.ReadOnly;
        }
    }

    public async Task RollbackAsync(DbConnection connection, CancellationToken token)
    {
        var session = ((PgConnection)connection).Session;
        if (session.HasTransaction) await session.ExecuteAsync("ROLLBACK", token).ConfigureAwait(false);
        if (session.HasTransaction) throw new InvalidOperationException("O servidor não confirmou que desfez.");
        session.Guard = PgGuard.ReadOnly;
    }

    public Task<CodeError?> FindCodeErrorAsync(DbConnection connection, CodeReference code, CancellationToken token) =>
        Task.FromResult<CodeError?>(null);

    public DatabaseError Describe(Exception error, string? database) => PostgresErrors.Describe(error, database);

    private static TransactionState Describe(PgSession session) =>
        new(session.HasTransaction, session.IsTransactionBroken, session.TransactionNumber);
}
