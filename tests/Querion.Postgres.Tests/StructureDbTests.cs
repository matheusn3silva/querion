using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Catalog;
using Querion.Core.Execution;
using Querion.Postgres.Sql;

namespace Querion.Postgres.Tests;

/// <summary>
/// Criar, mudar e apagar, em um PostgreSQL de verdade. O programa cria e apaga o próprio banco do teste, e quem confere é
/// outra conexão.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class StructureDbTests
{
    private const string Database = "querion_estrutura" + TestServer.Suffix;

    /// <summary>Tudo o que o banco tem: tabelas, colunas, código, regras, índices e triggers.</summary>
    private const string Everything = """
        SELECT concat_ws(E'\n',
            (SELECT string_agg(c.relname || c.relkind::text || a.attname || format_type(a.atttypid, a.atttypmod) || a.attnotnull, ',' ORDER BY c.relname, a.attnum)
                FROM pg_class c JOIN pg_attribute a ON a.attrelid = c.oid WHERE c.relnamespace NOT IN (SELECT oid FROM pg_namespace WHERE nspname ~ '^(pg_|information)') AND NOT a.attisdropped),
            (SELECT string_agg(p.proname || p.prosrc, ',' ORDER BY p.proname, p.prosrc) FROM pg_proc p WHERE p.pronamespace = 'public'::regnamespace),
            (SELECT string_agg(pg_get_viewdef(c.oid), ',') FROM pg_class c WHERE c.relkind = 'v' AND c.relnamespace = 'public'::regnamespace),
            (SELECT string_agg(t.tgname, ',' ORDER BY t.tgname) FROM pg_trigger t WHERE NOT t.tgisinternal),
            (SELECT string_agg(n.nspname, ',' ORDER BY n.nspname) FROM pg_namespace n WHERE n.nspname !~ '^pg_'),
            (SELECT obj_description('clientes'::regclass)), (SELECT count(*)::text FROM clientes), (SELECT count(*)::text FROM resumo))
        """;

    /// <summary>Como 160002.</summary>
    private static int version;

    [ClassInitialize]
    public static void Exige_o_servidor(TestContext context) => TestServer.Require();

    [TestInitialize]
    public async Task Prepara()
    {
        using var session = await TestServer.ConnectAsync();
        if (session.Databases.Contains(Database)) await TestServer.RunAsync(session, $"DROP DATABASE {Database}");
        var created = await TestServer.RunAsync(session, $"CREATE DATABASE {Database}");
        Assert.AreEqual($"Executado: CREATE DATABASE {Database}", created.Note!.Title, created.Note.Original);
        Assert.Contains(Database, session.Databases);
        Assert.IsNull(session.Pending);
        version = int.Parse((await TestServer.ReadAsync("SELECT current_setting('server_version_num')"))!, CultureInfo.InvariantCulture);
        await TestServer.ExecuteAsync(
            """
            CREATE TABLE clientes (id serial PRIMARY KEY, nome varchar(20) NOT NULL);
            CREATE TABLE itens (id int PRIMARY KEY, cliente int NOT NULL REFERENCES clientes (id), valor int);
            INSERT INTO clientes (nome) VALUES ('Ana'), ('Bia'); INSERT INTO itens VALUES (1, 1, 10);
            CREATE VIEW resumo AS SELECT nome FROM clientes;
            CREATE FUNCTION fechar(a int) RETURNS int LANGUAGE sql AS $$ SELECT a $$;
            CREATE FUNCTION ao_gravar() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
            CREATE TRIGGER gravou BEFORE INSERT ON itens FOR EACH ROW EXECUTE PROCEDURE ao_gravar();
            """,
            Database);
    }

    [ClassCleanup]
    public static async Task Limpa()
    {
        if (TestServer.Address.Length == 0) return;
        using var session = await TestServer.ConnectAsync();
        await TestServer.RunAsync(session, $"DROP DATABASE IF EXISTS {Database}");
        Assert.DoesNotContain(Database, session.Databases);
    }

    [TestMethod]
    [DataRow("CREATE TABLE nova (id int); INSERT INTO nova VALUES (1)")]
    [DataRow("ALTER TABLE itens ADD COLUMN nota text NOT NULL DEFAULT ''")]
    [DataRow("ALTER TABLE clientes ALTER COLUMN nome DROP NOT NULL")]
    [DataRow("ALTER TABLE itens DROP COLUMN valor")]
    [DataRow("DROP TABLE itens")]
    [DataRow("TRUNCATE clientes CASCADE")]
    [DataRow("DROP TABLE clientes CASCADE; CREATE TABLE clientes (id int); CREATE VIEW resumo AS SELECT id FROM clientes")]
    [DataRow("SELECT * INTO copia FROM clientes")]
    [DataRow("CREATE UNIQUE INDEX ix_nome ON clientes (nome)")]
    [DataRow("CREATE OR REPLACE FUNCTION fechar(a int) RETURNS int LANGUAGE plpgsql AS $$ BEGIN DELETE FROM itens; RETURN a; END $$")]
    [DataRow("DROP FUNCTION fechar(int)")]
    [DataRow("DROP TRIGGER gravou ON itens; CREATE TRIGGER outro AFTER DELETE ON itens FOR EACH ROW EXECUTE PROCEDURE ao_gravar()")]
    [DataRow("CREATE OR REPLACE VIEW resumo AS SELECT nome, id FROM clientes")]
    [DataRow("CREATE SCHEMA fiscal; CREATE TABLE fiscal.notas (id int); GRANT SELECT ON fiscal.notas TO public")]
    [DataRow("COMMENT ON TABLE clientes IS 'Quem compra'")]
    [DataRow("DO $$ BEGIN CREATE TABLE nova (id int); END $$")]
    public async Task Estrutura_so_vale_depois_de_confirmar(string script)
    {
        var before = await ReadAsync(Everything);
        using (var session = await ConnectAsync())
        {
            var run = await TestServer.RunAsync(session, script);
            Assert.IsNotNull(session.Pending, run.Note?.Original);
            Assert.AreEqual(ChangeResult.Undone, (await session.UndoAsync()).Result);
            Assert.AreEqual(before, await ReadAsync(Everything));

            // Fechar a aba sem decidir também desfaz.
            await TestServer.RunAsync(session, script);
            Assert.IsNotNull(session.Pending);
        }

        Assert.AreEqual(before, await ReadAsync(Everything));
        using (var session = await ConnectAsync())
        {
            await TestServer.RunAsync(session, script);
            Assert.AreEqual(ChangeResult.Saved, (await session.ConfirmAsync()).Result);
        }

        Assert.AreNotEqual(before, await ReadAsync(Everything));
    }

    /// <summary>O que o menu da árvore escreve funciona como está, e o código que ela abre pode ser executado de novo.</summary>
    [TestMethod]
    public async Task Os_modelos_e_o_codigo_da_arvore_rodam()
    {
        using var catalog = new CatalogSession(new PostgresProvider(), TestServer.Settings());
        using var session = await ConnectAsync();
        var database = new CatalogItem(CatalogKind.Database, Database, "", Database);
        var folders = catalog.Catalog.ListFolders(database)!;
        var table = (await catalog.ListAsync(folders.Single(f => f.Kind == CatalogKind.Tables)))[0];
        var tableFolders = catalog.Catalog.ListFolders(table)!;
        var templates = folders.Append(table).Concat(tableFolders).SelectMany(catalog.Catalog.ListTemplates).ToList();
        Assert.IsGreaterThanOrEqualTo(6, templates.Count);
        foreach (var template in templates.GroupBy(t => t.Text).Select(g => g.First()))
        {
            if (version < 110000 && template.Text.Contains(" PROCEDURE nova")) continue;
            var run = await TestServer.RunAsync(session, template.Text.Replace("(coluna)", "(nome)"));
            Assert.IsNotNull(session.Pending, $"{template.Title}: {run.Note?.Original}");
            await session.ConfirmAsync();
        }

        Assert.AreEqual("CREATE DATABASE novo_banco;", catalog.Catalog.ListTemplates(database).Single().Text);

        var before = await ReadAsync(Everything);
        var trigger = (await catalog.ListAsync(tableFolders.Single(f => f.Kind == CatalogKind.TableTriggers))).Single();
        var code = (await catalog.ReadCodeAsync(trigger))!;
        StringAssert.Contains(code, "CREATE OR REPLACE FUNCTION public.novo_trigger_codigo()");
        StringAssert.Contains(code, "DROP TRIGGER IF EXISTS novo_trigger ON clientes;");
        await TestServer.RunAsync(session, code);
        Assert.AreEqual(ChangeResult.Saved, (await session.ConfirmAsync()).Result);
        Assert.AreEqual(before, await ReadAsync(Everything));
    }

    [TestMethod]
    [DataRow("SELECT 1;\nCREATE OR REPLACE FUNCTION fechar(a int) RETURNS int LANGUAGE plpgsql AS $$\nBEGIN\n  RETUR a;\nEND $$;", 4)]
    [DataRow("CREATE FUNCTION nova() RETURNS int LANGUAGE sql AS $$\n  SELECT nao_existe FROM clientes\n$$;", 2)]
    [DataRow("CREATE TABLE nova (\n  id int,\n  nome tipo_errado)", 3)]
    public async Task O_erro_no_codigo_aponta_a_linha_do_editor(string script, int line)
    {
        using var session = await ConnectAsync();
        var run = await TestServer.RunAsync(session, script);
        Assert.AreEqual(QueryOutcome.Failed, run.Outcome);
        Assert.AreEqual(line, run.Note!.Line, run.Note.Original);
        Assert.IsNull(session.Pending);
    }

    [TestMethod]
    [DataRow("CREATE TABLE clientes (id int)", "Já existe um item chamado “clientes”")]
    [DataRow("CREATE FUNCTION fechar(a int) RETURNS int LANGUAGE sql AS 'SELECT 1'", "Já existe um item chamado “fechar”")]
    [DataRow("CREATE OR REPLACE FUNCTION fechar(a int) RETURNS text LANGUAGE sql AS 'SELECT ''a''::text'", "O servidor não aceita a função desse jeito")]
    [DataRow("DROP TABLE clientes", "Outros itens dependem deste")]
    [DataRow("ALTER TABLE itens ADD COLUMN valor int", "A coluna “valor” já existe")]
    [DataRow("ALTER TABLE itens ADD COLUMN nota int NOT NULL", "A coluna “nota” é obrigatória")]
    [DataRow("DROP TRIGGER nao_existe ON itens", "“nao_existe” não existe")]
    [DataRow("DROP SCHEMA nao_existe", "O esquema “nao_existe” não existe")]
    [DataRow("CREATE DATABASE postgres", "Já existe um banco chamado “postgres”")]
    [DataRow("DROP DATABASE " + Database, "Esse item está em uso")]
    public async Task Explica_o_que_o_servidor_recusou(string script, string title)
    {
        var before = await ReadAsync(Everything);
        using var session = await ConnectAsync();
        var run = await TestServer.RunAsync(session, script);
        Assert.AreEqual(QueryOutcome.Failed, run.Outcome);
        Assert.AreEqual(title, run.Note!.Title, run.Note.Original);
        Assert.IsNull(session.Pending);
        Assert.AreEqual(before, await ReadAsync(Everything));
    }

    /// <summary>Um comando que o programa não conhece como sem volta: o servidor recusa, e o usuário escolhe.</summary>
    [TestMethod]
    public async Task O_servidor_recusa_a_transacao_e_a_segunda_vez_roda_sem_ela()
    {
        // Antes, o REINDEX de um índice dividido não existia.
        if (version < 140000) return;
        await TestServer.ExecuteAsync("CREATE TABLE partes (id int) PARTITION BY RANGE (id); CREATE INDEX ix_partes ON partes (id)", Database);
        using var session = await ConnectAsync();
        const string script = "REINDEX INDEX ix_partes";
        var run = await TestServer.RunAsync(session, script);
        Assert.AreEqual("O servidor não aceita desfazer este comando", run.Note!.Title, run.Note.Original);
        Assert.AreEqual(RetryOffer.WithoutTransaction, run.Note.Offer);
        var plan = PostgresDialect.Instance.CreatePlan(script, 1);
        plan.TreatAsPermanent();
        plan.Authorize();
        run = session.Start(plan, 1000);
        await run.Completion;
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
    }

    [TestMethod]
    public async Task Apaga_um_banco_que_a_arvore_tinha_aberto()
    {
        using var catalog = new CatalogSession(new PostgresProvider(), TestServer.Settings());
        var tables = catalog.Catalog.ListFolders(new CatalogItem(CatalogKind.Database, Database, "", Database))!.Single(f => f.Kind == CatalogKind.Tables);
        Assert.HasCount(2, await catalog.ListAsync(tables));
        using var session = await TestServer.ConnectAsync();
        await catalog.CloseAsync();
        var run = await TestServer.RunAsync(session, $"DROP DATABASE {Database}");
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        Assert.DoesNotContain(Database, session.Databases);
        Assert.AreEqual("0", await TestServer.ReadAsync($"SELECT count(*) FROM pg_database WHERE datname = '{Database}'"));
    }

    /// <summary>Um SELECT no meio de um script sem volta não pode gravar, e a aba volta a ser só leitura no fim.</summary>
    [TestMethod]
    public async Task Depois_de_um_comando_sem_volta_a_aba_continua_protegida()
    {
        await TestServer.ExecuteAsync("CREATE FUNCTION grava() RETURNS int LANGUAGE sql AS $$ UPDATE itens SET valor = 99 RETURNING 1 $$", Database);
        using var session = await ConnectAsync();
        var run = await TestServer.RunAsync(session, "VACUUM itens; CREATE INDEX CONCURRENTLY ix_valor ON itens (valor)");
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        Assert.AreEqual("1", await ReadAsync("SELECT count(*) FROM pg_indexes WHERE indexname = 'ix_valor'"));

        Assert.AreEqual(QueryOutcome.Failed, (await TestServer.RunAsync(session, "SELECT grava(); VACUUM itens")).Outcome);
        Assert.AreEqual(QueryOutcome.Failed, (await TestServer.RunAsync(session, "SELECT grava()")).Outcome);
        Assert.AreEqual("10", await ReadAsync("SELECT valor FROM itens"));

        await TestServer.RunAsync(session, "UPDATE itens SET valor = 99");
        Assert.IsNotNull(session.Pending);
        await session.UndoAsync();
        Assert.AreEqual("10", await ReadAsync("SELECT valor FROM itens"));

        // E uma alteração desfeita não deixa a aba presa em uma transação.
        run = await TestServer.RunAsync(session, "VACUUM itens");
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
    }

    private static Task<string?> ReadAsync(string sql) => TestServer.ReadAsync(sql, Database);

    private static Task<DatabaseSession> ConnectAsync() => TestServer.ConnectAsync(TestServer.Settings(database: Database));
}
