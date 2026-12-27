using System;
using System.Data;
using System.Threading;
using System.Threading.Tasks;
using Querion.Core.Drivers;

namespace Querion.Oracle.Protocol;

/// <summary>O que os comandos do usuário podem fazer agora.</summary>
internal enum OraGuard
{
    /// <summary>Só ler. Cada comando roda em uma transação somente leitura, e o servidor recusa qualquer alteração.</summary>
    ReadOnly,

    /// <summary>Alterar, dentro da transação do programa.</summary>
    Change,

    /// <summary>Só ler, dentro da transação que espera a confirmação. O que o comando fizer é desfeito em seguida.</summary>
    Check,
}

/// <summary>
/// A sessão no formato que o resto do programa usa. O driver espera a rede, então tudo aqui roda fora da linha de execução
/// da tela.
/// </summary>
internal sealed class OraConnection : DriverConnection
{
    private const string CheckPoint = "querion_confere";

    private static readonly TimeSpan OpenLimit = TimeSpan.FromSeconds(15);

    private readonly OraOptions options;
    private string schema = "";
    private bool hasCheckPoint;

    private OraConnection(OraSession session, OraOptions options)
    {
        Session = session;
        this.options = options;
    }

    public OraSession Session { get; }

    public OraGuard Guard { get; set; }

    /// <summary>
    /// Esquema em que o servidor procura as tabelas. É o que o usuário de outros bancos conhece como banco: aqui, uma
    /// conexão não troca de banco, só de esquema.
    /// </summary>
    public override string Database => schema;

    public override string DataSource => options.Host;

    public override ConnectionState State => Session.IsOpen ? ConnectionState.Open : ConnectionState.Closed;

    /// <param name="schema">Esquema em uso antes de a conexão cair, ou nulo para o do próprio usuário.</param>
    public static async Task<OraConnection> OpenAsync(OraOptions options, string? schema, Action<string> onMessage, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(OpenLimit);
        try
        {
            return await Task.Run(() => Open(options, schema, onMessage, limit.Token), limit.Token).ConfigureAwait(false);
        }
        catch (Exception) when (limit.IsCancellationRequested)
        {
            token.ThrowIfCancellationRequested();
            throw new TimeoutException("O servidor não respondeu em 15 segundos.");
        }
    }

    public Task ChangeSchemaAsync(string name, CancellationToken token) => Task.Run(
        () =>
        {
            SetSchema(name, token);
            ReadSchema(token);
        },
        token);

    public override async Task<DriverReader> ExecuteAsync(string sql, CancellationToken token) =>
        await OraDataReader.ExecuteAsync(this, sql, token).ConfigureAwait(false);

    /// <summary>Executa um comando do usuário com a proteção de <see cref="Guard"/>.</summary>
    public OraResult Start(string sql, CancellationToken token)
    {
        switch (Guard)
        {
            case OraGuard.ReadOnly when !Session.HasTransaction:
                Session.Execute("SET TRANSACTION READ ONLY", token);
                break;
            case OraGuard.Check when Session.HasTransaction:
                Session.Execute("SAVEPOINT " + CheckPoint, token);
                hasCheckPoint = true;
                break;
            case OraGuard.Change when Session.HasTransaction:
                break;
            default:
                throw new InvalidOperationException("A transação não está na situação esperada. O comando não foi enviado.");
        }

        var result = Session.Execute(sql, token);
        if (OraSession.FirstWord(sql) == "ALTER") ReadSchema(token);
        return result;
    }

    /// <summary>Depois de um comando do usuário, encerra a transação de leitura ou volta ao ponto salvo.</summary>
    public void Restore()
    {
        if (!Session.IsOpen) return;
        if (Guard == OraGuard.ReadOnly)
        {
            Session.Rollback();
        }
        else if (Guard == OraGuard.Check && hasCheckPoint)
        {
            Session.Execute("ROLLBACK TO SAVEPOINT " + CheckPoint, CancellationToken.None);
        }

        // Um cancelamento pode chegar antes de o ponto ser salvo. Aí não há aonde voltar, e o comando nem rodou.
        hasCheckPoint = false;
    }

    /// <summary>Executa um comando do programa que devolve um valor só.</summary>
    public string? Query(string sql, CancellationToken token)
    {
        var result = Session.Execute(sql, token);
        while (result.Rows.Count == 0 && result.HasMore) Session.Fetch(result, token);
        var value = result.Rows.Count > 0 ? result.Rows.Dequeue()[0]?.ToString() : null;
        Session.CloseCursor(result);
        return value;
    }

    public override void Close() => Session.Dispose();

    private static OraConnection Open(OraOptions options, string? schema, Action<string> onMessage, CancellationToken token)
    {
        var session = OraSession.Open(options, onMessage, token);
        try
        {
            using var registration = token.Register(session.Abort);
            var connection = new OraConnection(session, options);

            // Sem isto, um COMMIT dentro de uma procedure gravaria antes da confirmação do usuário.
            session.Execute("ALTER SESSION DISABLE COMMIT IN PROCEDURE", token);
            if (schema is not null) connection.SetSchema(schema, token);
            connection.ReadSchema(token);
            token.ThrowIfCancellationRequested();
            return connection;
        }
        catch (Exception)
        {
            session.Abort();
            throw;
        }
    }

    private void SetSchema(string name, CancellationToken token)
    {
        if (name.IndexOfAny(['"', '\0']) >= 0) throw new ArgumentException("O nome do esquema tem um caractere inválido.", nameof(name));
        Session.Execute($"ALTER SESSION SET CURRENT_SCHEMA = \"{name}\"", token);
    }

    private void ReadSchema(CancellationToken token) => schema = Query("SELECT SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA') FROM dual", token) ?? "";
}
