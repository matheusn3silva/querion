using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace Querion.Core.Catalog;

/// <summary>
/// Conexão só para a árvore, aberta na primeira pasta que o usuário abre. É separada da consulta para que uma não espere
/// pela outra e para a árvore nunca entrar em uma transação do usuário.
/// </summary>
internal sealed class CatalogSession(IDatabaseProvider provider, ConnectionSettings settings) : IDisposable
{
    /// <summary>Tempo para o servidor responder. Uma lista de nomes não deveria demorar.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim turn = new(1, 1);
    private readonly CancellationTokenSource closing = new();
    private DbConnection? connection;
    private DateTime lastUse = DateTime.UtcNow;

    public DatabaseProduct Product => provider.Product;

    public DatabaseCatalog Catalog => provider.Catalog;

    public Task<IReadOnlyList<string>> ListDatabasesAsync(string database) =>
        UseAsync(database, provider.ListDatabasesAsync);

    public Task<IReadOnlyList<CatalogItem>> ListAsync(CatalogItem folder) =>
        UseAsync(folder.Database, (open, token) => Catalog.ListAsync(open, folder, token));

    public Task<string?> ReadCodeAsync(CatalogItem item) =>
        UseAsync(item.Database, (open, token) => Catalog.ReadCodeAsync(open, item, token));

    public DatabaseError Describe(Exception error, string database) => error is TimeoutException
        ? new DatabaseError("O servidor demorou a responder", "Tente de novo daqui a pouco.", error.Message)
        : provider.Describe(error, database);

    /// <summary>Fecha a conexão parada há mais tempo que o limite. A próxima pasta reconecta.</summary>
    public void CloseIfIdle(TimeSpan limit)
    {
        if (DateTime.UtcNow - lastUse < limit || !turn.Wait(0)) return;
        try
        {
            CloseConnection();
        }
        finally
        {
            turn.Release();
        }
    }

    /// <summary>Fecha a conexão e espera o servidor saber disso. Um banco com alguém conectado não pode ser apagado.</summary>
    public async Task CloseAsync()
    {
        await turn.WaitAsync(closing.Token).ConfigureAwait(false);
        try
        {
            if (Interlocked.Exchange(ref connection, null) is { } old) await Task.Run(old.Dispose).ConfigureAwait(false);
        }
        finally
        {
            turn.Release();
        }
    }

    public void Dispose()
    {
        closing.Cancel();
        CloseConnection();
    }

    private Task<T> UseAsync<T>(string database, Func<DbConnection, CancellationToken, Task<T>> action) => Task.Run(async () =>
    {
        await turn.WaitAsync(closing.Token).ConfigureAwait(false);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        limit.CancelAfter(Limit);
        try
        {
            var isReused = connection?.State == ConnectionState.Open;
            try
            {
                return await RunAsync().ConfigureAwait(false);
            }
            catch (Exception) when (isReused && connection?.State != ConnectionState.Open && !limit.IsCancellationRequested)
            {
                // A conexão guardada tinha caído. Só há leitura aqui, então repetir não muda nada no servidor.
                return await RunAsync().ConfigureAwait(false);
            }
        }
        catch (Exception) when (limit.IsCancellationRequested)
        {
            CloseConnection();
            closing.Token.ThrowIfCancellationRequested();
            throw new TimeoutException($"O servidor não respondeu em {Limit.TotalSeconds:0} segundos.");
        }
        finally
        {
            lastUse = DateTime.UtcNow;
            turn.Release();
        }

        async Task<T> RunAsync()
        {
            var open = connection;
            if (open?.State != ConnectionState.Open)
            {
                CloseConnection();
                open = await provider.OpenAsync(settings, database, _ => { }, limit.Token).ConfigureAwait(false);
                connection = open;
                closing.Token.ThrowIfCancellationRequested();
            }
            else if (open.Database != database)
            {
                await provider.ChangeDatabaseAsync(open, database, limit.Token).ConfigureAwait(false);
            }

            return await action(open, limit.Token).ConfigureAwait(false);
        }
    });

    private void CloseConnection()
    {
        // Fechar pode esperar pela rede.
        if (Interlocked.Exchange(ref connection, null) is { } old) _ = Task.Run(old.Dispose);
    }
}
