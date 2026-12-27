using System;
using System.Data;
using System.Threading;
using System.Threading.Tasks;
using Querion.Core.Drivers;

namespace Querion.Postgres.Protocol;

/// <summary>A sessão no formato que o resto do programa usa.</summary>
internal sealed class PgConnection(PgSession session, Action<string> onMessage) : DriverConnection
{
    public PgSession Session { get; private set; } = session;

    public override string Database => Session.Options.Database;

    public override string DataSource => Session.Options.Host;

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

    /// <summary>O que o comando pode fazer depende de <see cref="PgSession.Guard"/>.</summary>
    public override async Task<DriverReader> ExecuteAsync(string sql, CancellationToken token) =>
        await PgDataReader.ExecuteAsync(Session, sql, token).ConfigureAwait(false);

    public override void Close() => Session.Dispose();
}
