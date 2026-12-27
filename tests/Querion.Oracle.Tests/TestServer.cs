using System;
using System.Globalization;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core;
using Querion.Core.Drivers;
using Querion.Core.Execution;
using Querion.Oracle.Protocol;
using Querion.Oracle.Sql;

namespace Querion.Oracle.Tests;

/// <summary>
/// Oracle de verdade, informado em QUERION_ORACLE (servidor:porta/serviço) e QUERION_ORACLE_SENHA. O usuário é o
/// system. No GitHub Actions, sempre existe.
/// </summary>
internal static class TestServer
{
    public const string User = "system";

    /// <summary>Uma consulta que não termina sozinha. Não existe um "dormir" que todas as versões tenham.</summary>
    public const string Endless =
        "SELECT COUNT(*) FROM (SELECT LEVEL n FROM dual CONNECT BY LEVEL <= 10000) a, (SELECT LEVEL n FROM dual CONNECT BY LEVEL <= 10000) b, "
        + "(SELECT LEVEL n FROM dual CONNECT BY LEVEL <= 10000) c WHERE a.n + b.n = c.n * 3";

    /// <summary>Os registros são grandes, e os primeiros bastam para achar a causa.</summary>
    private const int MaximumTraces = 12;

    private static Relay? relay;
    private static OraSession? outside;
    private static int shownTraces;

    public static string Address => Environment.GetEnvironmentVariable("QUERION_ORACLE") ?? "";

    public static string Password => Environment.GetEnvironmentVariable("QUERION_ORACLE_SENHA") ?? "";

    public static void Require()
    {
        if (Address.Length > 0) return;

        // No GitHub, a falta do servidor não pode passar despercebida.
        if (Environment.GetEnvironmentVariable("QUERION_EXIGE_ORACLE") == "true") Assert.Fail("QUERION_ORACLE não foi definido.");
        Assert.Inconclusive("Defina QUERION_ORACLE para testar com um banco de verdade.");
    }

    /// <summary>Começa a registrar a conversa de um teste.</summary>
    public static void StartRelay()
    {
        OraOptions.ParseServer(Address, out var host, out var port, out _);
        relay = new Relay(host, port);
    }

    /// <summary>Os últimos pacotes do teste atual.</summary>
    public static string Trace() => relay!.Trace();

    /// <summary>Encerra o registro. Se o teste falhou, mostra os últimos pacotes.</summary>
    public static void StopRelay(TestContext context)
    {
        if (relay is null) return;
        if (context.CurrentTestOutcome != UnitTestOutcome.Passed && shownTraces++ < MaximumTraces) context.WriteLine(relay.Trace());
        relay.Dispose();
        relay = null;
    }

    public static ConnectionSettings Settings(string? user = null, string? password = null, string? service = null)
    {
        var usesTls = OraOptions.ParseServer(Address, out _, out _, out var ownService);
        var address = relay is null ? Address : $"{(usesTls ? "tcps://" : "")}127.0.0.1:{relay.Port}/{ownService}";
        return new ConnectionSettings(address, service, user ?? User, ToSecureString(password ?? Password));
    }

    public static OraSession Open(ConnectionSettings? settings = null) =>
        OraSession.Open(OraOptions.Create(settings ?? Settings()), _ => { }, CancellationToken.None);

    public static Task<DatabaseSession> ConnectAsync(ConnectionSettings? settings = null) =>
        DatabaseSession.ConnectAsync(new OracleProvider(), settings ?? Settings(), CancellationToken.None);

    /// <summary>Tenta conectar e devolve o título do erro.</summary>
    public static async Task<string> FailToConnectAsync(ConnectionSettings settings)
    {
        try
        {
            using var session = await ConnectAsync(settings);
        }
        catch (Exception error)
        {
            return new OracleProvider().Describe(error, null).Title;
        }

        throw new AssertFailedException("A conexão deveria falhar.");
    }

