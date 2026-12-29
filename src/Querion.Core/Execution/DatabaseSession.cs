using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Querion.Core.Catalog;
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

    /// <summary>
    /// O mesmo, com alteração pendente. É maior porque abandonar a conexão perde a alteração.
    /// </summary>
    private static readonly TimeSpan PendingCancelGrace = TimeSpan.FromSeconds(10);

    private readonly IDatabaseProvider provider;
    private readonly object gate = new();
    private readonly HashSet<string> settingsInUse = new(StringComparer.Ordinal);
    private readonly HashSet<string> lostSettings = new(StringComparer.Ordinal);
    private DbConnection? connection;
    private QueryRun? current;
    private Task changingDatabase = Task.CompletedTask;
    private DateTime lastUse = DateTime.UtcNow;
    private volatile PendingChange? pending;
    private Timer? undoTimer;
    private bool hasTemporaryTables;

    /// <summary>A execução atual tem comandos que valem na hora.</summary>
    private volatile bool isImmediate;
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

    public DatabaseProduct Product => provider.Product;

    public ConnectionSettings Settings { get; }

    /// <summary>Banco em uso.</summary>
    public string Database { get; private set; }

    /// <summary>Bancos que o usuário pode abrir. Muda quando um script cria ou apaga um banco.</summary>
    public IReadOnlyList<string> Databases { get; private set; }

    /// <summary>Tempo para o usuário decidir antes de a alteração ser desfeita sozinha.</summary>
    public TimeSpan ConfirmationLimit { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Alteração à espera de confirmação, ou nulo.</summary>
    public PendingChange? Pending => pending;

    /// <summary>Como terminou a última alteração pendente.</summary>
    public ChangeEnding? LastEnding { get; private set; }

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
        DatabaseSession? session = null;
        var connection = await provider.OpenAsync(settings, null, message => session?.AddMessage(message), token)
            .ConfigureAwait(false);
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

        session = new DatabaseSession(provider, settings, connection, connection.Database, databases);
        return session;
    }

    /// <summary>Outra sessão com os mesmos dados. Só conecta quando executar algo.</summary>
    /// <param name="database">Banco em que ela começa, ou nulo para o desta.</param>
    public DatabaseSession Clone(string? database = null) => new(provider, Settings, null, database ?? Database, Databases);

    /// <summary>Conexão da árvore de tabelas, com os mesmos dados. Também só conecta quando precisar.</summary>
    public CatalogSession CreateCatalog() => new(provider, Settings);

    /// <summary>
    /// Fecha a conexão parada há mais tempo que o limite. A próxima execução reconecta. Não fecha se isso
    /// perder uma alteração pendente, uma tabela temporária ou um ajuste da conexão.
    /// </summary>
    public void CloseIfIdle(TimeSpan limit)
    {
        lock (gate)
        {
            if (current?.Completion.IsCompleted == false || !changingDatabase.IsCompleted) return;
            if (pending is not null || hasTemporaryTables || settingsInUse.Count > 0) return;
            if (DateTime.UtcNow - lastUse >= limit) CloseConnection();
        }
    }

    /// <summary>
    /// Executa um script. O que altera dados roda em uma transação do programa e fica em
    /// <see cref="Pending"/> até o usuário decidir.
    /// </summary>
    public QueryRun Start(ScriptPlan plan, int rowLimit)
    {
        lock (gate)
        {
            if (current?.Outcome == QueryOutcome.Running) throw new InvalidOperationException("Já existe uma execução em andamento.");

            var run = new QueryRun();
            var change = pending;
            if (FindRefusal(plan, change) is { } refusal)
            {
                run.Finish(QueryOutcome.Blocked, refusal);
                return run;
            }

            current = run;
            isImmediate = plan.Mode == ScriptMode.Immediate;
            run.Completion = Task.Run(() => RunAsync(run, plan, rowLimit, change));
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
        var grace = pending is null && !isImmediate ? CancelGrace : PendingCancelGrace;
        var finished = await Task.WhenAny(run.Completion, Task.Delay(grace)).ConfigureAwait(false);
        if (finished == run.Completion) return;

        lock (gate)
        {
            if (run.Completion.IsCompleted) return;
            if (isImmediate)
            {
                run.Finish(QueryOutcome.Cancelled, new QueryNote(
                    "Não dá para saber como o comando terminou",
                    "O servidor demorou a responder ao cancelamento, então a conexão foi encerrada. Confira como ficou antes de executar de novo."));
            }
            else
            {
                run.Finish(QueryOutcome.Cancelled, "Consulta cancelada. O servidor demorou a responder, então a conexão foi encerrada.");
            }

            LosePending();
            CloseConnection();
        }
    }

    /// <summary>Grava a alteração pendente.</summary>
    public Task<ChangeEnding> ConfirmAsync() => EndAsync(ChangeResult.Saved);

    /// <summary>Desfaz a alteração pendente.</summary>
    public Task<ChangeEnding> UndoAsync() => EndAsync(ChangeResult.Undone);

    public Task ChangeDatabaseAsync(string database, CancellationToken token)
    {
        lock (gate)
        {
            if (pending is not null) throw new InvalidOperationException("Há uma alteração à espera de confirmação.");
            changingDatabase = Task.Run(async () =>
            {
                var open = await EnsureOpenAsync(token).ConfigureAwait(false);
                await provider.ChangeDatabaseAsync(open, database, token).ConfigureAwait(false);
                lock (gate)
                {
                    settingsInUse.Clear();
                    lostSettings.Clear();
                }

                Database = open.Database;
                lastUse = DateTime.UtcNow;
            });
            return changingDatabase;
        }
    }

    public DatabaseError Describe(Exception error) => provider.Describe(error, Database);

    /// <summary>Fecha a conexão. O servidor desfaz o que não foi gravado.</summary>
    public void Dispose()
    {
        disposed = true;
        undoTimer?.Dispose();
        var run = current;
        if (run is not null) _ = Task.Run(run.Cancel);
        CloseConnection();
    }

    private void CloseConnection()
    {
        var closing = Interlocked.Exchange(ref connection, null);
        hasTemporaryTables = false;
        lock (gate)
        {
            lostSettings.UnionWith(settingsInUse);
            settingsInUse.Clear();
        }

        // Fechar pode esperar pela rede.
        if (closing is not null) _ = Task.Run(closing.Dispose);
    }

    /// <summary>A conexão dura mais que uma execução. O aviso do servidor é da execução atual.</summary>
    private void AddMessage(string message) => current?.AddMessage(message);

    private async Task<DbConnection> EnsureOpenAsync(CancellationToken token)
    {
        var existing = connection;
        if (existing?.State == ConnectionState.Open) return existing;

        CloseConnection();
        var opened = await provider.OpenAsync(Settings, Database, AddMessage, token).ConfigureAwait(false);
        if (disposed || token.IsCancellationRequested)
        {
            // Quem pediu já desistiu. Guardar esta conexão tomaria o lugar de uma mais nova.
            opened.Dispose();
            throw new OperationCanceledException(token);
        }

        connection = opened;
        return opened;
    }

    /// <summary>
    /// Um ajuste que se perdeu porque a conexão caiu, ou nulo. Na conexão nova, o mesmo nome pode ser de outra tabela, e a
    /// mesma data pode ser outro dia, então o primeiro script não roda.
    /// </summary>
    private async Task<string?> FindLostSettingAsync(QueryRun run, ScriptPlan plan)
    {
        await EnsureOpenAsync(run.Token).ConfigureAwait(false);
        lock (gate)
        {
            lostSettings.ExceptWith(plan.SessionSettings);
            var lost = lostSettings.Count == 0 ? null : string.Join(" e o ", lostSettings);
            lostSettings.Clear();
            return lost;
        }
    }

    private void RememberSettings(ScriptPlan plan)
    {
        if (plan.UsesTemporary) hasTemporaryTables = true;
        lock (gate) settingsInUse.UnionWith(plan.SessionSettings);
    }

    /// <summary>Um USE no script troca o banco e não é desfeito com a transação.</summary>
    private void UpdateDatabase(DbConnection open)
    {
        if (open.State == ConnectionState.Open) Database = open.Database;
    }

    private static QueryNote? FindRefusal(ScriptPlan plan, PendingChange? change)
    {
        if (plan.Problem is { } problem) return problem;
        if (change?.Ending is not null)
        {
            return new QueryNote("A alteração está sendo encerrada", "Espere terminar e execute de novo.");
        }

        if (change is not null && (plan.Mode != ScriptMode.ReadOnly || plan.ChangesDatabase))
        {
            return new QueryNote(
                "Há uma alteração à espera da sua decisão",
                "Confirme ou desfaça a alteração antes. Para conferir, selecione só o SELECT.");
        }

        return plan.IsAuthorized ? null : new QueryNote("O script não foi executado", "Ele precisa da sua autorização.");
    }

    private async Task RunAsync(QueryRun run, ScriptPlan plan, int rowLimit, PendingChange? change)
    {
        try
        {
            if (change is not null) await CheckAsync(run, plan, rowLimit, change).ConfigureAwait(false);
            else if (await FindLostSettingAsync(run, plan).ConfigureAwait(false) is { } lost) run.Finish(QueryOutcome.Blocked, DescribeLost(lost));
            else if (plan.Mode == ScriptMode.Transaction) await ChangeAsync(run, plan, rowLimit).ConfigureAwait(false);
            else if (plan.Mode == ScriptMode.Immediate) await ApplyAsync(run, plan, rowLimit).ConfigureAwait(false);
            else await ReadAsync(run, plan, rowLimit).ConfigureAwait(false);
        }
        catch (Exception) when (run.Token.IsCancellationRequested)
        {
            run.Finish(QueryOutcome.Cancelled, "Consulta cancelada.");
        }
        catch (Exception error)
        {
            run.Finish(QueryOutcome.Failed, Explain(error, 1));
        }
        finally
        {
            lastUse = DateTime.UtcNow;
        }
    }

    private async Task ReadAsync(QueryRun run, ScriptPlan plan, int rowLimit)
    {
        var open = await EnsureOpenAsync(run.Token).ConfigureAwait(false);
        RememberSettings(plan);
        var runner = new ScriptRunner(run, open, plan, rowLimit);
        Exception? failure = null;
        try
        {
            await runner.RunAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }

        // Antes de avisar que terminou, para a tela já mostrar o banco certo.
        UpdateDatabase(open);
        if (failure is null) run.Finish(QueryOutcome.Completed);
        else if (run.Token.IsCancellationRequested) run.Finish(QueryOutcome.Cancelled, "Consulta cancelada.");
        else run.Finish(QueryOutcome.Failed, ExplainRead(failure, runner.CurrentLine, "Você pode executar com confirmação, como em um UPDATE.", offersChange: true));
    }

    /// <summary>
    /// Executa o que não pode ser desfeito, como apagar um banco. Não há transação nem confirmação depois: o usuário já leu o
    /// aviso e autorizou antes.
    /// </summary>
    private async Task ApplyAsync(QueryRun run, ScriptPlan plan, int rowLimit)
    {
        var open = await EnsureOpenAsync(run.Token).ConfigureAwait(false);
        RememberSettings(plan);
        var runner = new ScriptRunner(run, open, plan, rowLimit);
        Exception? failure = null;
        QueryNote? problem = null;
        try
        {
            await provider.PrepareImmediateAsync(open, run.Token).ConfigureAwait(false);
            await runner.RunAsync().ConfigureAwait(false);
            problem = await FindCodeErrorAsync(open, plan).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }

        // Não há o que desfazer. Isto só devolve a conexão ao estado em que um SELECT não altera nada.
        await RollbackOrCloseAsync(open).ConfigureAwait(false);
        if (plan.ChangesServer) await RefreshDatabasesAsync(open).ConfigureAwait(false);
        UpdateDatabase(open);
        if (failure is null)
        {
            run.Finish(QueryOutcome.Completed, problem ?? new QueryNote($"Executado: {plan.DescribeStructure()}", "Já está valendo.", isProblem: false));
        }
        else if (run.Token.IsCancellationRequested)
        {
            run.Finish(QueryOutcome.Cancelled, new QueryNote(
                "Execução cancelada", "O que o servidor já tinha terminado continua valendo. Confira como ficou antes de executar de novo."));
        }
        else
        {
            var reason = Explain(failure, runner.CurrentLine, plan);
            var before = plan.Permanent.Count > 1 ? " Os comandos deste script que vieram antes do erro já estão valendo." : "";
            run.Finish(QueryOutcome.Failed, new QueryNote(reason.Title, reason.Advice + before, reason.Original, reason.Line));
        }
    }

    /// <summary>O Oracle guarda uma procedure com erro e só avisa quem pergunta.</summary>
    private async Task<QueryNote?> FindCodeErrorAsync(DbConnection open, ScriptPlan plan)
    {
        foreach (var created in plan.CreatedCode)
        {
            CodeError? error;
            try
            {
                using var limit = new CancellationTokenSource(PendingCancelGrace);
                error = await provider.FindCodeErrorAsync(open, created.Code, limit.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // O comando do usuário terminou bem. Só não deu para conferir.
                return null;
            }

            if (error is null) continue;
            return new QueryNote(
                $"O código de {created.Code.Name} tem um erro",
                $"O servidor guardou {created.Code.Type} {created.Code.Name} assim mesmo, e quem usar vai receber um erro. Corrija e execute de novo. {error.Advice}".Trim(),
                error.Text,
                created.Line + error.Line - 1);
        }

        return null;
    }

    private async Task RefreshDatabasesAsync(DbConnection open)
    {
        try
        {
            using var limit = new CancellationTokenSource(PendingCancelGrace);
            Databases = await provider.ListDatabasesAsync(open, limit.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A lista antiga continua na tela. O comando do usuário não falhou por isso.
        }
    }

    /// <summary>Executa a alteração na transação do programa e deixa a decisão para o usuário.</summary>
    private async Task ChangeAsync(QueryRun run, ScriptPlan plan, int rowLimit)
    {
        var open = await EnsureOpenAsync(run.Token).ConfigureAwait(false);
        RememberSettings(plan);
        var runner = new ScriptRunner(run, open, plan, rowLimit);
        var place = plan.DescribeDatabases(Database);
        TransactionState started;
        TransactionState ended;
        bool changedNothing;
        try
        {
            started = await provider.BeginTransactionAsync(open, plan.Commits, run.Token).ConfigureAwait(false);
            await runner.RunAsync().ConfigureAwait(false);
            ended = await provider.ReadTransactionAsync(open, run.Token).ConfigureAwait(false);
            run.Token.ThrowIfCancellationRequested();

            // Uma procedure pode alterar algo sem informar a contagem.
            changedNothing = plan.CountsEveryRow && runner.AffectedRows == 0 && ended.Id == started.Id;
            if (!ended.IsOpen || changedNothing) await provider.RollbackAsync(open, CancellationToken.None).ConfigureAwait(false);
            UpdateDatabase(open);
        }
        catch (Exception error)
        {
            await RollbackOrCloseAsync(open).ConfigureAwait(false);
            UpdateDatabase(open);
            var safe = plan.MayCommitAlone
                ? "O Querion desfez o que ainda dava, mas uma procedure pode ter gravado algo antes. Confira com um SELECT."
                : "A alteração foi desfeita. Nada foi gravado.";
            if (run.Token.IsCancellationRequested)
            {
                run.Finish(QueryOutcome.Cancelled, new QueryNote("Execução cancelada", safe, isProblem: plan.MayCommitAlone));
                return;
            }

            var reason = Explain(error, runner.CurrentLine, plan);
            run.Finish(QueryOutcome.Failed, new QueryNote(reason.Title, $"{reason.Advice} {safe}".Trim(), reason.Original, reason.Line)
            {
                Offer = plan.CanRunWithoutTransaction && Describe(error).Kind == DatabaseErrorKind.RefusesTransaction
                    ? RetryOffer.WithoutTransaction
                    : RetryOffer.None,
            });
            return;
        }

        if (!ended.IsOpen)
        {
            run.Finish(QueryOutcome.Completed, DescribeClosedTransaction(plan));
            return;
        }

        if (changedNothing)
        {
            run.Finish(QueryOutcome.Completed, new QueryNote("Nenhuma linha foi alterada", "Não há nada para confirmar.", isProblem: false));
            return;
        }

        var rows = plan.CountsEveryRow || runner.AffectedRows > 0 ? runner.AffectedRows : null;
        var change = new PendingChange(
            rows, !plan.CountsEveryRow, plan.Table, place, ended.Id != started.Id, ended.Id, ConfirmationLimit, plan.DescribeStructure())
        {
            CanConfirm = !ended.IsDoomed,
        };
        lock (gate)
        {
            if (disposed || !ReferenceEquals(connection, open)) return;
            pending = change;
            undoTimer = new Timer(_ => _ = EndAsync(ChangeResult.TimedOut), null, ConfirmationLimit, Timeout.InfiniteTimeSpan);
        }

        run.Finish(QueryOutcome.Completed, DescribePending(change));
    }

    /// <summary>SELECT de conferência, dentro da transação que ainda espera a decisão.</summary>
    private async Task CheckAsync(QueryRun run, ScriptPlan plan, int rowLimit, PendingChange change)
    {
        Exception? failure = null;
        TransactionState? state = null;
        var line = 1;
        var open = connection;
        if (open?.State == ConnectionState.Open)
        {
            var runner = new ScriptRunner(run, open, plan, rowLimit);
            try
            {
                await provider.PrepareCheckAsync(open, run.Token).ConfigureAwait(false);
                await runner.RunAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                failure = error;
                line = runner.CurrentLine;
            }

            state = await TryReadTransactionAsync(open).ConfigureAwait(false);
        }

        // Um erro no SELECT pode desfazer a alteração sem ninguém pedir. Por isso, confere sempre.
        if (state is not { IsOpen: true } alive || alive.Id != change.TransactionId)
        {
            lock (gate)
            {
                if (ReferenceEquals(pending, change)) LosePending();
            }

            var reason = failure is null ? null : Describe(failure).Original;
            run.Finish(
                QueryOutcome.Failed,
                new QueryNote("A consulta falhou e o servidor desfez a alteração", new ChangeEnding(ChangeResult.Lost, change).Advice, reason));
            return;
        }

        if (alive.IsDoomed) change.CanConfirm = false;
        if (run.Token.IsCancellationRequested) run.Finish(QueryOutcome.Cancelled, "Consulta cancelada. A alteração continua à espera da sua decisão.");
        else if (failure is not null) run.Finish(QueryOutcome.Failed, ExplainRead(failure, line, "Confirme ou desfaça a alteração pendente antes.", offersChange: false));
        else run.Finish(QueryOutcome.Completed);
    }

    /// <summary>Encerra a alteração pendente. Só o primeiro pedido vale; os outros recebem a mesma resposta.</summary>
    private Task<ChangeEnding> EndAsync(ChangeResult wanted)
    {
        lock (gate)
        {
            if (pending is not { } change)
            {
                return LastEnding is { } last
                    ? Task.FromResult(last)
                    : throw new InvalidOperationException("Não há alteração à espera de confirmação.");
            }

            return change.Ending ??= Task.Run(() => EndAsync(change, wanted));
        }
    }

    private async Task<ChangeEnding> EndAsync(PendingChange change, ChangeResult wanted)
    {
        // O SELECT de conferência usa a mesma conexão. Se ele não parar, a conexão é abandonada.
        await StopAsync().ConfigureAwait(false);
        lock (gate)
        {
            if (!ReferenceEquals(pending, change)) return LastEnding!;
        }

        var result = ChangeResult.Lost;
        var open = connection;
        if (open?.State == ConnectionState.Open)
        {
            if (wanted == ChangeResult.Saved)
            {
                result = await SaveAsync(open, change).ConfigureAwait(false);
                if (result == ChangeResult.Saved && change.Structure is not null) await RefreshDatabasesAsync(open).ConfigureAwait(false);
            }
            else
            {
                await RollbackOrCloseAsync(open).ConfigureAwait(false);
                result = wanted;
            }
        }

        lock (gate)
        {
            lastUse = DateTime.UtcNow;
            return ReferenceEquals(pending, change) ? ClosePending(change, result) : LastEnding!;
        }
    }

    private async Task<ChangeResult> SaveAsync(DbConnection open, PendingChange change)
    {
        // Confirma que a transação ainda é a mesma que o usuário viu.
        if (await TryReadTransactionAsync(open).ConfigureAwait(false) is not { } state)
        {
            CloseConnection();
            return ChangeResult.Lost;
        }

        if (!state.IsOpen || state.Id != change.TransactionId || state.IsDoomed)
        {
            await RollbackOrCloseAsync(open).ConfigureAwait(false);
            return state.IsDoomed ? ChangeResult.Undone : ChangeResult.Lost;
        }

        try
        {
            return await provider.CommitAsync(open, CancellationToken.None).ConfigureAwait(false) ? ChangeResult.Saved : ChangeResult.Lost;
        }
        catch (Exception)
        {
            CloseConnection();
            return ChangeResult.Unknown;
        }
    }

    private async Task<TransactionState?> TryReadTransactionAsync(DbConnection open)
    {
        try
        {
            using var timeout = new CancellationTokenSource(PendingCancelGrace);
            return await provider.ReadTransactionAsync(open, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Desfaz. Se não conseguir, fecha a conexão, e o servidor desfaz por conta própria.</summary>
    private async Task RollbackOrCloseAsync(DbConnection open)
    {
        try
        {
            await provider.RollbackAsync(open, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            if (ReferenceEquals(connection, open)) CloseConnection();
        }
    }

    private void LosePending()
    {
        if (pending is { } change) ClosePending(change, ChangeResult.Lost);
    }

    private ChangeEnding ClosePending(PendingChange change, ChangeResult result)
    {
        var ending = new ChangeEnding(result, change);
        LastEnding = ending;
        pending = null;
        undoTimer?.Dispose();
        undoTimer = null;
        return ending;
    }

    private static QueryNote DescribePending(PendingChange change)
    {
        var place = change.Table is null ? "" : $" em {change.Table}";
        var rows = change.DescribeRows();
        var title = change.Structure is { } structure
            ? $"Executado, e ainda não gravado: {structure}"
            : rows is null
            ? "Executado, e ainda não gravado"
            : $"{char.ToUpper(rows[0], CultureInfo.CurrentCulture)}{rows.Substring(1)} {(change.Rows == 1 ? "alterada" : "alteradas")}{place}";
        var advice =
            "Para conferir, escreva um SELECT, selecione só ele e execute. Enquanto você não decide, o sistema do cliente pode ficar "
            + (change.Structure is null ? "esperando por essas linhas." : "esperando por isso.");
        return change.MayHaveSaved
            ? new QueryNote(title, "Atenção: uma procedure encerrou a transação, e parte da alteração pode já ter sido gravada. " + advice)
            : new QueryNote(title, advice, isProblem: false);
    }

    private static QueryNote DescribeLost(string settings) => new(
        $"O {settings} não vale mais",
        "A conexão caiu e foi refeita, e o servidor voltou ao padrão dele. Execute esse comando de novo antes de continuar. "
            + "Nada deste script foi executado.");

    private static QueryNote DescribeClosedTransaction(ScriptPlan plan) => plan is { RollsBack: true, IsPredictable: true }
        ? new QueryNote("O script desfez a própria alteração", "Ele tem um ROLLBACK. Nada foi gravado.", isProblem: false)
        : new QueryNote(
            "Os dados podem já ter sido gravados",
            "O script encerrou a transação antes da sua confirmação, então não dá mais para desfazer por aqui. Confira com um SELECT.");

    /// <summary>Explica um erro em uma consulta. Se ela tentou alterar dados, diz o que dá para fazer.</summary>
    private QueryNote ExplainRead(Exception error, int firstLine, string whatToDo, bool offersChange)
    {
        var note = Explain(error, firstLine);
        return Describe(error).Kind != DatabaseErrorKind.NeedsWriting
            ? note
            : new QueryNote(
                "Esta consulta altera dados",
                "Ela chama uma função que grava, ou bloqueia linhas com FOR UPDATE, e o servidor recusou. Nada foi alterado. " + whatToDo,
                note.Original,
                note.Line)
            {
                Offer = offersChange ? RetryOffer.AsChange : RetryOffer.None,
            };
    }

    /// <param name="plan">Script em execução. Sem ele, um erro dentro de uma procedure não aponta para linha nenhuma.</param>
    private QueryNote Explain(Exception error, int firstLine, ScriptPlan? plan = null)
    {
        var described = Describe(error);
        var isInScript = described.CodeName is not { } code || plan?.Defines(code, firstLine) == true;
        return new QueryNote(described.Title, described.Advice, described.Original, isInScript ? firstLine + described.Line - 1 : null);
    }
}
