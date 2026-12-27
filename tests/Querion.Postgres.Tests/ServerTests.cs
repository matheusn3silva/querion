using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core;
using Querion.Core.Execution;
using Querion.Core.Drivers;
using Querion.Postgres.Protocol;
using Querion.Postgres.Sql;

namespace Querion.Postgres.Tests;

/// <summary>O programa conversando com um PostgreSQL de verdade.</summary>
[TestClass]
[DoNotParallelize]
public sealed class ServerTests
{
    private const string S = TestServer.Suffix;

    private const string GetId = "SELECT pg_backend_pid()";

    [ClassInitialize]
    public static void Exige_o_servidor(TestContext context) => TestServer.Require();

    [TestCleanup]
    public void Volta_ao_normal() => Network.TrustsThisComputer = true;

    [TestMethod]
    [DataRow("true", "true")]
    [DataRow("'2026-12-27'::date", "27/12/2026")]
    [DataRow("'2026-12-27 10:42:20.5'::timestamp", "27/12/2026 10:42:20,5")]
    [DataRow("'-infinity'::timestamp", "-infinity")]
    [DataRow("'0044-03-15 BC'::date", "0044-03-15 BC")]
    [DataRow("'23:59:59'::time", "23:59:59")]
    [DataRow("'1 day 02:03'::interval", "1 day 02:03:00")]
    [DataRow("9223372036854775807::bigint", "9223372036854775807")]
    [DataRow("0.1::float8", "0,1")]
    [DataRow("0.1::real", "0,1")]
    [DataRow("'NaN'::float8", "NaN")]
    [DataRow("1e100::numeric", "10000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000")]
    [DataRow("12345678901234567890123456789012345678.90::numeric", "12345678901234567890123456789012345678,90")]
    [DataRow("'ação € 😀'::text", "ação € 😀")]
    [DataRow("''", "")]
    [DataRow("'{1,2}'::int[]", "{1,2}")]
    [DataRow("'{\"a\": 1.50}'::jsonb", "{\"a\": 1.50}")]
    [DataRow(@"'\xdeadbeef'::bytea", @"\xdeadbeef")]
    [DataRow("'a0eebc99-9c0b-4ef8-bb6d-6bb9bd380a11'::uuid", "a0eebc99-9c0b-4ef8-bb6d-6bb9bd380a11")]
    [DataRow("'192.0.2.1'::inet", "192.0.2.1")]
    [DataRow("ROW(1, 'x')", "(1,x)")]
    public async Task Mostra_cada_tipo(string expression, string shown)
    {
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, $"SELECT {expression}, NULL::int");
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        var result = run.Results[0];
        Assert.IsNull(result.GetValue(0, 1));
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("pt-BR", useUserOverride: false);
        try
        {
            Assert.AreEqual(shown, CellText.FormatFull(result.GetValue(0, 0)!, result.Columns[0].TypeName));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [TestMethod]
    public async Task Respeita_o_fuso_e_o_formato_de_data_escolhidos()
    {
        using var session = await TestServer.ConnectAsync();
        await TestServer.RunAsync(session, "SET datestyle = 'SQL, DMY'; SET timezone = 'America/Sao_Paulo'");
        await session.ConfirmAsync();
        Assert.AreEqual("27/12/2026", await TestServer.ReadAsync(session, "SELECT '2026-12-27'::date"));
    }

    /// <summary>Se o servidor lesse as aspas de outro jeito, o programa não enxergaria o mesmo comando que ele.</summary>
    [TestMethod]
    public async Task Le_as_aspas_igual_ao_servidor_mesmo_se_o_usuario_mudar_a_regra()
    {
        using var session = await TestServer.ConnectAsync();
        await TestServer.RunAsync(session, "SET standard_conforming_strings = off");
        await session.ConfirmAsync();
        for (var i = 0; i < 2; i++) Assert.AreEqual(@"\", await TestServer.ReadAsync(session, @"SELECT '\'"));
        await TestServer.RunAsync(session, "SELECT pg_notify('x', ''); SELECT 1");
        Assert.AreEqual(@"\", await TestServer.ReadAsync(session, @"SELECT '\'"));
    }

    [TestMethod]
    public async Task Resultados_sem_colunas_ou_sem_linhas()
    {
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, "SELECT; SELECT 1 AS n WHERE false; SELECT 1 AS n, 2 AS n");
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        Assert.AreEqual(0, run.Results[run.Results.Count - 2].RowCount);
        Assert.AreEqual("n,n", string.Join(",", run.Results.Last().Columns.Select(c => c.Name)));
    }

    [TestMethod]
    public async Task Cancela_consulta_longa_em_ate_um_segundo_e_mantem_a_conexao()
    {
        using var session = await TestServer.ConnectAsync();
        var before = await TestServer.ReadAsync(session, GetId);
        var run = TestServer.Start(session, "SELECT COUNT(*) FROM generate_series(1, 100000) a CROSS JOIN generate_series(1, 100000) b");
        await Task.Delay(1000);
        Assert.AreEqual(QueryOutcome.Running, run.Outcome);
        var clock = Stopwatch.StartNew();
        await session.StopAsync();
        Console.WriteLine($"Cancelou em {clock.ElapsedMilliseconds} ms");
        Assert.IsLessThan(1000, clock.ElapsedMilliseconds);
        Assert.AreEqual(QueryOutcome.Cancelled, run.Outcome);
        Assert.AreEqual(before, await TestServer.ReadAsync(session, GetId));
    }

    [TestMethod]
    public async Task Parar_no_limite_nao_espera_o_resto_nem_perde_a_conexao()
    {
        using var session = await TestServer.ConnectAsync();
        var before = await TestServer.ReadAsync(session, GetId);
        var clock = Stopwatch.StartNew();
        var run = await TestServer.RunAsync(session, "SELECT generate_series(1, 1000000000), repeat('x', 200); SELECT 'depois'");
        Console.WriteLine($"Parou em {clock.ElapsedMilliseconds} ms");
        Assert.IsLessThan(5000, clock.ElapsedMilliseconds);
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        Assert.AreEqual(1000, run.Results[0].RowCount);
        Assert.IsTrue(run.Results[0].IsPartial);
        Assert.AreEqual("depois", run.Results[1].GetValue(0, 0));
        Assert.AreEqual(before, await TestServer.ReadAsync(session, GetId));
    }

    [TestMethod]
    public async Task Corta_valores_enormes_e_avisa()
    {
        const int limit = 1024 * 1024;
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, "SELECT 'antes', repeat('x', 3000000), repeat('€', 1000000), NULL, 'depois'; SELECT 'curto'");
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        var result = run.Results[0];
        Assert.AreEqual("antes", result.GetValue(0, 0));
        Assert.AreEqual(limit, ((string)result.GetValue(0, 1)!).Length);
        Assert.AreEqual(new string('€', limit / 3), result.GetValue(0, 2));
        Assert.IsNull(result.GetValue(0, 3));
        Assert.AreEqual("depois", result.GetValue(0, 4));
        Assert.HasCount(1, run.Messages.Where(m => m.Contains("cortados")).ToList());
    }

    [TestMethod]
    public async Task O_erro_mostra_a_linha_do_editor_e_o_texto_original()
    {
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, "SELECT 1;\r\n\r\n-- comentário\r\nSELECT 1,\r\n  '😀'\r\nFROM tabela_que_nao_existe;");
        Assert.AreEqual(QueryOutcome.Failed, run.Outcome);
        Assert.AreEqual(6, run.Note!.Line);
        Assert.AreEqual("A tabela “tabela_que_nao_existe” não existe no banco postgres", run.Note.Title);
        StringAssert.Contains(run.Note.Original!, "42P01");
    }

