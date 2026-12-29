using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Catalog;

namespace Querion.Postgres.Tests;

/// <summary>A árvore com um PostgreSQL de verdade.</summary>
[TestClass]
[DoNotParallelize]
public sealed class PostgresCatalogTests
{
    private const string Schema = "Fis\"cal ação" + TestServer.Suffix;
    private const string Quoted = "\"Fis\"\"cal ação" + TestServer.Suffix + "\"";
    private const string Simple = "querion_arvore" + TestServer.Suffix;

    private CatalogSession catalog = null!;

    [TestInitialize]
    public async Task Prepara()
    {
        TestServer.Require();
        await LimpaAsync();
        await TestServer.ExecuteAsync($"""
            CREATE SCHEMA {Simple};
            CREATE SCHEMA {Quoted};
            CREATE TABLE {Simple}.clientes (id serial PRIMARY KEY, nome varchar(100) NOT NULL, nascimento date);
            CREATE TABLE {Quoted}."Order" (
                pedido int, linha smallint, cliente int NOT NULL REFERENCES {Simple}.clientes (id), valor numeric(10,2) CHECK (valor > 0),
                "user" text, PRIMARY KEY (linha, pedido), UNIQUE (pedido));
            CREATE INDEX por_valor ON {Quoted}."Order" (valor DESC, (lower("user")));
            ALTER TABLE {Quoted}."Order" DROP COLUMN valor;
            ALTER TABLE {Quoted}."Order" ADD COLUMN valor numeric(10,2) CHECK (valor > 0);
            CREATE INDEX por_valor ON {Quoted}."Order" (valor DESC, (lower("user")));
            CREATE VIEW {Quoted}.resumo AS SELECT id, nome FROM {Simple}.clientes;
            CREATE MATERIALIZED VIEW {Simple}.guardada AS SELECT 1 AS n;
            CREATE FUNCTION {Simple}.soma(a int, b int DEFAULT 1) RETURNS int LANGUAGE sql AS $$ SELECT a + b; $$;
            CREATE FUNCTION {Simple}.soma(a text) RETURNS text LANGUAGE sql AS $$ SELECT a || 'ação'; $$;
            CREATE FUNCTION {Simple}.ao_gravar() RETURNS trigger LANGUAGE plpgsql AS $x$ BEGIN RETURN NEW; END $x$;
            CREATE AGGREGATE {Simple}.total(int) (SFUNC = int4pl, STYPE = int);
            CREATE TRIGGER gravou BEFORE INSERT ON {Simple}.clientes FOR EACH ROW EXECUTE PROCEDURE {Simple}.ao_gravar();
            """);
        catalog = new CatalogSession(new PostgresProvider(), TestServer.Settings());
    }

    [TestCleanup]
    public async Task Termina()
    {
        if (catalog is null) return;
        catalog.Dispose();
        await LimpaAsync();
    }

    [TestMethod]
    public async Task Lista_o_que_ha_no_banco()
    {
        Assert.Contains("postgres", await catalog.ListDatabasesAsync("postgres"));
        Assert.AreEqual($"{Schema}.Order:|{Simple}.clientes:", await ShowAsync(CatalogKind.Tables));
        Assert.AreEqual($"{Schema}.resumo:|{Simple}.guardada:materializada", await ShowAsync(CatalogKind.Views));
        Assert.AreEqual($"{Simple}.ao_gravar:()|{Simple}.soma:(a integer, b integer)|{Simple}.soma:(a text)", await ShowAsync(CatalogKind.Functions));
        Assert.AreEqual($"{Simple}.clientes_id_seq:", await ShowAsync(CatalogKind.Sequences));
        Assert.IsFalse((await ListAsync(CatalogKind.Tables)).Any(i => i.Schema is "pg_catalog" or "information_schema"));
    }

