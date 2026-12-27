using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Querion.Core.Sql;

namespace Querion.Core.Execution;

/// <summary>
/// Uma conexão e o que é executado nela. Nenhum método espera pelo banco na thread de quem chama.
/// </summary>
internal sealed class DatabaseSession : IDisposable
{
    /// <summary>Tamanho máximo de um valor de texto ou binário, em bytes. O servidor corta o resto.</summary>
    public const int MaximumValueBytes = 1024 * 1024;

    /// <summary>Tempo para o servidor confirmar o cancelamento antes de a conexão ser abandonada.</summary>
    private static readonly TimeSpan CancelGrace = TimeSpan.FromMilliseconds(800);

    /// <summary>Memória máxima dos resultados de uma execução.</summary>
    private const long MaximumBytes = 100L * 1024 * 1024;

    private const int MaximumResults = 100;

    private readonly IDatabaseProvider provider;
    private readonly object gate = new();
    private DbConnection? connection;
    private QueryRun? current;
    private Task changingDatabase = Task.CompletedTask;
    private DateTime lastUse = DateTime.UtcNow;
    private volatile bool disposed;

    private DatabaseSession(
        IDatabaseProvider provider,
        ConnectionSettings settings,
        DbConnection? connection,
        string database,
        IReadOnlyList<string> databases)
    {
        this.provider = provider;
        this.connection = connection;
        Settings = settings;
        Database = database;
        Databases = databases;
    }

    public ConnectionSettings Settings { get; }

    /// <summary>Banco em uso.</summary>
    public string Database { get; private set; }

    /// <summary>Bancos que o usuário pode abrir.</summary>
    public IReadOnlyList<string> Databases { get; }

    /// <summary>Conecta e, se for cancelado, devolve o controle na hora, mesmo sem resposta da rede.</summary>
    public static async Task<DatabaseSession> ConnectAsync(
        IDatabaseProvider provider, ConnectionSettings settings, CancellationToken token)
    {
        var opening = Task.Run(() => OpenSessionAsync(provider, settings, token));
        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (token.Register(() => cancelled.TrySetResult(true)))
        {
            if (await Task.WhenAny(opening, cancelled.Task).ConfigureAwait(false) == opening)
            {
                return await opening.ConfigureAwait(false);
            }
        }

        _ = opening.ContinueWith(
            late =>
            {
                if (late.Status == TaskStatus.RanToCompletion) late.Result.Dispose();
                else _ = late.Exception;
            },
            TaskScheduler.Default);
        throw new OperationCanceledException(token);
    }

    private static async Task<DatabaseSession> OpenSessionAsync(
        IDatabaseProvider provider, ConnectionSettings settings, CancellationToken token)
    {
        var connection = await provider.OpenAsync(settings, settings.Database, _ => { }, token).ConfigureAwait(false);
        IReadOnlyList<string> databases;
        try
        {
            databases = await provider.ListDatabasesAsync(connection, token).ConfigureAwait(false);
        }
        catch (DbException)
        {
            // Sem permissão para listar, ainda dá para consultar o banco atual.
            databases = [connection.Database];
        }

        return new DatabaseSession(provider, settings, connection, connection.Database, databases);
    }

    /// <summary>Outra sessão com os mesmos dados. Só conecta quando executar algo.</summary>
    public DatabaseSession Clone() => new(provider, Settings, null, Database, Databases);

    /// <summary>Fecha a conexão parada há mais tempo que o limite. A próxima execução reconecta.</summary>
    public void CloseIfIdle(TimeSpan limit)
    {
        lock (gate)
        {
            if (current?.Completion.IsCompleted == false || !changingDatabase.IsCompleted) return;
            if (DateTime.UtcNow - lastUse >= limit) CloseConnection();
        }
    }

    /// <summary>
    /// Executa um script. Nesta versão, só aceita SELECT: se houver qualquer outro comando, nada é
    /// enviado ao servidor.
    /// </summary>
    /// <param name="firstLine">Linha do editor em que o script começa, para os erros.</param>
    public QueryRun Start(string script, int firstLine, int rowLimit)
    {
        lock (gate)
        {
            if (current?.Outcome == QueryOutcome.Running) throw new InvalidOperationException("Já existe uma execução em andamento.");

            var run = new QueryRun();
            current = run;
            run.Completion = Task.Run(() => ExecuteAsync(run, script, firstLine, rowLimit));
            return run;
        }
    }

