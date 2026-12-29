using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core;
using Querion.Core.Catalog;
using Querion.Core.Execution;
using Querion.Core.Sql;

namespace Querion.SqlServer.Tests;

/// <summary>
/// Criar, mudar e apagar, em um SQL Server de verdade. O programa cria e apaga o próprio banco do teste, e quem confere é
/// outra conexão.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class StructureDbTests
{
    private const string Database = "Querion Estrutura";

    private const string Drop = "ALTER DATABASE [" + Database + "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE\nDROP DATABASE [" + Database + "]";

    /// <summary>Tudo o que o banco tem: objetos, colunas, código e índices.</summary>
    private const string Everything = """
        SELECT CAST((SELECT o.name, o.type, OBJECT_DEFINITION(o.object_id) AS code, (SELECT c.name, c.max_length FROM sys.columns c
            WHERE c.object_id = o.object_id ORDER BY c.name FOR XML PATH('c'), TYPE), (SELECT i.name FROM sys.indexes i
            WHERE i.object_id = o.object_id AND i.name LIKE 'IX%' FOR XML PATH('i'), TYPE)
            FROM sys.objects o WHERE o.is_ms_shipped = 0 ORDER BY o.name FOR XML PATH('o')) AS nvarchar(max))
        """;

    [ClassInitialize]
    public static void ExigeLocalDb(TestContext context) => LocalDb.Require();

    [TestInitialize]
    public async Task Prepara()
    {
        using var session = await ConnectAsync("master");
        if (session.Databases.Contains(Database)) await RunAsync(session, Drop);
        var created = await RunAsync(session, $"CREATE DATABASE [{Database}]");
        Assert.AreEqual($"Executado: CREATE DATABASE {Database}", created.Note!.Title);
        Assert.Contains(Database, session.Databases);
        Assert.IsNull(session.Pending);

        foreach (var sql in new[]
        {
            "CREATE TABLE dbo.Clientes (Id int IDENTITY PRIMARY KEY, Nome varchar(20) NOT NULL)",
            "CREATE TABLE dbo.Itens (Id int PRIMARY KEY, Cliente int NOT NULL CONSTRAINT FK_Cliente REFERENCES dbo.Clientes (Id), Valor int)",
            "INSERT dbo.Clientes VALUES ('Ana'), ('Bia'); INSERT dbo.Itens VALUES (1, 1, 10)",
            "CREATE PROCEDURE dbo.Fechar AS\nSELECT 1 AS a",
            "CREATE VIEW dbo.Resumo AS SELECT Nome FROM dbo.Clientes",
            "CREATE TRIGGER dbo.AoGravar ON dbo.Itens AFTER INSERT AS SET NOCOUNT ON",
        }) Execute(sql);
    }

    [ClassCleanup]
    public static async Task Limpa()
    {
        if (!LocalDb.IsInstalled) return;
        using var session = await ConnectAsync("master");
        if (session.Databases.Contains(Database)) await RunAsync(session, Drop);
        Assert.DoesNotContain(Database, session.Databases);
    }

    [TestMethod]
    [DataRow("CREATE TABLE dbo.Nova (Id int)\nGO\nINSERT dbo.Nova VALUES (1)")]
    [DataRow("ALTER TABLE dbo.Itens ADD Nota varchar(10) NOT NULL DEFAULT ''")]
    [DataRow("ALTER TABLE dbo.Clientes ALTER COLUMN Nome varchar(200) NOT NULL")]
    [DataRow("ALTER TABLE dbo.Itens DROP COLUMN Valor")]
    [DataRow("DROP TABLE dbo.Itens")]
    [DataRow("TRUNCATE TABLE dbo.Itens")]
    [DataRow("SELECT * INTO dbo.Copia FROM dbo.Clientes")]
    [DataRow("CREATE UNIQUE INDEX IX_Nome ON dbo.Clientes (Nome)")]
    [DataRow("ALTER PROCEDURE dbo.Fechar @Id int AS\nBEGIN\n  UPDATE dbo.Itens SET Valor = 0 WHERE Id = @Id;\nEND")]
    [DataRow("DROP PROCEDURE dbo.Fechar")]
    [DataRow("CREATE PROCEDURE dbo.Outra AS SELECT 1\nGO\nCREATE TRIGGER dbo.Outro ON dbo.Clientes FOR DELETE AS ROLLBACK\nGO\nCREATE FUNCTION dbo.F() RETURNS int AS BEGIN RETURN 1 END")]
    [DataRow("ALTER VIEW dbo.Resumo AS SELECT Id FROM dbo.Clientes")]
    [DataRow("ALTER TRIGGER dbo.AoGravar ON dbo.Itens AFTER INSERT AS SELECT 1")]
    [DataRow("CREATE SCHEMA fiscal\nGO\nCREATE TABLE fiscal.Notas (Id int)\nGO\nGRANT SELECT ON SCHEMA::fiscal TO public")]
    [DataRow("SET ANSI_NULLS ON\nGO\nSET QUOTED_IDENTIFIER ON\nGO\nCREATE PROCEDURE dbo.Outra AS SELECT 1")]
    public async Task Estrutura_so_vale_depois_de_confirmar(string script)
    {
        var before = Read(Everything) + Rows();
        using (var session = await ConnectAsync())
        {
            var run = await RunAsync(session, script);
            Assert.IsNotNull(session.Pending, run.Note?.Original);
            Assert.AreEqual(ChangeResult.Undone, (await session.UndoAsync()).Result);
            Assert.AreEqual(before, Read(Everything) + Rows());

            // Fechar a aba sem decidir também desfaz.
            await RunAsync(session, script);
            Assert.IsNotNull(session.Pending);
        }

        Assert.AreEqual(before, Read(Everything) + Rows());
        using (var session = await ConnectAsync())
        {
            await RunAsync(session, script);
            Assert.AreEqual(ChangeResult.Saved, (await session.ConfirmAsync()).Result);
        }

        Assert.AreNotEqual(before, Read(Everything) + Rows());
    }

    /// <summary>O que o menu da árvore escreve funciona como está.</summary>
    [TestMethod]
    public async Task Os_modelos_da_arvore_rodam()
    {
        using var catalog = new CatalogSession(new SqlServerProvider(), new ConnectionSettings(LocalDb.Server));
        using var session = await ConnectAsync();
        var database = new CatalogItem(CatalogKind.Database, Database, "", Database);
        var folders = catalog.Catalog.ListFolders(database)!;
        var table = (await catalog.ListAsync(folders.Single(f => f.Kind == CatalogKind.Tables)))[0];
        var templates = folders.Append(table).Concat(catalog.Catalog.ListFolders(table)!).SelectMany(catalog.Catalog.ListTemplates).ToList();
        Assert.IsGreaterThanOrEqualTo(7, templates.Count);
        foreach (var template in templates.GroupBy(t => t.Text).Select(g => g.First()))
        {
            var run = await RunAsync(session, template.Text.Replace("Coluna)", "Nome)"));
            Assert.IsNotNull(session.Pending, $"{template.Title}: {run.Note?.Original}");
            await session.ConfirmAsync();
        }

        Assert.AreEqual("CREATE DATABASE NovoBanco", catalog.Catalog.ListTemplates(database).Single().Text);
    }

    [TestMethod]
    [DataRow("CREATE PROCEDURE dbo.Nova AS\nBEGIN\n  SELEC 1;\nEND", 3)]
    [DataRow("SELECT 1\nGO\nCREATE PROCEDURE dbo.Nova AS\n\nSELECT NaoExiste FROM dbo.Clientes", 5)]
    [DataRow("ALTER TRIGGER dbo.AoGravar ON dbo.Itens AFTER INSERT AS\nSELECT 1\nFROM", 3)]
    [DataRow("CREATE TABLE dbo.Nova (\n  Id int,\n  Id int)", 1)]
    public async Task O_erro_no_codigo_aponta_a_linha_do_editor(string script, int line)
    {
        using var session = await ConnectAsync();
        var run = await RunAsync(session, script);
        Assert.AreEqual(QueryOutcome.Failed, run.Outcome);
        Assert.AreEqual(line, run.Note!.Line, run.Note.Original);
        Assert.IsNull(session.Pending);
    }

    [TestMethod]
    public async Task O_erro_dentro_de_uma_procedure_guardada_nao_aponta_linha()
    {
        Execute("CREATE PROCEDURE dbo.Falha AS\n\n\nSELECT 1 / 0");
        using var session = await ConnectAsync();
        Assert.IsNull((await RunAsync(session, "EXEC dbo.Falha")).Note!.Line);
    }

    [TestMethod]
    [DataRow("CREATE TABLE dbo.Clientes (Id int)", "Já existe um item chamado “Clientes”")]
    [DataRow("CREATE PROCEDURE dbo.Fechar AS SELECT 1", "Já existe um item chamado “Fechar”")]
    [DataRow("DROP TABLE dbo.NaoExiste", "“dbo.NaoExiste” não existe, ou você não tem acesso a ele")]
    [DataRow("DROP TABLE dbo.Clientes", "Outra tabela depende de “dbo.Clientes”")]
    [DataRow("TRUNCATE TABLE dbo.Clientes", "Outra tabela depende de “dbo.Clientes”")]
    [DataRow("ALTER TABLE dbo.Itens DROP COLUMN Cliente", "“FK_Cliente” depende desta coluna")]
    [DataRow("ALTER TABLE dbo.Itens ADD Nota int NOT NULL", "A coluna nova precisa aceitar vazio ou ter um valor padrão")]
    [DataRow("ALTER TABLE dbo.Itens ADD Valor int", "A coluna “Valor” já existe")]
    [DataRow("CREATE UNIQUE INDEX IX ON dbo.Clientes (Nome)", "Há valores repetidos nessas colunas")]
    [DataRow("SELECT 1 CREATE VIEW dbo.X AS SELECT 1 AS a", "Este comando precisa ser o primeiro do lote")]
    [DataRow("DELETE dbo.Clientes WHERE Id = 1", "A alteração não passa em uma regra do banco (FK_Cliente)")]
    [DataRow("CREATE DATABASE master", "Já existe um banco chamado “master”")]
    [DataRow("DROP DATABASE [" + Database + "]", "O banco está em uso")]
    [DataRow("BACKUP DATABASE [" + Database + "] TO DISK = 'Q:\\nao\\existe.bak'", "O servidor não conseguiu usar esse arquivo")]
    public async Task Explica_o_que_o_servidor_recusou(string script, string title)
    {
        Execute("INSERT dbo.Clientes VALUES ('Bia')");
        var before = Read(Everything);
        using var session = await ConnectAsync();
        var run = await RunAsync(session, script);
        Assert.AreEqual(QueryOutcome.Failed, run.Outcome);
        Assert.AreEqual(title, run.Note!.Title, run.Note.Original);
        Assert.IsNull(session.Pending);
        Assert.AreEqual(before, Read(Everything));
    }

    /// <summary>A árvore solta o banco antes de um comando que precisa dele sozinho.</summary>
    [TestMethod]
    public async Task Apaga_um_banco_que_a_arvore_tinha_aberto()
    {
        using var catalog = new CatalogSession(new SqlServerProvider(), new ConnectionSettings(LocalDb.Server));
        var tables = catalog.Catalog.ListFolders(new CatalogItem(CatalogKind.Database, Database, "", Database))!.Single(f => f.Kind == CatalogKind.Tables);
        Assert.HasCount(2, await catalog.ListAsync(tables));
        using var session = await ConnectAsync("master");
        await catalog.CloseAsync();
        var run = await RunAsync(session, $"DROP DATABASE [{Database}]");
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        Assert.DoesNotContain(Database, session.Databases);
        Assert.AreEqual("", LocalDb.Execute($"SELECT ISNULL(DB_NAME(DB_ID('{Database}')), '')"));
    }

    [TestMethod]
    public async Task Depois_de_um_comando_sem_volta_a_aba_continua_protegida()
    {
        using var session = await ConnectAsync();
        var run = await RunAsync(session, $"ALTER DATABASE [{Database}] SET RECOVERY SIMPLE\nDBCC CHECKDB WITH NO_INFOMSGS");
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        Assert.AreEqual("SIMPLE", LocalDb.Execute($"SELECT recovery_model_desc FROM sys.databases WHERE name = '{Database}'"));

        await RunAsync(session, "UPDATE dbo.Itens SET Valor = 99 WHERE Id = 1");
        Assert.IsNotNull(session.Pending);
        await session.UndoAsync();
        Assert.AreEqual("10", Read("SELECT CAST(Valor AS varchar(9)) FROM dbo.Itens"));

        // E uma alteração desfeita não deixa a aba presa em uma transação.
        run = await RunAsync(session, $"ALTER DATABASE [{Database}] SET RECOVERY FULL");
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
    }

    private static string Rows() => Read("SELECT CONCAT((SELECT COUNT(*) FROM dbo.Clientes), '/', (SELECT SUM(row_count) FROM sys.dm_db_partition_stats WHERE index_id < 2 AND OBJECT_SCHEMA_NAME(object_id) = 'dbo'))");

    private static string Read(string sql) => Execute(sql)?.ToString() ?? "";

    /// <summary>Executa por fora do programa, no banco do teste.</summary>
    private static object? Execute(string sql)
    {
        using var connection = LocalDb.Open();
        connection.ChangeDatabase(Database);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static Task<DatabaseSession> ConnectAsync(string database = Database) =>
        DatabaseSession.ConnectAsync(new SqlServerProvider(), new ConnectionSettings(LocalDb.Server, database), CancellationToken.None);

    private static async Task<QueryRun> RunAsync(DatabaseSession session, string script)
    {
        var plan = TSqlDialect.Instance.CreatePlan(script, 1);
        Assert.IsNull(plan.Problem, plan.Problem?.Title);
        plan.Authorize();
        var run = session.Start(plan, 1000);
        await run.Completion;
        return run;
    }
}
