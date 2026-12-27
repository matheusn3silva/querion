// As anotações de nulo das classes base mudam entre o .NET Framework e o .NET moderno.
#pragma warning disable CS8764, CS8765

using System;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace Querion.Core.Drivers;

/// <summary>
/// Conexão de um driver do próprio projeto, no formato que o resto do programa usa. Só existe o que o programa chama.
/// </summary>
internal abstract class DriverConnection : DbConnection
{
    public override string ConnectionString { get; set; } = "";

    public override string ServerVersion => throw new NotSupportedException();

    /// <summary>Executa um comando do usuário, com a proteção que estiver valendo.</summary>
    public abstract Task<DriverReader> ExecuteAsync(string sql, CancellationToken token);

    public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();

    public override void Open() => throw new NotSupportedException();

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();

    protected override DbCommand CreateDbCommand() => new DriverCommand(this);

    protected override void Dispose(bool disposing)
    {
        if (disposing) Close();
        base.Dispose(disposing);
    }
}

internal sealed class DriverCommand(DriverConnection connection) : DbCommand
{
    private DriverReader? reader;

    public override string CommandText { get; set; } = "";

    /// <summary>Não existe limite: quem decide parar é o usuário.</summary>
    public override int CommandTimeout { get; set; }

    public override CommandType CommandType { get; set; } = CommandType.Text;

    public override bool DesignTimeVisible { get; set; }

    public override UpdateRowSource UpdatedRowSource { get; set; }

    protected override DbConnection? DbConnection
    {
        get => connection;
        set => throw new NotSupportedException();
    }

    protected override DbParameterCollection DbParameterCollection => throw new NotSupportedException();

    protected override DbTransaction? DbTransaction { get; set; }

    public override void Cancel() => reader?.Stop();

    public override void Prepare() => throw new NotSupportedException();

    public override int ExecuteNonQuery() => throw new NotSupportedException();

    public override object? ExecuteScalar() => throw new NotSupportedException();

    protected override DbParameter CreateDbParameter() => throw new NotSupportedException();

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) =>
        ExecuteDbDataReaderAsync(behavior, CancellationToken.None).GetAwaiter().GetResult();

    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken) =>
        reader = await connection.ExecuteAsync(CommandText, cancellationToken).ConfigureAwait(false);
}
