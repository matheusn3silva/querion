using System;
using System.Threading;
using System.Threading.Tasks;
using Querion.Core.Drivers;

namespace Querion.Oracle.Protocol;

/// <summary>Lê a resposta de um comando do usuário. As linhas chegam em grupos, pedidos conforme a leitura avança.</summary>
internal sealed class OraDataReader : DriverReader
{
    private readonly OraConnection connection;
    private readonly OraResult result;
    private CancellationTokenRegistration registration;
    private bool isFinished;

    private OraDataReader(OraConnection connection, OraResult result, CancellationTokenRegistration registration)
    {
        this.connection = connection;
        this.result = result;
        this.registration = registration;
    }

    public override bool HasCutValue => result.HasCutValue;

    public override int FieldCount => result.Columns.Count;

    public override int RecordsAffected => (int)Math.Min(result.RowsAffected, int.MaxValue);

    public override bool IsClosed => isFinished;

    public static async Task<OraDataReader> ExecuteAsync(OraConnection connection, string sql, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var registration = token.Register(connection.Session.RequestCancel);
        try
        {
            var result = await Task.Run(() => connection.Start(sql, token)).ConfigureAwait(false);
            return new OraDataReader(connection, result, registration);
        }
        catch (Exception)
        {
            registration.Dispose();
            await Task.Run(() => RestoreAfterError(connection)).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Entre um grupo de linhas e outro o servidor fica parado, então basta não pedir mais.</summary>
    public override void Stop()
    {
        result.Rows.Clear();
        connection.Session.CloseCursor(result);
    }

    public override async Task<bool> ReadAsync(CancellationToken cancellationToken)
    {
        if (isFinished) return false;
        if (result.Rows.Count == 0)
        {
            try
            {
                await Task.Run(() =>
                {
                    while (result.Rows.Count == 0 && result.HasMore) connection.Session.Fetch(result, cancellationToken);
                }).ConfigureAwait(false);
            }
            catch (Exception)
            {
                isFinished = true;
                registration.Dispose();
                connection.Session.CloseCursor(result);
                await Task.Run(() => RestoreAfterError(connection)).ConfigureAwait(false);
                throw;
            }
        }

        if (result.Rows.Count > 0)
        {
            Row = result.Rows.Dequeue();
            return true;
        }

        isFinished = true;
        registration.Dispose();
        connection.Session.CloseCursor(result);
        await Task.Run(connection.Restore).ConfigureAwait(false);
        return false;
    }

    public override string GetName(int ordinal) => result.Columns[ordinal].Name;

    public override string GetDataTypeName(int ordinal) => OraValues.NameOf(result.Columns[ordinal].Type);

    /// <summary>
    /// Volta ao estado normal sem esconder o erro do comando. Se nem isso der certo, a conexão é fechada, e o servidor
    /// desfaz o que houver.
    /// </summary>
    private static void RestoreAfterError(OraConnection connection)
    {
        try
        {
            connection.Restore();
        }
        catch (Exception)
        {
            connection.Session.Abort();
        }
    }
}