    /// <summary>
    /// Outra conexão, para preparar e conferir por fora do programa. É uma só para todos os testes: abrir muitas em pouco
    /// tempo faz o ouvinte do Oracle 11 achar que o servidor está cheio.
    /// </summary>
    private static OraSession Outside
    {
        get
        {
            if (outside is { IsOpen: true }) return outside;
            outside = Open(new ConnectionSettings(Address, null, User, ToSecureString(Password)));

            // Uma sessão recém-fechada pode levar um instante para soltar a tabela.
            outside.Execute("ALTER SESSION SET DDL_LOCK_TIMEOUT = 10");
            return outside;
        }
    }

    /// <summary>Executa por fora do programa, em outra conexão, e já grava.</summary>
    public static void Execute(params string[] commands)
    {
        foreach (var command in commands) Outside.Execute(command);
        Outside.Commit();
    }

    /// <summary>Apaga o que um teste anterior tenha deixado.</summary>
    public static void Drop(string item)
    {
        try
        {
            Execute("DROP " + item);
        }
        catch (OraException error) when (error.Number is 942 or 4043 or 1918)
        {
            // Não existia.
        }
    }

    /// <summary>
    /// Por um ou dois segundos depois de criar uma tabela, o Oracle recusa lê-la em uma transação somente para leitura.
    /// </summary>
    public static void WaitUntilReadable(string table)
    {
        for (var i = 0; ; i++)
        {
            Outside.Execute("SET TRANSACTION READ ONLY");
            try
            {
                Outside.ReadOne("SELECT COUNT(*) FROM " + table);
                return;
            }
            catch (OraException error) when (error.Number == 1466 && i < 100)
            {
                Thread.Sleep(100);
            }
            finally
            {
                Outside.Rollback();
            }
        }
    }

    /// <summary>Lê de outra conexão, só o que está gravado.</summary>
    public static string? Read(string sql) => Outside.ReadOne(sql);

    public static OraResult Execute(this OraSession session, string sql) => session.Execute(sql, CancellationToken.None);

    public static void Fetch(this OraSession session, OraResult result) => session.Fetch(result, CancellationToken.None);

    /// <summary>A primeira linha, e fecha o resultado.</summary>
    public static object?[] ReadRow(this OraSession session, string sql)
    {
        var result = session.Execute(sql);
        while (result.Rows.Count == 0 && result.HasMore) session.Fetch(result);
        var row = result.Rows.Dequeue();
        session.CloseCursor(result);
        return row;
    }

    public static string? ReadOne(this OraSession session, string sql) => Show(session.ReadRow(sql)[0]);

    /// <summary>O valor em um texto que não depende do idioma do computador.</summary>
    public static string? Show(object? value) => value switch
    {
        DateTime date => date.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        DateTimeOffset date => date.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF zzz", CultureInfo.InvariantCulture),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value?.ToString(),
    };

    public static QueryRun Start(DatabaseSession session, string script)
    {
        var plan = OracleDialect.Instance.CreatePlan(script, 1);
        Assert.IsNull(plan.Problem, plan.Problem?.Title);
        plan.Authorize();
        return session.Start(plan, 1000);
    }

    public static async Task<QueryRun> RunAsync(DatabaseSession session, string script)
    {
        var run = Start(session, script);
        await run.Completion;
        return run;
    }

    public static async Task<string?> ReadAsync(DatabaseSession session, string sql)
    {
        var run = await RunAsync(session, sql);
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        return Show(run.Results[0].GetValue(0, 0));
    }

    public static SecureString ToSecureString(string text)
    {
        var secure = new SecureString();
        foreach (var character in text) secure.AppendChar(character);
        secure.MakeReadOnly();
        return secure;
    }
}

/// <summary>Um teste que conversa com o servidor, com o registro da conversa se falhar.</summary>
public abstract class OracleTest
{
    public TestContext TestContext { get; set; } = null!;

    [TestInitialize]
    public void Start()
    {
        TestServer.Require();
        TestServer.StartRelay();
        Prepare();
    }

    [TestCleanup]
    public void Stop()
    {
        Network.TrustsThisComputer = true;
        TestServer.StopRelay(TestContext);
    }

    protected virtual void Prepare()
    {
    }
}
