using System;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core;
using Querion.Core.Execution;
using Querion.Postgres.Protocol;
using Querion.Postgres.Sql;

namespace Querion.Postgres.Tests;

/// <summary>
/// PostgreSQL de verdade, informado em QUERION_POSTGRES (servidor:porta) e QUERION_POSTGRES_SENHA. O usuário é o
/// postgres. No GitHub Actions, sempre existe.
/// </summary>
internal static class TestServer
{
    public const string User = "postgres";

    /// <summary>As duas plataformas são testadas ao mesmo tempo, no mesmo servidor. Cada uma usa os seus nomes.</summary>
#if NETFRAMEWORK
    public const string Suffix = "_a";
#else
    public const string Suffix = "_b";
#endif

    public static string Address => Environment.GetEnvironmentVariable("QUERION_POSTGRES") ?? "";

    public static string Password => Environment.GetEnvironmentVariable("QUERION_POSTGRES_SENHA") ?? "";

    public static void Require()
    {
        if (Address.Length > 0) return;

        // No GitHub, a falta do servidor não pode passar despercebida.
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true") Assert.Fail("QUERION_POSTGRES não foi definido.");
        Assert.Inconclusive("Defina QUERION_POSTGRES para testar com um banco de verdade.");
    }

    public static ConnectionSettings Settings(string? user = null, string? password = null, string? database = null) =>
        new(Address, database, user ?? User, ToSecureString(password ?? Password));

    public static Task<DatabaseSession> ConnectAsync(ConnectionSettings? settings = null) =>
        DatabaseSession.ConnectAsync(new PostgresProvider(), settings ?? Settings(), CancellationToken.None);

    /// <summary>Executa por fora do programa, em outra conexão, e já grava.</summary>
    public static async Task ExecuteAsync(string sql, string? database = null)
    {
        using var session = await PgSession.OpenAsync(PgOptions.Create(Settings(), database), _ => { }, CancellationToken.None);
        await session.ExecuteAsync(sql);
    }

    /// <summary>Lê de outra conexão, só o que está gravado.</summary>
    public static async Task<string?> ReadAsync(string sql, string? database = null)
    {
        using var session = await PgSession.OpenAsync(PgOptions.Create(Settings(), database), _ => { }, CancellationToken.None);
        return await ReadAsync(session, sql);
    }

    public static async Task<string?> ReadAsync(PgSession session, string sql)
    {
        using var reader = await PgDataReader.ExecuteAsync(session, sql, CancellationToken.None);
        Assert.IsTrue(await reader.ReadAsync(CancellationToken.None));
        var value = reader.IsDBNull(0) ? null : reader.GetValue(0).ToString();
        reader.Close();
        return value;
    }

    public static QueryRun Start(DatabaseSession session, string script)
    {
        var plan = PostgresDialect.Instance.CreatePlan(script, 1);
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
        return run.Results[0].GetValue(0, 0)?.ToString();
    }

    public static SecureString ToSecureString(string text)
    {
        var secure = new SecureString();
        foreach (var character in text) secure.AppendChar(character);
        secure.MakeReadOnly();
        return secure;
    }
}
