using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Catalog;

namespace Querion.Oracle.Tests;

/// <summary>A árvore com um Oracle de verdade.</summary>
[TestClass]
[DoNotParallelize]
public sealed class OracleCatalogTests : OracleTest
{
    private const string Schema = "QUERION_ARVORE";

    private CatalogSession catalog = null!;

    protected override void Prepare()
    {
        TestServer.Drop($"USER {Schema} CASCADE");
        TestServer.Execute(
            $"CREATE USER {Schema} IDENTIFIED BY \"exemplo\"",
            $"GRANT UNLIMITED TABLESPACE TO {Schema}",
            $"CREATE TABLE {Schema}.clientes (id NUMBER CONSTRAINT pk_clientes PRIMARY KEY, nome VARCHAR2(100) NOT NULL, apelido VARCHAR2(50 CHAR), nascimento DATE)",
            $"""
            CREATE TABLE {Schema}."Itens d'ação" (
                pedido INTEGER, linha NUMBER(4), cliente NUMBER NOT NULL, valor NUMBER(10,2), "Order" NVARCHAR2(20), quando TIMESTAMP(3),
                CONSTRAINT pk_itens PRIMARY KEY (linha, pedido), CONSTRAINT uq_itens UNIQUE (pedido),
                CONSTRAINT fk_itens FOREIGN KEY (cliente) REFERENCES {Schema}.clientes (id))
            """,
            $"CREATE INDEX {Schema}.ix_valor ON {Schema}.\"Itens d'ação\" (valor, cliente)",
            $"CREATE VIEW {Schema}.resumo AS SELECT id, nome, 'ação' AS texto FROM {Schema}.clientes",
            $"CREATE SEQUENCE {Schema}.numeros",
            $"CREATE PROCEDURE {Schema}.fechar (codigo NUMBER) IS\nBEGIN\n  NULL; -- ação\nEND;",
            $"CREATE FUNCTION {Schema}.soma (a NUMBER) RETURN NUMBER IS\nBEGIN\n  RETURN a + 1;\nEND;",
            $"CREATE PACKAGE {Schema}.vendas IS\n  PROCEDURE abrir;\nEND vendas;",
            $"CREATE PACKAGE BODY {Schema}.vendas IS\n  PROCEDURE abrir IS BEGIN NULL; END;\nEND vendas;",
            $"CREATE TRIGGER {Schema}.gravou BEFORE INSERT ON {Schema}.clientes FOR EACH ROW\nBEGIN\n  :NEW.nome := UPPER(:NEW.nome);\nEND;",
            $"ALTER TRIGGER {Schema}.gravou DISABLE");
        catalog = new CatalogSession(new OracleProvider(), TestServer.Settings());
    }

    [TestCleanup]
    public void Termina()
    {
        if (catalog is null) return;
        catalog.Dispose();
        TestServer.Drop($"USER {Schema} CASCADE");
    }

    [TestMethod]
    public async Task Lista_o_que_ha_no_esquema()
    {
        Assert.Contains(Schema, await catalog.ListDatabasesAsync("SYSTEM"));
        Assert.AreEqual("CLIENTES:|Itens d'ação:", await ShowAsync(CatalogKind.Tables));
        Assert.AreEqual("RESUMO:", await ShowAsync(CatalogKind.Views));
        Assert.AreEqual("FECHAR:", await ShowAsync(CatalogKind.Procedures));
        Assert.AreEqual("SOMA:", await ShowAsync(CatalogKind.Functions));
        Assert.AreEqual("VENDAS:", await ShowAsync(CatalogKind.Packages));
        Assert.AreEqual("NUMEROS:", await ShowAsync(CatalogKind.Sequences));
        Assert.AreEqual("GRAVOU:CLIENTES, desativada", await ShowAsync(CatalogKind.Triggers));
        TestServer.Execute($"CREATE OR REPLACE PROCEDURE {Schema}.fechar IS\nBEGIN\n  nao_existe;\nEND;");
        Assert.AreEqual("FECHAR:com erro", await ShowAsync(CatalogKind.Procedures));
    }

