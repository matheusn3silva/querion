// As anotações de nulo das classes base mudam entre o .NET Framework e o .NET moderno.
#nullable disable

using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

using Querion.Core.Catalog;
using Querion.Core.Execution;
using Querion.Core.Sql;

namespace Querion.Core.Tests.Execution;

/// <summary>Banco de mentira: cada teste decide o que cada comando devolve.</summary>
internal sealed class FakeDatabase : IDatabaseProvider
{
    public DatabaseProduct Product { get; set; } = new("SQL Server", TSqlDialect.Instance, "conexoes.json", acceptsWindowsAccount: true);

    public DatabaseCatalog Catalog { get; set; } = new FakeCatalog();

    public Func<string, CancellationToken, Task<DbDataReader>> Execute { get; set; } = (_, _) => Task.FromResult(Table(1));

    /// <summary>Se definido, vale no lugar de Execute e diz em qual conexão o comando chegou.</summary>
    public Func<FakeConnection, string, DbDataReader> ExecuteOn { get; set; }

    /// <summary>Se definido, a conexão falha com este erro.</summary>
    public Exception ConnectionError { get; set; }

    public List<string> Sent { get; } = [];

    public List<FakeConnection> Connections { get; } = [];

    public int Cancels;

    public IReadOnlyList<string> Databases { get; set; } = ["Vendas"];

    /// <summary>Tipo do erro que <see cref="Describe"/> informa.</summary>
    public DatabaseErrorKind ErrorKind { get; set; }

    /// <summary>Se definido, a confirmação falha com este erro.</summary>
    public Exception CommitError { get; set; }

    /// <summary>O servidor responde que não gravou.</summary>
    public bool IsCommitRefused { get; set; }

    /// <summary>Se definido, desfazer falha com este erro.</summary>
    public Exception RollbackError { get; set; }

    public static DbDataReader Table(int rows, object value = null)
    {
        var table = new DataTable();
        table.Columns.Add("Valor", typeof(object));
        for (var i = 0; i < rows; i++) table.Rows.Add(value ?? i);
        return table.CreateDataReader();
    }

    /// <summary>Envia um aviso do servidor pela conexão mais nova, como um PRINT.</summary>
    public Action<string> SendMessage { get; private set; }

    public Task<DbConnection> OpenAsync(ConnectionSettings settings, string database, Action<string> onMessage, CancellationToken token)
    {
        if (ConnectionError is not null) throw ConnectionError;
        SendMessage = onMessage;
        var connection = new FakeConnection(this) { Settings = settings };
        Connections.Add(connection);
        return Task.FromResult<DbConnection>(connection);
    }

    public Task<IReadOnlyList<string>> ListDatabasesAsync(DbConnection connection, CancellationToken token) =>
        Task.FromResult(Databases);

    public Task ChangeDatabaseAsync(DbConnection connection, string database, CancellationToken token) => Task.CompletedTask;

    public Task<TransactionState> BeginTransactionAsync(DbConnection connection, int commits, CancellationToken token)
    {
        var fake = Log(connection, "[ABRE]");
        fake.TransactionId = ++lastTransaction;
        fake.HasTransaction = true;
        return Task.FromResult(fake.Transaction);
    }

    public Task PrepareImmediateAsync(DbConnection connection, CancellationToken token)
    {
        Log(connection, "[NA HORA]");
        return Task.CompletedTask;
    }

    /// <summary>Erro que o servidor diz ter achado em um código recém-criado, ou nulo.</summary>
    public CodeError CodeError { get; set; }

    public Task<CodeError> FindCodeErrorAsync(DbConnection connection, CodeReference code, CancellationToken token) => Task.FromResult(CodeError);

    public Task<TransactionState> ReadTransactionAsync(DbConnection connection, CancellationToken token)
    {
        var fake = (FakeConnection)connection;
        return connection.State == ConnectionState.Open
            ? Task.FromResult(fake.Transaction)
            : throw new InvalidOperationException("A conexão caiu.");
    }

    public Task PrepareCheckAsync(DbConnection connection, CancellationToken token)
    {
        Log(connection, "[CONFERE]");
        return Task.CompletedTask;
    }

    public Task<bool> CommitAsync(DbConnection connection, CancellationToken token)
    {
        var fake = Log(connection, "[GRAVA]");
        if (CommitError is not null) throw CommitError;
        fake.HasTransaction = false;
        return Task.FromResult(!IsCommitRefused);
    }

    public Task RollbackAsync(DbConnection connection, CancellationToken token)
    {
        var fake = Log(connection, "[DESFAZ]");
        if (RollbackError is not null) throw RollbackError;
        fake.HasTransaction = false;
        return Task.CompletedTask;
    }

    private long lastTransaction;

