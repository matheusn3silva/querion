using System;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;
using Querion.Core;
using Querion.Core.Execution;

namespace Querion.SqlServer.Tests;

/// <summary>Testes com um SQL Server de verdade. Exigem o LocalDB, que existe no GitHub Actions.</summary>
[TestClass]
[DoNotParallelize]
public sealed class LocalDbTests
{
    private const string Server = @"(localdb)\MSSQLLocalDB";

    /// <summary>Consulta que levaria horas.</summary>
    private const string Endless =
        "SELECT COUNT_BIG(*) FROM sys.all_columns a CROSS JOIN sys.all_columns b CROSS JOIN sys.all_columns c WHERE a.name + b.name <> c.name";

    [ClassInitialize]
    public static void ExigeLocalDb(TestContext context)
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Microsoft SQL Server Local DB\Installed Versions");
        if (key is not null) return;

        // No GitHub, a falta do LocalDB não pode passar despercebida.
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true") Assert.Fail("O LocalDB não está instalado.");
        Assert.Inconclusive("O LocalDB não está instalado neste computador.");
    }

    [TestMethod]
    public async Task Nada_e_gravado_nesta_versao()
    {
        const string table = "tempdb.dbo.QuerionTeste";
        Prepare($"IF OBJECT_ID('{table}') IS NOT NULL DROP TABLE {table}; CREATE TABLE {table} (Id int); INSERT {table} VALUES (1), (2)");
        using var session = await ConnectAsync();
        foreach (var script in new[]
        {
            $"DELETE FROM {table}",
            $"SELECT 1 DELETE FROM {table}",
            $"SELECT 1\nGO\nUPDATE {table} SET Id = 9",
            $"WITH x AS (SELECT * FROM {table}) DELETE FROM x",
            $"EXEC('DELETE FROM {table}')",
            $"/* /* */ */ TRUNCATE TABLE {table}",
        })
        {
            Assert.AreEqual(QueryOutcome.Blocked, (await RunAsync(session, script)).Outcome, script);
        }

        var run = await RunAsync(session, $"SELECT SUM(Id), COUNT(*) FROM {table}");
        Assert.AreEqual(3, run.Results[0].GetValue(0, 0));
        Assert.AreEqual(2, run.Results[0].GetValue(0, 1));
    }

    [TestMethod]
    public async Task Le_os_tipos_que_o_dotnet_nao_conhece()
    {
        using var session = await ConnectAsync();
        var run = await RunAsync(session, """
            SELECT CAST('12345678901234567890123456789012345678' AS decimal(38, 0)),
                   geography::Point(-23.5, -46.6, 4326),
                   CAST('/1/2/' AS hierarchyid),
                   CAST(NULL AS geometry),
                   CAST('<a>1</a>' AS xml),
                   CAST(1 AS sql_variant),
                   CAST('2026-12-26 10:00:00 -03:00' AS datetimeoffset),
                   CAST('23:59:59' AS time),
                   NEWID(),
                   CAST(NULL AS int),
                   ''
            """);
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Problem?.Original);
        var result = run.Results[0];
        Assert.AreEqual("12345678901234567890123456789012345678", result.GetValue(0, 0));
        Assert.IsInstanceOfType<byte[]>(result.GetValue(0, 1));
        Assert.IsInstanceOfType<byte[]>(result.GetValue(0, 2));
        Assert.IsNull(result.GetValue(0, 3));
        Assert.AreEqual("<a>1</a>", result.GetValue(0, 4));
        Assert.IsNull(result.GetValue(0, 9));
        Assert.AreEqual("", result.GetValue(0, 10));
        for (var i = 0; i < result.Columns.Count; i++)
        {
            if (result.GetValue(0, i) is { } value) CellText.Format(value, result.Columns[i].TypeName);
        }
    }

    [TestMethod]
    public async Task Cancela_consulta_longa_em_ate_um_segundo_e_mantem_a_conexao()
    {
        using var session = await ConnectAsync();
        var before = await ReadScalarAsync(session, "SELECT @@SPID");
        var run = session.Start(Endless, 1, 1000);
        await Task.Delay(1500);
        Assert.AreEqual(QueryOutcome.Running, run.Outcome);

        var clock = Stopwatch.StartNew();
        await session.StopAsync();
        Console.WriteLine($"Cancelou em {clock.ElapsedMilliseconds} ms");
        Assert.IsLessThan(1000, clock.ElapsedMilliseconds);
        Assert.AreEqual(QueryOutcome.Cancelled, run.Outcome);
        Assert.AreEqual(before, await ReadScalarAsync(session, "SELECT @@SPID"));
    }

    [TestMethod]
    public async Task Parar_no_limite_nao_espera_o_resto_nem_perde_a_conexao()
    {
        using var session = await ConnectAsync();
        var before = await ReadScalarAsync(session, "SELECT @@SPID");
        var clock = Stopwatch.StartNew();
        var run = await RunAsync(session, "SELECT a.name FROM sys.all_columns a CROSS JOIN sys.all_columns b\nGO\nSELECT 'depois'");
        Assert.IsLessThan(5000, clock.ElapsedMilliseconds);
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Problem?.Original);
        Assert.AreEqual(1000, run.Results[0].RowCount);
        Assert.IsTrue(run.Results[0].IsPartial);
        Assert.AreEqual("depois", run.Results[1].GetValue(0, 0));
        Assert.AreEqual(before, await ReadScalarAsync(session, "SELECT @@SPID"));
    }

    [TestMethod]
    public async Task Corta_valores_enormes_e_avisa()
    {
        using var session = await ConnectAsync();
        var run = await RunAsync(session, "SELECT REPLICATE(CAST('x' AS varchar(max)), 3000000), REPLICATE(CAST(N'x' AS nvarchar(max)), 3000000)");
        Assert.AreEqual(1024 * 1024, ((string)run.Results[0].GetValue(0, 0)!).Length);
        Assert.AreEqual(512 * 1024, ((string)run.Results[0].GetValue(0, 1)!).Length);
        Assert.IsTrue(run.Messages.Any(m => m.Contains("cortados")));
    }

    [TestMethod]
    public async Task O_erro_mostra_a_linha_do_editor_e_o_texto_original()
    {
        using var session = await ConnectAsync();
        var run = session.Start("SELECT 1\r\nGO\r\nSELECT 1\r\n\r\nSELECT * FROM TabelaQueNaoExiste", 1, 1000);
        await run.Completion;
        Assert.AreEqual(QueryOutcome.Failed, run.Outcome);
        var problem = run.Problem!;
        Assert.AreEqual(5, problem.Line);
        StringAssert.Contains(problem.Title, "“TabelaQueNaoExiste”");
        StringAssert.Contains(problem.Original!, "'TabelaQueNaoExiste'");
    }

    [TestMethod]
    public async Task Cada_aba_tem_a_sua_conexao_e_a_parada_volta_sozinha()
    {
        using var first = await ConnectAsync();
        using var second = first.Clone();
        var firstId = await ReadScalarAsync(first, "SELECT @@SPID");
        Assert.AreNotEqual(firstId, await ReadScalarAsync(second, "SELECT @@SPID"));

        first.CloseIfIdle(TimeSpan.FromMinutes(10));
        Assert.AreEqual(firstId, await ReadScalarAsync(first, "SELECT @@SPID"));
        first.CloseIfIdle(TimeSpan.Zero);
        Assert.IsNotNull(await ReadScalarAsync(first, "SELECT @@SPID"));
    }

    [TestMethod]
    public async Task Troca_de_banco()
    {
        using var session = await ConnectAsync();
        Assert.IsTrue(session.Databases.Contains("tempdb"));
        await session.ChangeDatabaseAsync("tempdb", CancellationToken.None);
        Assert.AreEqual("tempdb", session.Database);
        Assert.AreEqual("tempdb", await ReadScalarAsync(session, "SELECT DB_NAME()"));
    }

    [TestMethod]
    public void A_tela_nao_congela_durante_uma_consulta_pesada() => ScreenTest.Run(new SqlServerProvider(), async screen =>
    {
        await screen.ConnectAsync(Server);
        await screen.ExecuteAsync("SELECT name, database_id, create_date, collation_name, source_database_id FROM sys.databases");
        await screen.CaptureAsync("12-localdb");
        Assert.IsGreaterThan(0, screen.Grid.RowCount);

        screen.Editor.Text = Endless;
        screen.Button("Executar").PerformClick();

        // Se a tela travar, o intervalo entre dois passos deste laço cresce.
        var longest = TimeSpan.Zero;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(2))
        {
            var step = Stopwatch.StartNew();
            await Task.Delay(10);
            if (step.Elapsed > longest) longest = step.Elapsed;
        }

        clock.Restart();
        screen.Button("Parar").PerformClick();
        await ScreenTest.WaitAsync(() => screen.Button("Executar").Enabled, seconds: 5);
        Console.WriteLine($"Maior pausa da tela: {longest.TotalMilliseconds:N0} ms. Parar: {clock.ElapsedMilliseconds} ms");
        Assert.IsLessThan(500, longest.TotalMilliseconds);
        Assert.IsLessThan(1000, clock.ElapsedMilliseconds);
    });

    private static Task<DatabaseSession> ConnectAsync() => DatabaseSession.ConnectAsync(
        new SqlServerProvider(), new ConnectionSettings(Server), CancellationToken.None);

    private static async Task<QueryRun> RunAsync(DatabaseSession session, string script)
    {
        var run = session.Start(script, 1, 1000);
        await run.Completion;
        return run;
    }

    private static async Task<object?> ReadScalarAsync(DatabaseSession session, string sql) =>
        (await RunAsync(session, sql)).Results[0].GetValue(0, 0);

    private static void Prepare(string sql)
    {
        using var connection = new SqlConnection($"Data Source={Server};Integrated Security=true;Pooling=false");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