    [TestMethod]
    public async Task Descreve_uma_tabela()
    {
        var tables = await ListAsync(CatalogKind.Tables);
        Assert.AreEqual(
            "ID:PK, NUMBER, não nulo|NOME:VARCHAR2(100), não nulo|APELIDO:VARCHAR2(50 CHAR), nulo|NASCIMENTO:DATE, nulo",
            await ShowAsync(tables[0], CatalogKind.Columns));
        Assert.AreEqual("GRAVOU:desativada", await ShowAsync(tables[0], CatalogKind.TableTriggers));
        Assert.AreEqual(
            "PEDIDO:PK, NUMBER(38), não nulo|LINHA:PK, NUMBER(4), não nulo|CLIENTE:FK, NUMBER, não nulo|VALOR:NUMBER(10,2), nulo|"
                + "Order:NVARCHAR2(20 CHAR), nulo|QUANDO:TIMESTAMP(3), nulo",
            await ShowAsync(tables[1], CatalogKind.Columns));
        Assert.AreEqual(
            "PK_ITENS:PK (LINHA, PEDIDO)|UQ_ITENS:única (PEDIDO)|FK_ITENS:FK (CLIENTE) -> CLIENTES", await ShowAsync(tables[1], CatalogKind.Keys));
        Assert.AreEqual(
            "IX_VALOR:(VALOR, CLIENTE)|PK_ITENS:único (LINHA, PEDIDO)|UQ_ITENS:único (PEDIDO)", await ShowAsync(tables[1], CatalogKind.Indexes));
    }

    [TestMethod]
    public async Task O_que_a_arvore_escreve_roda()
    {
        foreach (var kind in new[] { CatalogKind.Tables, CatalogKind.Views })
        {
            foreach (var item in await ListAsync(kind))
            {
                TestServer.WaitUntilReadable(catalog.Catalog.WriteName(item));
                TestServer.Read($"SELECT COUNT(*) FROM ({catalog.Catalog.WriteFirstRows(item)})");
            }
        }

        // Cada parte do código aberto pela árvore é um comando que o servidor aceita de volta.
        var expected = new Dictionary<CatalogKind, int>
        {
            [CatalogKind.Views] = 1,
            [CatalogKind.Procedures] = 1,
            [CatalogKind.Functions] = 1,
            [CatalogKind.Packages] = 2,
            [CatalogKind.Triggers] = 1,
        };
        foreach (var pair in expected)
        {
            var code = (await catalog.ReadCodeAsync((await ListAsync(pair.Key)).Single()))!;
            var parts = code.Split(["\n/\n"], StringSplitOptions.None).Where(part => part.Trim().Length > 0).ToArray();
            Assert.HasCount(pair.Value, parts, code);
            foreach (var part in parts)
            {
                StringAssert.StartsWith(part.TrimStart(), "CREATE OR REPLACE ");
                TestServer.Execute(part.Trim());
            }
        }

        StringAssert.Contains(await catalog.ReadCodeAsync((await ListAsync(CatalogKind.Procedures)).Single()), "-- ação");
        Assert.AreEqual("0", TestServer.Read($"SELECT COUNT(*) FROM all_objects WHERE owner = '{Schema}' AND status = 'INVALID'"));
    }

    private CatalogItem Folder(CatalogItem parent, CatalogKind kind) => catalog.Catalog.ListFolders(parent)!.Single(f => f.Kind == kind);

    private Task<IReadOnlyList<CatalogItem>> ListAsync(CatalogKind kind) =>
        catalog.ListAsync(Folder(new CatalogItem(CatalogKind.Database, Schema, "", Schema), kind));

    private async Task<string> ShowAsync(CatalogKind kind) => string.Join("|", (await ListAsync(kind)).Select(i => $"{i.Title}:{i.Detail}"));

    private async Task<string> ShowAsync(CatalogItem table, CatalogKind kind) =>
        string.Join("|", (await catalog.ListAsync(Folder(table, kind))).Select(i => $"{i.Title}:{i.Detail}"));
}