    private FakeConnection Log(DbConnection connection, string action)
    {
        if (connection.State != ConnectionState.Open) throw new InvalidOperationException("A conexão caiu.");
        lock (Sent) Sent.Add(action);
        return (FakeConnection)connection;
    }

    public DatabaseError Describe(Exception error, string database) => new("Erro de teste", "O que fazer", error.Message, line: 2, ErrorKind);
}

internal sealed class FakeConnection(FakeDatabase database) : DbConnection
{
    private ConnectionState state = ConnectionState.Open;

    public bool HasTransaction { get; set; }

    public bool IsDoomed { get; set; }

    public long TransactionId { get; set; }

    public TransactionState Transaction => new(HasTransaction, IsDoomed, TransactionId);

    public ConnectionSettings Settings { get; set; }

    public override string ConnectionString { get; set; } = "";

    public string CurrentDatabase { get; set; } = "Vendas";

    public override string Database => CurrentDatabase;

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

/// <summary>
/// Leitor que informa linhas alteradas e que, se receber um token, fica esperando depois da última linha,
/// como uma consulta que não termina.
/// </summary>
internal sealed class FakeReader(DbDataReader inner, int recordsAffected = -1, CancellationToken? endless = null) : DbDataReader
{
    public override int FieldCount => inner.FieldCount;

    public override int Depth => 0;

    public override bool HasRows => true;

    public override bool IsClosed => inner.IsClosed;

    public override int RecordsAffected => recordsAffected;

    public override object this[int ordinal] => inner[ordinal];

    public override object this[string name] => inner[name];

    /// <summary>Uma alteração sem resultado para mostrar.</summary>
    public static DbDataReader Change(int rows) => new FakeReader(new DataTable().CreateDataReader(), rows);

    public override async Task<bool> ReadAsync(CancellationToken cancellationToken)
    {
        if (inner.Read()) return true;
        if (endless is { } execution) await Task.Delay(Timeout.Infinite, execution);
        return false;
    }

    public override object GetValue(int ordinal) => inner.GetValue(ordinal);

    public override string GetName(int ordinal) => inner.GetName(ordinal);

    public override string GetDataTypeName(int ordinal) => inner.GetDataTypeName(ordinal);

    public override Type GetFieldType(int ordinal) => inner.GetFieldType(ordinal);

    public override int GetOrdinal(string name) => inner.GetOrdinal(name);

    public override bool IsDBNull(int ordinal) => inner.IsDBNull(ordinal);

    public override bool NextResult() => false;

    public override void Close() => inner.Close();

    public override bool Read() => throw new NotSupportedException();

    public override DataTable GetSchemaTable() => throw new NotSupportedException();

    public override System.Collections.IEnumerator GetEnumerator() => throw new NotSupportedException();

    public override bool GetBoolean(int ordinal) => throw new NotSupportedException();

    public override byte GetByte(int ordinal) => throw new NotSupportedException();

    public override long GetBytes(int ordinal, long dataOffset, byte[] buffer, int bufferOffset, int length) => throw new NotSupportedException();

    public override char GetChar(int ordinal) => throw new NotSupportedException();

    public override long GetChars(int ordinal, long dataOffset, char[] buffer, int bufferOffset, int length) => throw new NotSupportedException();

    public override DateTime GetDateTime(int ordinal) => throw new NotSupportedException();

    public override decimal GetDecimal(int ordinal) => throw new NotSupportedException();

    public override double GetDouble(int ordinal) => throw new NotSupportedException();

    public override float GetFloat(int ordinal) => throw new NotSupportedException();

    public override Guid GetGuid(int ordinal) => throw new NotSupportedException();

    public override short GetInt16(int ordinal) => throw new NotSupportedException();

    public override int GetInt32(int ordinal) => throw new NotSupportedException();

    public override long GetInt64(int ordinal) => throw new NotSupportedException();

    public override string GetString(int ordinal) => throw new NotSupportedException();

    public override int GetValues(object[] values) => throw new NotSupportedException();
}

/// <summary>Catálogo que só diz o que foi pedido, como "[LISTA Tables Vendas]".</summary>
internal sealed class FakeCatalog : DatabaseCatalog
{
    protected override IReadOnlyList<CatalogKind> DatabaseFolders { get; } =
        [CatalogKind.Tables, CatalogKind.Views, CatalogKind.Procedures, CatalogKind.Functions];

    public override string WriteFirstRows(CatalogItem item) => $"SELECT TOP {FirstRows} *\r\nFROM {WriteName(item)}";

    protected override string Quote(string name) => $"[{name}]";

    protected override string WriteTemplate(CatalogKind kind, string database, string table) => $"[MODELO {kind} {table ?? database}]";

    protected override string CreateQuery(CatalogItem folder) => $"[LISTA {folder.Kind} {folder.Table?.Name ?? folder.Database}]";

    protected override string CreateCodeQuery(CatalogItem item) => $"[CODIGO {item.Name}]";
}