    [TestMethod]
    [DataRow("SELECT nome_errado", "A coluna “nome_errado” não existe")]
    [DataRow("SELECT 1 / 0", "O comando tentou dividir por zero")]
    [DataRow("SELECT 'x'::int", "Um valor não pôde ser convertido")]
    [DataRow("SELECT 1 1", "O comando tem um erro de escrita perto de “1”")]
    [DataRow("SELECT lower(1)", "Não existe função ou operador para esses tipos")]
    [DataRow("SELECT relname, COUNT(*) FROM pg_class", "Uma coluna precisa estar no GROUP BY")]
    public async Task Explica_os_erros_comuns(string sql, string title)
    {
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, sql);
        Assert.AreEqual(title, run.Note?.Title, run.Note?.Original);
    }

    /// <summary>Se a separação dos comandos errasse, o servidor recusaria em vez de executar os dois.</summary>
    [TestMethod]
    public async Task O_servidor_recusa_dois_comandos_no_mesmo_envio()
    {
        using var session = await PgSession.OpenAsync(PgOptions.Create(TestServer.Settings(), null), _ => { }, CancellationToken.None);
        var error = await Assert.ThrowsExactlyAsync<PgException>(() => TestServer.ReadAsync(session, "SELECT 1; SELECT 2"));
        Assert.AreEqual("42601", error.Code);
        Assert.AreEqual("1", await TestServer.ReadAsync(session, "SELECT 1"));
    }

    [TestMethod]
    public async Task Avisos_do_servidor_aparecem_nas_mensagens()
    {
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, "DO $$ BEGIN RAISE NOTICE 'olá'; END $$");
        Assert.Contains("olá", run.Messages);
        await session.UndoAsync();
    }

    [TestMethod]
    public async Task Cada_aba_tem_a_sua_conexao_e_a_parada_volta_sozinha()
    {
        using var first = await TestServer.ConnectAsync();
        using var second = first.Clone();
        var firstId = await TestServer.ReadAsync(first, GetId);
        Assert.AreNotEqual(firstId, await TestServer.ReadAsync(second, GetId));
        first.CloseIfIdle(TimeSpan.FromMinutes(10));
        Assert.AreEqual(firstId, await TestServer.ReadAsync(first, GetId));
        first.CloseIfIdle(TimeSpan.Zero);
        Assert.AreNotEqual(firstId, await TestServer.ReadAsync(first, GetId));
    }

    /// <summary>Se o esquema escolhido se perdesse em silêncio, o mesmo UPDATE atingiria outra tabela.</summary>
    [TestMethod]
    public async Task O_esquema_escolhido_nao_se_perde_em_silencio()
    {
        const string read = "SELECT current_setting('search_path')";
        using var session = await TestServer.ConnectAsync();
        await TestServer.RunAsync(session, "SET search_path TO pg_catalog");
        Assert.AreEqual("pg_catalog", await TestServer.ReadAsync(session, read));
        session.CloseIfIdle(TimeSpan.Zero);
        Assert.AreEqual("pg_catalog", await TestServer.ReadAsync(session, read));

        await TestServer.ExecuteAsync($"SELECT pg_terminate_backend({await TestServer.ReadAsync(session, GetId)})");
        Assert.AreEqual(QueryOutcome.Failed, (await TestServer.RunAsync(session, read)).Outcome);
        var refused = await TestServer.RunAsync(session, read);
        Assert.AreEqual(QueryOutcome.Blocked, refused.Outcome);
        Assert.AreEqual("O SET search_path não vale mais", refused.Note!.Title);
        Assert.AreNotEqual("pg_catalog", await TestServer.ReadAsync(session, read));
    }

    [TestMethod]
    public async Task Troca_de_banco()
    {
        const string name = "Querion Outro" + S;
        await TestServer.ExecuteAsync($"DROP DATABASE IF EXISTS \"{name}\"");
        await TestServer.ExecuteAsync($"CREATE DATABASE \"{name}\"");
        using (var session = await TestServer.ConnectAsync())
        {
            Assert.Contains(name, session.Databases);
            Assert.DoesNotContain("template1", session.Databases);
            await session.ChangeDatabaseAsync(name, CancellationToken.None);
            Assert.AreEqual(name, session.Database);
            Assert.AreEqual(name, await TestServer.ReadAsync(session, "SELECT current_database()"));

            // Um banco que não abre não pode derrubar a conexão atual.
            await Assert.ThrowsExactlyAsync<PgException>(() => session.ChangeDatabaseAsync("nao_existe", CancellationToken.None));
            Assert.AreEqual(name, await TestServer.ReadAsync(session, "SELECT current_database()"));
        }

        await TestServer.ExecuteAsync($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{name}'");
        for (var i = 0; await TestServer.ReadAsync($"SELECT COUNT(*) FROM pg_stat_activity WHERE datname = '{name}'") != "0" && i < 50; i++) await Task.Delay(50);
        await TestServer.ExecuteAsync($"DROP DATABASE \"{name}\"");
    }

    [TestMethod]
    [DataRow("md5")]
    [DataRow("scram-sha-256")]
    public async Task Entra_com_cada_tipo_de_senha(string encryption)
    {
        const string user = "Usuário Exemplo" + S;
        const string password = "s'enha çã€😀 \\ de teste";
        var isOld = await TestServer.ReadAsync("SELECT current_setting('server_version_num')::int < 100000") == "true";
        if (isOld && encryption != "md5") Assert.Inconclusive("Esta versão não tem SCRAM.");
        await TestServer.ExecuteAsync($"""
            DROP ROLE IF EXISTS "{user}";
            SET password_encryption = '{(isOld ? "on" : encryption)}';
            CREATE ROLE "{user}" LOGIN PASSWORD '{password.Replace("'", "''")}';
            """);
        try
        {
            using (var session = await TestServer.ConnectAsync(TestServer.Settings(user, password, "postgres")))
            {
                Assert.AreEqual(user, await TestServer.ReadAsync(session, "SELECT session_user"));
                var denied = await TestServer.RunAsync(session, "SELECT * FROM pg_authid");
                Assert.AreEqual("Este usuário não tem permissão para esta operação", denied.Note!.Title, denied.Note.Original);
            }

            // Se o servidor aceita qualquer senha, não há o que conferir.
            Assert.AreEqual("Usuário ou senha incorretos", await FailToConnectAsync(TestServer.Settings(user, "errada", "postgres")));
        }
        finally
        {
            await TestServer.ExecuteAsync($"DROP ROLE \"{user}\"");
        }
    }

    [TestMethod]
    public async Task Banco_que_nao_existe_e_explicado() =>
        Assert.AreEqual("O banco “nao_existe” não existe", await FailToConnectAsync(TestServer.Settings(database: "nao_existe")));

    [TestMethod]
    public async Task Usa_criptografia_quando_o_servidor_tem()
    {
        var hasTls = await TestServer.ReadAsync("SELECT current_setting('ssl')") == "on";
        using (var session = await TestServer.ConnectAsync())
        {
            var isEncrypted = await TestServer.ReadAsync(session, "SELECT ssl FROM pg_stat_ssl WHERE pid = pg_backend_pid()");
            Assert.AreEqual(hasTls ? "true" : "false", isEncrypted);
        }

        // Visto como um servidor da rede, com ou sem criptografia, o programa avisa antes.
        Network.TrustsThisComputer = false;
        Assert.AreEqual(
            hasTls ? "Não foi possível confirmar a identidade deste servidor" : "Este servidor não usa criptografia",
            await FailToConnectAsync(TestServer.Settings()));
        var accepted = hasTls ? TestServer.Settings().TrustingAnyCertificate() : TestServer.Settings().AllowingUnencrypted();
        using (var session = await TestServer.ConnectAsync(accepted))
        {
            var run = TestServer.Start(session, "SELECT pg_sleep(30)");
            await Task.Delay(500);
            await session.StopAsync();
            Assert.AreEqual(QueryOutcome.Cancelled, run.Outcome);
            Assert.AreEqual("1", await TestServer.ReadAsync(session, "SELECT 1"));
        }
    }

    /// <summary>O protótipo já mostrou a diferença. Isto evita que uma mudança a perca sem ninguém ver.</summary>
    [TestMethod]
    public async Task Le_muitas_linhas_em_pouco_tempo()
    {
        using var session = await TestServer.ConnectAsync();
        var plan = PostgresDialect.Instance.CreatePlan("SELECT n, 'texto ' || n, now(), n * 1.5 FROM generate_series(1, 100000) n", 1);
        var clock = Stopwatch.StartNew();
        var run = session.Start(plan, 100_000);
        await run.Completion;
        Console.WriteLine($"100 mil linhas em {clock.ElapsedMilliseconds} ms");
        Assert.AreEqual(100_000, run.Results[0].RowCount);
        Assert.IsLessThan(5000, clock.ElapsedMilliseconds);
    }

    private static async Task<string> FailToConnectAsync(ConnectionSettings settings)
    {
        try
        {
            using var session = await TestServer.ConnectAsync(settings);
        }
        catch (Exception error)
        {
            return new PostgresProvider().Describe(error, settings.Database).Title;
        }

        throw new AssertFailedException("A conexão deveria falhar.");
    }
}
