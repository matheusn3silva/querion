using System;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Querion.Core.Sql;

namespace Querion.Core.Execution;

/// <summary>Envia os lotes de um script e lê o que volta.</summary>
internal sealed class ScriptRunner(QueryRun run, DbConnection connection, ScriptPlan plan, int rowLimit)
{
    /// <summary>Memória máxima dos resultados de uma execução.</summary>
    private const long MaximumBytes = 100L * 1024 * 1024;

    private const int MaximumResults = 100;

    /// <summary>
    /// Parar a leitura cancela também os comandos seguintes do lote. Só pode acontecer quando todos são SELECT.
    /// </summary>
    private readonly bool canStopEarly = plan.Mode == ScriptMode.ReadOnly;

    private long bytes;
    private int results;

    /// <summary>Linha do editor em que começa o lote atual.</summary>
    public int CurrentLine { get; private set; } = 1;

    /// <summary>Linhas alteradas, ou nulo se o servidor não informou.</summary>
    public int? AffectedRows { get; private set; }

    private bool IsFull => bytes >= MaximumBytes || results > MaximumResults;

    public async Task RunAsync()
    {
        foreach (var batch in plan.Batches)
        {
            CurrentLine = plan.LineOf(batch);
            for (var i = 0; i < batch.Repeat; i++)
            {
                run.Token.ThrowIfCancellationRequested();
                await RunBatchAsync(batch.Text).ConfigureAwait(false);
                if (!canStopEarly || !IsFull) continue;

                run.AddMessage("O resultado ficou grande demais e a leitura parou. O resto do script não foi executado.");
                return;
            }
        }
    }

    private async Task RunBatchAsync(string sql)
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
            results++;
            if (results <= MaximumResults) run.AddResult(result);
            if (await ReadRowsAsync(reader, result).ConfigureAwait(false)) continue;

            // Sem este cancelamento, fechar a leitura esperaria todas as linhas restantes.
            command.Cancel();
            return;
        }
        while (await reader.NextResultAsync(run.Token).ConfigureAwait(false));

        // A contagem só fica completa com o leitor fechado.
        reader.Close();
        if (reader.RecordsAffected >= 0) AffectedRows = (AffectedRows ?? 0) + reader.RecordsAffected;
    }

    /// <returns>Falso quando parou antes do fim por causa de um limite.</returns>
    private async Task<bool> ReadRowsAsync(DbDataReader reader, ResultSet result)
    {
        while (await reader.ReadAsync(run.Token).ConfigureAwait(false))
        {
            if (result.RowCount == rowLimit || IsFull)
            {
                if (!result.IsPartial)
                {
                    result.IsPartial = true;
                    run.AddMessage(string.Format(
                        CultureInfo.CurrentCulture,
                        canStopEarly
                            ? "Mostrando as primeiras {0:N0} linhas. A leitura parou aqui, e o que vinha depois neste lote não aparece."
                            : "Mostrando as primeiras {0:N0} linhas.",
                        result.RowCount));
                }

                if (canStopEarly) return false;
                continue;
            }

            var row = new object?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++)
            {
                row[i] = ReadCell(reader, i);
                bytes += SizeOf(row[i]);
                if (result.HasCutValue || !(MayBeCut(row[i]) || reader is ICutsValues { HasCutValue: true })) continue;

                result.HasCutValue = true;
                run.AddMessage("Há valores com mais de 1 MB. Eles foram cortados nesse tamanho.");
            }

            result.Add(row);
        }

        if (!result.IsPartial)
        {
            run.AddMessage(string.Format(CultureInfo.CurrentCulture, result.RowCount == 1 ? "1 linha" : "{0:N0} linhas", result.RowCount));
        }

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
        string text => text.Length is DatabaseSession.MaximumValueBytes or DatabaseSession.MaximumValueBytes / 2,
        byte[] bytes => bytes.Length == DatabaseSession.MaximumValueBytes,
        _ => false,
    };
}
