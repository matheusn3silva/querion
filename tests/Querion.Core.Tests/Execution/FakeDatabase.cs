// As anotações de nulo das classes base mudam entre o .NET Framework e o .NET moderno.
#nullable disable

using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace Querion.Core.Tests.Execution;

/// <summary>Banco de mentira: cada teste decide o que cada comando devolve.</summary>
internal sealed class FakeDatabase : IDatabaseProvider
{
    public Func<string, CancellationToken, Task<DbDataReader>> Execute { get; set; } = (_, _) => Task.FromResult(Table(1));

    /// <summary>Se definido, vale no lugar de Execute e diz em qual conexão o comando chegou.</summary>
    public Func<FakeConnection, string, DbDataReader> ExecuteOn { get; set; }

    /// <summary>Se definido, a conexão falha com este erro.</summary>
    public Exception ConnectionError { get; set; }

    public List<string> Sent { get; } = [];

    public List<FakeConnection> Connections { get; } = [];

    public int Cancels;

    public static DbDataReader Table(int rows, object value = null)
    {
        var table = new DataTable();
        table.Columns.Add("Valor", typeof(object));
        for (var i = 0; i < rows; i++) table.Rows.Add(value ?? i);
        return table.CreateDataReader();
    }

    public Task<DbConnection> OpenAsync(ConnectionSettings settings, string database, Action<string> onMessage, CancellationToken token)
    {
        if (ConnectionError is not null) throw ConnectionError;
        var connection = new FakeConnection(this) { Settings = settings };
        Connections.Add(connection);
        return Task.FromResult<DbConnection>(connection);
    }

    public Task<IReadOnlyList<string>> ListDatabasesAsync(DbConnection connection, CancellationToken token) =>
        Task.FromResult<IReadOnlyList<string>>(["Vendas"]);

    public Task ChangeDatabaseAsync(DbConnection connection, string database, CancellationToken token) => Task.CompletedTask;

    public DatabaseError Describe(Exception error, string database) => new("Erro de teste", "O que fazer", error.Message, line: 2);
}

internal sealed class FakeConnection(FakeDatabase database) : DbConnection
{
    private ConnectionState state = ConnectionState.Open;

    public ConnectionSettings Settings { get; set; }

    public override string ConnectionString { get; set; } = "";

    public override string Database => "Vendas";

    public override string DataSource => "servidor-exemplo";

    public override string ServerVersion => "1";

    public override ConnectionState State => state;

    public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();

    public override void Close() => state = ConnectionState.Closed;

    public override void Open() => throw new NotSupportedException();

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();

    protected override DbCommand CreateDbCommand() => new FakeCommand(database) { Connection = this };

    protected override void Dispose(bool disposing)
    {
        Close();
        base.Dispose(disposing);
    }
}

internal sealed class FakeCommand(FakeDatabase database) : DbCommand
{
    public override string CommandText { get; set; } = "";

    public override int CommandTimeout { get; set; }

    public override CommandType CommandType { get; set; }

    public override bool DesignTimeVisible { get; set; }

    public override UpdateRowSource UpdatedRowSource { get; set; }

    protected override DbConnection DbConnection { get; set; }

    protected override DbParameterCollection DbParameterCollection => throw new NotSupportedException();

    protected override DbTransaction DbTransaction { get; set; }

    public override void Cancel() => Interlocked.Increment(ref database.Cancels);

    public override int ExecuteNonQuery() => throw new NotSupportedException();

    public override object ExecuteScalar() => throw new NotSupportedException();

    public override void Prepare() => throw new NotSupportedException();

    protected override DbParameter CreateDbParameter() => throw new NotSupportedException();

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => throw new NotSupportedException();

    protected override Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken token)
    {
        lock (database.Sent) database.Sent.Add(CommandText.Trim());
        return database.ExecuteOn is { } executeOn
            ? Task.FromResult(executeOn((FakeConnection)DbConnection, CommandText))
            : database.Execute(CommandText, token);
    }
}
