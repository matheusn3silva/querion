using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Catalog;
using Querion.Core.Execution;
using Querion.Oracle.Sql;

namespace Querion.Oracle.Tests;

/// <summary>
/// Criar, mudar e apagar, em um Oracle de verdade. Aqui tudo vale na hora, então o que importa é o usuário autorizar antes e
/// o programa contar direito o que aconteceu.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class StructureDbTests : OracleTest
{
    private const string Schema = "QUERION_ESTRUTURA";

    protected override void Prepare()
    {
        TestServer.Drop($"USER {Schema} CASCADE");
        TestServer.Execute(
            $"CREATE USER {Schema} IDENTIFIED BY \"exemplo\"",
            $"GRANT UNLIMITED TABLESPACE TO {Schema}",
            $"CREATE TABLE {Schema}.clientes (id NUMBER CONSTRAINT pk_clientes PRIMARY KEY, nome VARCHAR2(20) NOT NULL)",
            $"CREATE TABLE {Schema}.itens (id NUMBER, cliente NUMBER CONSTRAINT fk_cliente REFERENCES {Schema}.clientes (id), valor NUMBER)",
            $"INSERT INTO {Schema}.clientes VALUES (1, 'Ana')",
            $"INSERT INTO {Schema}.itens VALUES (1, 1, 10)");
    }

    [TestCleanup]
    public void Termina()
    {
        if (TestServer.Address.Length > 0) TestServer.Drop($"USER {Schema} CASCADE");
    }

    [TestMethod]
    public async Task Cria_muda_e_apaga()
    {
        using var session = await ConnectAsync();
        await ExecuteAsync(session, "CREATE TABLE nova (id NUMBER(10) PRIMARY KEY, nome VARCHAR2(20))");
        await ExecuteAsync(session, "ALTER TABLE nova ADD (criado DATE DEFAULT SYSDATE NOT NULL); ALTER TABLE nova MODIFY (nome VARCHAR2(200))");
        await ExecuteAsync(session, "CREATE INDEX ix_nome ON nova (nome); COMMENT ON TABLE nova IS 'Quem compra'; CREATE SEQUENCE numeros;");
        Assert.AreEqual("ID NUMBER 22, NOME VARCHAR2 200, CRIADO DATE 7", TestServer.Read(
            $"SELECT LISTAGG(column_name || ' ' || data_type || ' ' || data_length, ', ') WITHIN GROUP (ORDER BY column_id) FROM all_tab_columns WHERE owner = '{Schema}' AND table_name = 'NOVA'"));
        await ExecuteAsync(session, "CREATE OR REPLACE PROCEDURE fechar (p NUMBER) IS\nBEGIN\n  UPDATE itens SET valor = p;\nEND;\n/\nCREATE OR REPLACE VIEW resumo AS SELECT nome FROM clientes;");
        await ExecuteAsync(session, "CREATE OR REPLACE TRIGGER ao_gravar BEFORE INSERT ON nova FOR EACH ROW\nBEGIN\n  :NEW.nome := UPPER(:NEW.nome);\nEND;\n/");
        Assert.AreEqual("AO_GRAVAR FECHAR RESUMO", TestServer.Read(
            $"SELECT LISTAGG(object_name, ' ') WITHIN GROUP (ORDER BY object_name) FROM all_objects WHERE owner = '{Schema}' AND object_type IN ('PROCEDURE', 'TRIGGER', 'VIEW') AND status = 'VALID'"));

        // A procedure criada usa a confirmação de sempre.
        await TestServer.RunAsync(session, "INSERT INTO nova (id, nome) VALUES (1, 'ana'); BEGIN fechar(99); END;");
        Assert.IsNotNull(session.Pending);
        await session.UndoAsync();
        Assert.AreEqual("0", TestServer.Read($"SELECT COUNT(*) FROM {Schema}.nova"));
        Assert.AreEqual("10", TestServer.Read($"SELECT valor FROM {Schema}.itens"));

        await ExecuteAsync(session, "DROP TRIGGER ao_gravar; DROP PROCEDURE fechar; DROP VIEW resumo; TRUNCATE TABLE itens; DROP TABLE nova PURGE; DROP SEQUENCE numeros;");
        Assert.AreEqual("0", TestServer.Read($"SELECT COUNT(*) FROM {Schema}.itens"));
        Assert.AreEqual("2", TestServer.Read($"SELECT COUNT(*) FROM all_objects WHERE owner = '{Schema}' AND object_type NOT IN ('INDEX', 'LOB')"));
    }

    /// <summary>O que o menu da árvore escreve funciona como está.</summary>
    [TestMethod]
    public async Task Os_modelos_da_arvore_rodam()
    {
        using var catalog = new CatalogSession(new OracleProvider(), TestServer.Settings());
        using var session = await ConnectAsync();
        var folders = catalog.Catalog.ListFolders(new CatalogItem(CatalogKind.Database, Schema, "", Schema))!;
        var table = (await catalog.ListAsync(folders.Single(f => f.Kind == CatalogKind.Tables)))[0];
        var templates = folders.Append(table).Concat(catalog.Catalog.ListFolders(table)!)
            .Where(folder => folder.Kind != CatalogKind.Triggers).SelectMany(catalog.Catalog.ListTemplates).ToList();
        Assert.IsGreaterThanOrEqualTo(8, templates.Count);
        foreach (var template in templates.GroupBy(t => t.Text).Select(g => g.First())) await ExecuteAsync(session, template.Text.Replace("(COLUNA)", "(NOME)"));
        Assert.AreEqual("0", TestServer.Read($"SELECT COUNT(*) FROM all_objects WHERE owner = '{Schema}' AND status = 'INVALID'"));
        Assert.AreEqual("2", TestServer.Read($"SELECT COUNT(*) FROM all_objects WHERE owner = '{Schema}' AND object_name = 'NOVO_PACKAGE'"));
    }

    /// <summary>O servidor aceita e guarda o código com erro. Quem precisa contar é o programa.</summary>
    [TestMethod]
    [DataRow("SELECT 1 FROM dual;\nCREATE OR REPLACE PROCEDURE fechar IS\nBEGIN\n  nao_existe;\nEND;\n/", "FECHAR", 4)]
    [DataRow("CREATE OR REPLACE\nFUNCTION soma RETURN NUMBER IS\n  x NUMBER\nBEGIN\n  RETURN 1;\nEND;", "SOMA", 4)]
    [DataRow("CREATE OR REPLACE TRIGGER ao_gravar\nBEFORE INSERT ON itens\nFOR EACH ROW\nBEGIN\n  :NEW.nao_existe := 1;\nEND;\n/", "AO_GRAVAR", 5)]
    [DataRow("CREATE OR REPLACE TRIGGER ao_gravar\nBEFORE INSERT ON itens\nFOR EACH ROW\nDECLARE\n  x NUMBER;\nBEGIN\n  nao_existe;\nEND;\n/", "AO_GRAVAR", 7)]
    [DataRow("CREATE OR REPLACE PACKAGE vendas IS\n  PROCEDURE abrir;\nEND;\n/\nCREATE OR REPLACE PACKAGE BODY vendas IS\n  PROCEDURE abrir IS BEGIN\n    nao_existe;\n  END;\nEND;\n/", "VENDAS", 7)]
    public async Task Codigo_com_erro_aponta_a_linha_do_editor(string script, string name, int line)
    {
        using var session = await ConnectAsync();
        var run = await TestServer.RunAsync(session, script);
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        Assert.IsTrue(run.Note!.IsProblem);
        Assert.AreEqual($"O código de {name} tem um erro", run.Note.Title);
        Assert.AreEqual(line, run.Note.Line, run.Note.Original);
        StringAssert.StartsWith(run.Note.Original, "PL");
    }

    [TestMethod]
    [DataRow("CREATE TABLE clientes (id NUMBER)", "Já existe um item com esse nome")]
    [DataRow("DROP TABLE clientes", "Outra tabela depende desta")]
    [DataRow("CREATE INDEX ix ON clientes (id)", "Já existe um índice para essas colunas")]
    [DataRow("DROP PROCEDURE nao_existe", "Não existe um item com esse nome")]
    [DataRow("ALTER TABLE itens ADD (valor NUMBER)", "A coluna já existe")]
    [DataRow("ALTER TABLE itens ADD (nota NUMBER NOT NULL)", "A coluna nova precisa aceitar vazio ou ter um valor padrão")]
    [DataRow("DROP USER " + Schema, "Este usuário ainda tem tabelas ou códigos")]
    [DataRow("CREATE TABLE nova (id TIPO_ERRADO)", null)]
    public async Task Explica_o_que_o_servidor_recusou(string script, string? title)
    {
        using var session = await ConnectAsync();
        var run = await TestServer.RunAsync(session, script);
        Assert.AreEqual(QueryOutcome.Failed, run.Outcome);
        if (title is not null) Assert.AreEqual(title, run.Note!.Title, run.Note.Original);
        Assert.IsNull(session.Pending);
    }

    /// <summary>Uma alteração à espera da confirmação seria gravada junto. Nada pode ser enviado.</summary>
    [TestMethod]
    public async Task Estrutura_nao_grava_a_alteracao_pendente()
    {
        using var session = await ConnectAsync();
        await TestServer.RunAsync(session, "UPDATE itens SET valor = 99 WHERE id = 1");
        Assert.IsNotNull(session.Pending);
        Assert.AreEqual(QueryOutcome.Blocked, (await TestServer.RunAsync(session, "CREATE TABLE nova (id NUMBER)")).Outcome);
        Assert.IsNotNull(session.Pending);
        await session.UndoAsync();
        Assert.AreEqual("10", TestServer.Read($"SELECT valor FROM {Schema}.itens"));
        Assert.AreEqual("0", TestServer.Read($"SELECT COUNT(*) FROM all_tables WHERE owner = '{Schema}' AND table_name = 'NOVA'"));
    }

    /// <summary>Um SELECT no meio de um script de estrutura não pode gravar, e a aba volta a ser protegida no fim.</summary>
    [TestMethod]
    public async Task Depois_da_estrutura_a_aba_continua_protegida()
    {
        TestServer.Execute($"CREATE OR REPLACE FUNCTION {Schema}.grava RETURN NUMBER IS BEGIN UPDATE {Schema}.itens SET valor = 99; RETURN 1; END;");
        using var session = await ConnectAsync();
        var run = await TestServer.RunAsync(session, "CREATE TABLE nova (id NUMBER); SELECT grava FROM dual; CREATE TABLE outra (id NUMBER);");
        Assert.AreEqual(QueryOutcome.Failed, run.Outcome);
        Assert.AreEqual("10", TestServer.Read($"SELECT valor FROM {Schema}.itens"));
        Assert.AreEqual("NOVA", TestServer.Read($"SELECT MAX(table_name) FROM all_tables WHERE owner = '{Schema}' AND table_name IN ('NOVA', 'OUTRA')"));

        await TestServer.RunAsync(session, "UPDATE itens SET valor = 99");
        Assert.IsNotNull(session.Pending);
        await session.UndoAsync();
        Assert.AreEqual("10", TestServer.Read($"SELECT valor FROM {Schema}.itens"));
    }

    [TestMethod]
    public async Task Um_usuario_criado_aparece_na_lista()
    {
        using var session = await TestServer.ConnectAsync();
        await ExecuteAsync(session, $"DROP USER {Schema} CASCADE");
        Assert.DoesNotContain(Schema, session.Databases);
        await ExecuteAsync(session, $"CREATE USER {Schema} IDENTIFIED BY \"exemplo\"; GRANT CREATE SESSION, CREATE TABLE TO {Schema};");
        Assert.Contains(Schema, session.Databases);
    }

    /// <summary>Entra no esquema do teste, sem depender da senha dele.</summary>
    private static async Task<DatabaseSession> ConnectAsync()
    {
        var session = await TestServer.ConnectAsync();
        await TestServer.RunAsync(session, $"ALTER SESSION SET CURRENT_SCHEMA = {Schema}");
        Assert.AreEqual(Schema, session.Database);
        return session;
    }

    private static async Task ExecuteAsync(DatabaseSession session, string script)
    {
        var plan = OracleDialect.Instance.CreatePlan(script, 1);
        Assert.IsFalse(plan.IsAuthorized, "O usuário precisa autorizar antes.");
        var run = await TestServer.RunAsync(session, script);
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        Assert.IsFalse(run.Note!.IsProblem, run.Note.Original);
        StringAssert.StartsWith(run.Note.Title, "Executado: ");
        Assert.IsNull(session.Pending);
    }
}
