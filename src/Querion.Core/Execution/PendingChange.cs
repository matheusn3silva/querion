using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;

namespace Querion.Core.Execution;

/// <summary>Alteração já executada e ainda não gravada, à espera do usuário.</summary>
internal sealed class PendingChange(
    int? rows, bool isMinimum, string? table, string database, bool mayHaveSaved, long? transactionId, TimeSpan limit, string? structure = null)
{
    private readonly Stopwatch clock = Stopwatch.StartNew();

    /// <summary>Linhas alteradas, ou nulo quando o servidor não informou.</summary>
    public int? Rows { get; } = rows;

    /// <summary>A contagem pode estar incompleta, porque uma procedure participou.</summary>
    public bool IsMinimum { get; } = isMinimum;

    /// <summary>Tabela alterada, quando é uma só.</summary>
    public string? Table { get; } = table;

    /// <summary>Banco alterado. Pode ser mais de um, como em "Vendas e Financeiro".</summary>
    public string Database { get; } = database;

    /// <summary>O que muda na estrutura, como "CREATE TABLE dbo.Pedidos", ou nulo quando só mudam dados.</summary>
    public string? Structure { get; } = structure;

    /// <summary>Uma procedure encerrou a transação do programa: parte pode já estar gravada.</summary>
    public bool MayHaveSaved { get; } = mayHaveSaved;

    public long? TransactionId { get; } = transactionId;

    /// <summary>Falso quando o servidor só aceita desfazer.</summary>
    public bool CanConfirm { get; set; } = true;

    /// <summary>Tempo até desfazer sozinho.</summary>
    public TimeSpan Remaining => clock.Elapsed < limit ? limit - clock.Elapsed : TimeSpan.Zero;

    /// <summary>Gravação ou desfazer em andamento, ou nulo.</summary>
    public Task<ChangeEnding>? Ending { get; set; }

    /// <summary>"12 linhas", "pelo menos 12 linhas" ou nulo.</summary>
    public string? DescribeRows()
    {
        if (Rows is not { } count) return null;
        var text = string.Format(CultureInfo.CurrentCulture, count == 1 ? "1 linha" : "{0:N0} linhas", count);
        return IsMinimum ? "pelo menos " + text : text;
    }
}

internal enum ChangeResult
{
    Saved,
    Undone,

    /// <summary>Desfeita porque o prazo acabou.</summary>
    TimedOut,

    /// <summary>A transação deixou de existir antes da decisão.</summary>
    Lost,

    /// <summary>A gravação falhou no meio, e o servidor não respondeu.</summary>
    Unknown,
}

/// <summary>Como uma alteração pendente terminou.</summary>
internal sealed class ChangeEnding
{
    private const string NothingSaved = "Nada foi gravado.";

    private const string PartMayBeSaved =
        "Atenção: parte da alteração pode já ter sido gravada por uma procedure. Confira com um SELECT.";

    public ChangeEnding(ChangeResult result, PendingChange change)
    {
        Result = result;
        var safe = change.MayHaveSaved ? PartMayBeSaved : NothingSaved;
        switch (result)
        {
            case ChangeResult.Saved:
                var place = change.Table is null ? "" : $" em {change.Table}";
                Title = change.Structure is { } structure ? $"Gravado: {structure}"
                    : change is { Rows: not null, IsMinimum: false }
                    ? $"{change.DescribeRows()} {(change.Rows == 1 ? "gravada" : "gravadas")}{place}"
                    : $"Alteração gravada{place}";
                Advice = "";
                break;
            case ChangeResult.Undone:
                Title = "Alteração desfeita";
                Advice = safe;
                break;
            case ChangeResult.TimedOut:
                Title = "O prazo acabou e a alteração foi desfeita";
                Advice = safe + " Uma transação aberta segura as linhas, e o sistema do cliente pode ficar esperando por elas.";
                break;
            case ChangeResult.Lost:
                Title = "A alteração foi desfeita antes da sua decisão";
                Advice = "A conexão caiu ou o servidor encerrou a transação. " + safe;
                break;
            default:
                Title = "Não dá para saber se a alteração foi gravada";
                Advice = "A conexão falhou durante a gravação. Confira com um SELECT antes de executar de novo.";
                break;
        }
    }

    public ChangeResult Result { get; }

    public string Title { get; }

    public string Advice { get; }

    public bool IsProblem => Result is ChangeResult.Lost or ChangeResult.Unknown;
}