    [TestMethod]
    public async Task Descreve_uma_tabela()
    {
        var tables = await ListAsync(CatalogKind.Tables);
        var order = tables.Single(t => t.Schema == Schema);
        var clients = tables.Single(t => t.Schema == Simple);
        Assert.AreEqual(
            "pedido:PK, integer, não nulo|linha:PK, smallint, não nulo|cliente:FK, integer, não nulo|user:text, nulo|valor:numeric(10,2), nulo",
            await ShowAsync(order, CatalogKind.Columns));

        // Do PostgreSQL 18 em diante, o NOT NULL também é uma regra com nome, e já aparece nas colunas.
        Assert.AreEqual(
            $"Order_pkey:PRIMARY KEY (linha, pedido)|Order_pedido_key:UNIQUE (pedido)|Order_cliente_fkey:FOREIGN KEY (cliente) REFERENCES {Simple}.clientes(id)|"
                + "Order_valor_check:CHECK (valor > 0::numeric)",
            await ShowAsync(order, CatalogKind.Keys));
        StringAssert.Contains(await ShowAsync(order, CatalogKind.Indexes), "Order_pkey:único (linha, pedido)|por_valor:(valor DESC, lower(\"user\"))");
        Assert.AreEqual("gravou:", await ShowAsync(clients, CatalogKind.TableTriggers));
    }

    [TestMethod]
    public async Task O_que_a_arvore_escreve_roda()
    {
        var items = (await ListAsync(CatalogKind.Tables)).Concat(await ListAsync(CatalogKind.Views)).Where(i => i.Schema is Schema or Simple).ToList();
        Assert.HasCount(4, items);
        foreach (var item in items) await TestServer.ExecuteAsync(catalog.Catalog.WriteFirstRows(item));
        Assert.AreEqual($"{Simple}.clientes", catalog.Catalog.WriteName(items.Single(i => i.Name == "clientes")));
        Assert.AreEqual($"{Quoted}.\"Order\"", catalog.Catalog.WriteName(items.Single(i => i.Name == "Order")));

        // O código que a árvore abre pode ser executado de novo como está.
        var routines = (await ListAsync(CatalogKind.Functions)).Where(i => i.Schema == Simple).ToList();
        foreach (var item in routines.Concat(items.Where(i => i.Name == "resumo")))
        {
            var code = await catalog.ReadCodeAsync(item);
            StringAssert.StartsWith(code, "CREATE OR REPLACE ");
            await TestServer.ExecuteAsync(code!);
        }

        var clients = items.Single(i => i.Name == "clientes");
        var trigger = (await catalog.ListAsync(Folder(clients, CatalogKind.TableTriggers))).Single();
        var triggerCode = (await catalog.ReadCodeAsync(trigger))!;
        StringAssert.StartsWith(triggerCode, $"CREATE OR REPLACE FUNCTION {Simple}.ao_gravar()");
        StringAssert.Contains(triggerCode, "CREATE TRIGGER gravou BEFORE INSERT ON");
        await TestServer.ExecuteAsync(triggerCode);
    }

    /// <summary>Nenhum nome reservado pode sair sem aspas. Quem sabe quais são é o servidor.</summary>
    [TestMethod]
    public async Task As_palavras_reservadas_do_servidor_saem_com_aspas()
    {
        var words = (await TestServer.ReadAsync("SELECT string_agg(word, ' ') FROM pg_get_keywords() WHERE catcode IN ('R', 'T')"))!.Split(' ');
        Assert.IsGreaterThan(50, words.Length);
        var unquoted = words.Where(w => !catalog.Catalog.WriteName(new CatalogItem(CatalogKind.Column, "", "", w)).StartsWith("\"", StringComparison.Ordinal));
        Assert.AreEqual("", string.Join(" ", unquoted));
    }

    private static Task LimpaAsync() => TestServer.ExecuteAsync($"DROP SCHEMA IF EXISTS {Quoted} CASCADE; DROP SCHEMA IF EXISTS {Simple} CASCADE");

    private CatalogItem Folder(CatalogItem parent, CatalogKind kind) => catalog.Catalog.ListFolders(parent)!.Single(f => f.Kind == kind);

    private Task<IReadOnlyList<CatalogItem>> ListAsync(CatalogKind kind) =>
        catalog.ListAsync(Folder(new CatalogItem(CatalogKind.Database, "postgres", "", "postgres"), kind));

    /// <summary>Só os itens deste teste: outros testes usam o mesmo banco ao mesmo tempo.</summary>
    private async Task<string> ShowAsync(CatalogKind kind) =>
        string.Join("|", (await ListAsync(kind)).Where(i => i.Schema is Schema or Simple).Select(i => $"{i.Title}:{i.Detail}"));

    private async Task<string> ShowAsync(CatalogItem table, CatalogKind kind) =>
        string.Join("|", (await catalog.ListAsync(Folder(table, kind))).Select(i => $"{i.Title}:{i.Detail}"));
}