    /// <summary>
    /// Cancela a execução. Se o servidor não confirmar logo, abandona a conexão para liberar a tela;
    /// a próxima execução abre outra.
    /// </summary>
    public async Task StopAsync()
    {
        var run = current;
        if (run is null || run.Outcome != QueryOutcome.Running) return;

        _ = Task.Run(run.Cancel);
        var finished = await Task.WhenAny(run.Completion, Task.Delay(CancelGrace)).ConfigureAwait(false);
        if (finished == run.Completion) return;

        run.Finish(QueryOutcome.Cancelled, "Consulta cancelada. O servidor demorou a responder, então a conexão foi encerrada.");
        CloseConnection();
    }

    public Task ChangeDatabaseAsync(string database, CancellationToken token)
    {
        lock (gate)
        {
            changingDatabase = Task.Run(async () =>
            {
                var open = await EnsureOpenAsync(_ => { }, token).ConfigureAwait(false);
                await provider.ChangeDatabaseAsync(open, database, token).ConfigureAwait(false);
                Database = open.Database;
                lastUse = DateTime.UtcNow;
            });
            return changingDatabase;
        }
    }

    public DatabaseError Describe(Exception error) => provider.Describe(error, Database);

    public void Dispose()
    {
        disposed = true;
        var run = current;
        if (run is not null) _ = Task.Run(run.Cancel);
        CloseConnection();
    }

    private void CloseConnection()
    {
        var closing = Interlocked.Exchange(ref connection, null);

        // Fechar pode esperar pela rede.
        if (closing is not null) _ = Task.Run(closing.Dispose);
    }

    private async Task<DbConnection> EnsureOpenAsync(Action<string> onMessage, CancellationToken token)
    {
        var existing = connection;
        if (existing?.State == ConnectionState.Open) return existing;

        CloseConnection();
        var opened = await provider.OpenAsync(Settings, Database, onMessage, token).ConfigureAwait(false);
        if (disposed || token.IsCancellationRequested)
        {
            // Quem pediu já desistiu. Guardar esta conexão tomaria o lugar de uma mais nova.
            opened.Dispose();
            throw new OperationCanceledException(token);
        }

        connection = opened;
        return opened;
    }

    private async Task ExecuteAsync(QueryRun run, string script, int firstLine, int rowLimit)
    {
        var line = firstLine;
        try
        {
            var batches = BatchSplitter.Split(script);
            if (batches.Count == 0)
            {
                run.Finish(QueryOutcome.Blocked, new QueryProblem("Não há nada para executar", "Escreva um comando no editor e tente de novo."));
                return;
            }

            if (FindForbidden(batches, firstLine) is { } forbidden)
            {
                run.Finish(QueryOutcome.Blocked, forbidden);
                return;
            }

            var open = await EnsureOpenAsync(run.AddMessage, run.Token).ConfigureAwait(false);
            var budget = new ReadBudget(rowLimit);
            foreach (var batch in batches)
            {
                line = firstLine + batch.FirstLine - 1;
                for (var i = 0; i < batch.Repeat; i++)
                {
                    run.Token.ThrowIfCancellationRequested();
                    await ExecuteBatchAsync(run, open, batch.Text, budget).ConfigureAwait(false);
                    if (!budget.IsExhausted) continue;

                    run.Finish(QueryOutcome.Completed, "O resultado ficou grande demais e a leitura parou. O resto do script não foi executado.");
                    return;
                }
            }

            run.Finish(QueryOutcome.Completed);
        }
        catch (Exception) when (run.Token.IsCancellationRequested)
        {
            run.Finish(QueryOutcome.Cancelled, "Consulta cancelada.");
        }
        catch (Exception error)
        {
            var described = Describe(error);
            run.Finish(
                QueryOutcome.Failed,
                new QueryProblem(described.Title, described.Advice, described.Original, line + described.Line - 1));
        }
        finally
        {
            lastUse = DateTime.UtcNow;
        }
    }

    private static QueryProblem? FindForbidden(List<SqlBatch> batches, int firstLine)
    {
        foreach (var batch in batches)
        {
            foreach (var statement in SqlClassifier.Classify(batch.Text))
            {
                if (statement.Kind == SqlStatementKind.Select) continue;

                var line = firstLine + batch.FirstLine - 1 + BatchSplitter.LineAt(batch.Text, statement.Position) - 1;
                return new QueryProblem(
                    $"{statement.Command} não é permitido nesta versão",
                    "Por enquanto, o Querion só executa consultas (SELECT). Nada deste script foi executado.",
                    line: line);
            }
        }

        return null;
    }

