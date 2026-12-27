// As anotações de nulo das classes base mudam entre o .NET Framework e o .NET moderno.
#pragma warning disable CS8764, CS8765

using System;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace Querion.Postgres.Protocol;

/// <summary>A sessão no formato que o resto do programa usa.</summary>
internal sealed class PgConnection(PgSession session, Action<string> onMessage) : DbConnection
{
    public PgSession Session { get; private set; } = session;

    public override string ConnectionString { get; set; } = "";

    public override string Database => Session.Options.Database;

    public override string DataSource => Session.Options.Host;

    public override string ServerVersion => throw new NotSupportedException();

    public override ConnectionState State => Session.IsOpen ? ConnectionState.Open : ConnectionState.Closed;

    /// <summary>
    /// Uma sessão do PostgreSQL não muda de banco. Abre outra e, só se der certo, fecha a atual.
    /// </summary>
    public async Task SwitchDatabaseAsync(string database, CancellationToken token)
    {
        var previous = Session;
        Session = await PgSession.OpenAsync(previous.Options.WithDatabase(database), onMessage, token).ConfigureAwait(false);
        previous.Dispose();
    }

    public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();

    public override void Open() => throw new NotSupportedException();

    public override void Close() => Session.Dispose();

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();

    protected override DbCommand CreateDbCommand() => new PgCommand(this);

    protected override void Dispose(bool disposing)
    {
        if (disposing) Close();
        base.Dispose(disposing);
    }
}

/// <summary>Um comando do usuário. O que ele pode fazer depende de <see cref="PgSession.Guard"/>.</summary>
internal sealed class PgCommand(PgConnection connection) : DbCommand
{
    private PgDataReader? reader;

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
        reader = await PgDataReader.ExecuteAsync(connection.Session, CommandText, cancellationToken).ConfigureAwait(false);
}
