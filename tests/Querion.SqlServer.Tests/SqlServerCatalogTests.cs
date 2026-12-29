using System.Collections.Generic;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core;
using Querion.Core.Catalog;

namespace Querion.SqlServer.Tests;

/// <summary>A árvore com um SQL Server de verdade.</summary>
[TestClass]
[DoNotParallelize]
public sealed class SqlServerCatalogTests
{
    private const string Database = "Querion Catálogo ]'x";

    private static readonly string Quoted = $"[{Database.Replace("]", "]]")}]";

    private CatalogSession catalog = null!;

    [ClassInitialize]
    public static void Prepara(TestContext context)
    {
        LocalDb.Require();
        Limpa();
        LocalDb.Execute("CREATE DATABASE " + Quoted);
        Run("CREATE SCHEMA [fis cal]");
        Run("""
            CREATE TABLE dbo.Clientes (Id int IDENTITY PRIMARY KEY, Nome nvarchar(100) NOT NULL, Nascimento date NULL);
            CREATE TABLE [fis cal].[Itens do ]]pedido'] (
                Pedido int NOT NULL, Linha smallint NOT NULL, Cliente int NOT NULL,
                Valor decimal(10, 2) NOT NULL, Texto varchar(max) NULL, Quando datetime2(3) NULL, Dobro AS Valor * 2,
                CONSTRAINT PK_Itens PRIMARY KEY (Linha, Pedido),
                CONSTRAINT UQ_Itens UNIQUE (Pedido),
                CONSTRAINT FK_Itens_Clientes FOREIGN KEY (Cliente) REFERENCES dbo.Clientes (Id));
            CREATE INDEX IX_Valor ON [fis cal].[Itens do ]]pedido'] (Valor, Quando DESC) INCLUDE (Texto);
            """);
        Run("CREATE VIEW dbo.Resumo AS SELECT Id, Nome FROM dbo.Clientes");
        Run("CREATE PROCEDURE dbo.[Fechar ação] @id int AS\nSELECT 'ação' AS a -- fim");
        Run("CREATE PROCEDURE dbo.Secreta WITH ENCRYPTION AS SELECT 1");
        Run("CREATE FUNCTION dbo.Soma (@a int) RETURNS int AS BEGIN RETURN @a + 1 END");
        Run("CREATE TRIGGER dbo.AoGravar ON dbo.Clientes AFTER INSERT AS SELECT 1");
        Run("DISABLE TRIGGER dbo.AoGravar ON dbo.Clientes");
    }

    [ClassCleanup]
    public static void Limpa()
    {
        // A limpeza roda mesmo quando a preparação desistiu por falta do LocalDB.
        if (LocalDb.IsInstalled) LocalDb.Execute(
            $"IF DB_ID(N'{Database.Replace("'", "''")}') IS NOT NULL BEGIN ALTER DATABASE {Quoted} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {Quoted} END");
    }

    [TestInitialize]
    public void Abre() => catalog = new CatalogSession(new SqlServerProvider(), new ConnectionSettings(LocalDb.Server));

    [TestCleanup]
    public void Fecha() => catalog.Dispose();

    [TestMethod]
    public async Task Lista_o_que_ha_no_banco()
    {
        Assert.Contains(Database, await catalog.ListDatabasesAsync("master"));
        Assert.AreEqual("dbo.Clientes|fis cal.Itens do ]pedido'", await TitlesAsync(CatalogKind.Tables));
        Assert.AreEqual("dbo.Resumo", await TitlesAsync(CatalogKind.Views));
        Assert.AreEqual("dbo.Fechar ação|dbo.Secreta", await TitlesAsync(CatalogKind.Procedures));
        Assert.AreEqual("dbo.Soma", await TitlesAsync(CatalogKind.Functions));
        await catalog.ListAsync(new CatalogItem(CatalogKind.Tables, "master", "", ""));
    }

    [TestMethod]
    public async Task Descreve_uma_tabela()
    {
        var tables = await ListAsync(CatalogKind.Tables);
        Assert.AreEqual(
            "Id: PK, int, identity, não nulo|Nome: nvarchar(100), não nulo|Nascimento: date, nulo",
            await DetailsAsync(tables[0], CatalogKind.Columns));
        Assert.AreEqual("AoGravar: desativada", await DetailsAsync(tables[0], CatalogKind.TableTriggers));
        var columns = await DetailsAsync(tables[1], CatalogKind.Columns);
        StringAssert.StartsWith(
            columns,
            "Pedido: PK, int, não nulo|Linha: PK, smallint, não nulo|Cliente: FK, int, não nulo|Valor: decimal(10,2), não nulo|"
                + "Texto: varchar(max), nulo|Quando: datetime2(3), nulo|Dobro: ");
        StringAssert.Contains(columns, ", calculada");
        Assert.AreEqual(
            "PK_Itens: PK (Linha, Pedido)|UQ_Itens: única (Pedido)|FK_Itens_Clientes: FK (Cliente) -> dbo.Clientes",
            await DetailsAsync(tables[1], CatalogKind.Keys));
        Assert.AreEqual(
            "IX_Valor: (Valor, Quando)|PK_Itens: único (Linha, Pedido)|UQ_Itens: único (Pedido)",
            await DetailsAsync(tables[1], CatalogKind.Indexes));
    }

    [TestMethod]
    public async Task O_que_a_arvore_escreve_roda()
    {
        foreach (var kind in new[] { CatalogKind.Tables, CatalogKind.Views })
        {
            foreach (var item in await ListAsync(kind)) Run(catalog.Catalog.WriteFirstRows(item));
        }

        var procedures = await ListAsync(CatalogKind.Procedures);
        var code = await catalog.ReadCodeAsync(procedures[0]);
        Assert.AreEqual("ALTER PROCEDURE dbo.[Fechar ação] @id int AS\nSELECT 'ação' AS a -- fim", code);
        Run(code!);
        Assert.IsNull(await catalog.ReadCodeAsync(procedures[1]));
        var trigger = (await catalog.ListAsync(Folder((await ListAsync(CatalogKind.Tables))[0], CatalogKind.TableTriggers))).Single();
        code = await catalog.ReadCodeAsync(trigger);
        StringAssert.StartsWith(code, "ALTER TRIGGER dbo.AoGravar");
        Run(code!);
    }

    /// <summary>Criar uma tabela trava as visões do banco até confirmar. A árvore avisa, em vez de esperar para sempre.</summary>
    [TestMethod]
    public async Task Uma_estrutura_pendente_em_outra_sessao_nao_prende_a_arvore()
    {
        using var other = LocalDb.Open();
        using var command = other.CreateCommand();
        command.CommandText = $"USE {Quoted}; BEGIN TRANSACTION; CREATE TABLE dbo.Nova (Id int)";
        command.ExecuteNonQuery();
        var clock = Stopwatch.StartNew();
        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => ListAsync(CatalogKind.Tables));
        Assert.IsLessThan(15, clock.Elapsed.TotalSeconds);
        Assert.AreEqual("Os dados estão em uso por outra sessão", catalog.Describe(error, Database).Title);
        command.CommandText = "ROLLBACK";
        command.ExecuteNonQuery();
        Assert.HasCount(2, await ListAsync(CatalogKind.Tables));
    }

    private static void Run(string sql)
    {
        using var connection = LocalDb.Open();
        connection.ChangeDatabase(Database);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private CatalogItem Folder(CatalogItem parent, CatalogKind kind) => catalog.Catalog.ListFolders(parent)!.Single(f => f.Kind == kind);

    private Task<IReadOnlyList<CatalogItem>> ListAsync(CatalogKind kind) =>
        catalog.ListAsync(Folder(new CatalogItem(CatalogKind.Database, Database, "", Database), kind));

    private async Task<string> TitlesAsync(CatalogKind kind) => string.Join("|", (await ListAsync(kind)).Select(i => i.Title));

    private async Task<string> DetailsAsync(CatalogItem table, CatalogKind kind) =>
        string.Join("|", (await catalog.ListAsync(Folder(table, kind))).Select(i => $"{i.Title}: {i.Detail}"));
}
