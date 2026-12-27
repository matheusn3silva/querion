using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Querion.Core.Execution;

internal enum QueryOutcome
{
    Running,
    Completed,
    Cancelled,
    Failed,

    /// <summary>O script tem um comando não permitido. Nada foi enviado ao servidor.</summary>
    Blocked,
}

/// <summary>
/// Uma execução em andamento ou terminada. Pode ser lida pela tela a qualquer momento.
/// </summary>
internal sealed class QueryRun
{
    private readonly object gate = new();
    private readonly List<ResultSet> results = [];
    private readonly List<string> messages = [];
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly CancellationTokenSource cancellation = new();
    private QueryOutcome outcome;
    private QueryProblem? problem;

    public CancellationToken Token => cancellation.Token;

    /// <summary>Termina quando o servidor não está mais trabalhando nesta execução.</summary>
    public Task Completion { get; set; } = Task.CompletedTask;

    public TimeSpan Elapsed => clock.Elapsed;

    public QueryOutcome Outcome
    {
        get { lock (gate) return outcome; }
    }

    public IReadOnlyList<ResultSet> Results
    {
        get { lock (gate) return results.ToArray(); }
    }

    public IReadOnlyList<string> Messages
    {
        get { lock (gate) return messages.ToArray(); }
    }

    /// <summary>Por que falhou ou foi recusada, ou nulo.</summary>
    public QueryProblem? Problem
    {
        get { lock (gate) return problem; }
    }

    public void AddMessage(string message)
    {
        lock (gate)
        {
            if (outcome == QueryOutcome.Running) messages.Add(message);
        }
    }

    public void AddResult(ResultSet result)
    {
        lock (gate)
        {
            if (outcome == QueryOutcome.Running) results.Add(result);
        }
    }

    /// <summary>Encerra a execução. Só o primeiro encerramento vale.</summary>
    public void Finish(QueryOutcome value, string? message = null) => Finish(value, message, null);

    public void Finish(QueryOutcome value, QueryProblem reason) => Finish(value, null, reason);

    private void Finish(QueryOutcome value, string? message, QueryProblem? reason)
    {
        lock (gate)
        {
            if (outcome != QueryOutcome.Running) return;
            if (message is not null) messages.Add(message);
            problem = reason;
            clock.Stop();
            outcome = value;
        }
    }

    /// <summary>Pede o cancelamento ao servidor. Pode demorar se a rede não responder.</summary>
    public void Cancel() => cancellation.Cancel();
}