    private static async Task ExecuteBatchAsync(QueryRun run, DbConnection connection, string sql, ReadBudget budget)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;

        // Sem tempo limite: quem decide parar é o usuário.
        command.CommandTimeout = 0;

        using var reader = await command.ExecuteReaderAsync(run.Token).ConfigureAwait(false);
        do
        {
            if (reader.FieldCount == 0) continue;

            var result = new ResultSet(ReadColumns(reader));
            run.AddResult(result);
            if (await ReadRowsAsync(run, reader, result, budget).ConfigureAwait(false)) continue;

            // Sem este cancelamento, fechar a leitura esperaria todas as linhas restantes.
            // Atenção na fase 3: ele também interrompe os comandos seguintes do lote.
            command.Cancel();
            return;
        }
        while (await reader.NextResultAsync(run.Token).ConfigureAwait(false));
    }

    /// <returns>Falso quando parou antes do fim por causa de um limite.</returns>
    private static async Task<bool> ReadRowsAsync(QueryRun run, DbDataReader reader, ResultSet result, ReadBudget budget)
    {
        budget.Results++;
        while (await reader.ReadAsync(run.Token).ConfigureAwait(false))
        {
            if (result.RowCount == budget.RowLimit || budget.IsExhausted)
            {
                result.IsPartial = true;
                run.AddMessage(string.Format(
                    CultureInfo.CurrentCulture,
                    "Mostrando as primeiras {0:N0} linhas. A leitura parou aqui, e o que vinha depois neste lote não aparece.",
                    result.RowCount));
                return false;
            }

            var row = new object?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++)
            {
                row[i] = ReadCell(reader, i);
                budget.Bytes += SizeOf(row[i]);
                if (result.HasCutValue || !MayBeCut(row[i])) continue;

                result.HasCutValue = true;
                run.AddMessage("Há valores com mais de 1 MB. Eles foram cortados nesse tamanho.");
            }

            result.Add(row);
        }

        run.AddMessage(string.Format(CultureInfo.CurrentCulture, result.RowCount == 1 ? "1 linha" : "{0:N0} linhas", result.RowCount));
        return true;
    }

    private static ResultColumn[] ReadColumns(DbDataReader reader)
    {
        var columns = new ResultColumn[reader.FieldCount];
        for (var i = 0; i < columns.Length; i++)
        {
            columns[i] = new ResultColumn(reader.GetName(i), reader.GetDataTypeName(i));
        }

        return columns;
    }

    private static object? ReadCell(DbDataReader reader, int column)
    {
        try
        {
            return reader.GetValue(column) is var value && value is DBNull ? null : value;
        }
        catch (OverflowException)
        {
            // O decimal do banco vai até 38 dígitos; o do .NET, até 28.
            return reader.GetProviderSpecificValue(column).ToString();
        }
        catch (Exception error) when (error is FileNotFoundException or FileLoadException or TypeLoadException)
        {
            // Tipos como geography dependem de uma DLL que não vem no Windows.
            return ReadBytes(reader, column);
        }
    }

    private static byte[]? ReadBytes(DbDataReader reader, int column)
    {
        if (reader.IsDBNull(column)) return null;
        var bytes = new byte[reader.GetBytes(column, 0, null, 0, 0)];
        reader.GetBytes(column, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    private static long SizeOf(object? value) => value switch
    {
        string text => text.Length * 2L,
        byte[] bytes => bytes.Length,
        _ => 16,
    };

    /// <summary>Um varchar no limite tem um caractere por byte; um nvarchar, um a cada dois.</summary>
    private static bool MayBeCut(object? value) => value switch
    {
        string text => text.Length is MaximumValueBytes or MaximumValueBytes / 2,
        byte[] bytes => bytes.Length == MaximumValueBytes,
        _ => false,
    };

    private sealed class ReadBudget(int rowLimit)
    {
        public int RowLimit { get; } = rowLimit;

        public long Bytes { get; set; }

        public int Results { get; set; }

        public bool IsExhausted => Bytes >= MaximumBytes || Results > MaximumResults;
    }
}
