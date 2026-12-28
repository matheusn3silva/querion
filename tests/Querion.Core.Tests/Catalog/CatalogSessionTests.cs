using System;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Catalog;
using Querion.Core.Tests.Execution;

namespace Querion.Core.Tests.Catalog;

[TestClass]
public sealed class CatalogSessionTests
{
    private static readonly CatalogItem Database = new(CatalogKind.Database, "Vendas", "", "Vendas");

    private readonly FakeDatabase database = new();

    [TestMethod]
    public async Task So_conecta_quando_alguem_abre_uma_pasta()
    {
        database.Execute = (_, _) => Task.FromResult(Rows(("dbo", "Pedidos", "", "10"), ("dbo", "Itens", "", "11")));
        using var catalog = Create();
        var folders = database.Catalog.ListFolders(Database)!;
        Assert.AreEqual("Tabelas,Views,Procedures,Functions", string.Join(",", folders.Select(f => f.Name)));
        Assert.IsEmpty(database.Connections);

        var tables = await catalog.ListAsync(folders[0]);
        Assert.AreEqual("dbo.Pedidos,dbo.Itens", string.Join(",", tables.Select(t => t.Title)));
        Assert.AreEqual("[dbo].[Pedidos]", database.Catalog.WriteName(tables[0]));
        Assert.AreEqual("[LISTA Tables Vendas]", database.Sent.Single());

        var inside = database.Catalog.ListFolders(tables[0])!;
        Assert.AreEqual("Colunas,Chaves,Índices,Triggers", string.Join(",", inside.Select(f => f.Name)));
        await catalog.ListAsync(inside[0]);
        Assert.AreEqual("[LISTA Columns Pedidos]", database.Sent.Last());
        Assert.HasCount(1, database.Connections);
    }

    [TestMethod]
    public async Task Se_a_conexao_guardada_caiu_abre_outra()
    {
        var folder = database.Catalog.ListFolders(Database)![0];
        var isDown = false;
        database.ExecuteOn = (connection, _) =>
        {
            if (!isDown) return Rows();
            isDown = false;
            connection.Close();
            throw new InvalidOperationException("A conexão caiu.");
        };
        using var catalog = Create();
        await catalog.ListAsync(folder);
        isDown = true;
        await catalog.ListAsync(folder);
        Assert.HasCount(2, database.Connections);

        // Um erro com a conexão de pé é do comando. Repetir não adianta.
        database.ExecuteOn = (_, _) => throw new InvalidOperationException("Sem permissão.");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => catalog.ListAsync(folder));
        Assert.HasCount(2, database.Connections);
    }

    [TestMethod]
    public async Task Fecha_parada_e_ao_terminar()
    {
        database.Execute = (_, _) => Task.FromResult(Rows());
        var folder = database.Catalog.ListFolders(Database)![0];
        using (var catalog = Create())
        {
            await catalog.ListAsync(folder);
            catalog.CloseIfIdle(TimeSpan.FromMinutes(10));
            Assert.AreEqual(ConnectionState.Open, database.Connections[0].State);
            catalog.CloseIfIdle(TimeSpan.Zero);
            await WaitUntilClosedAsync(0);
            await catalog.ListAsync(folder);
        }

        await WaitUntilClosedAsync(1);
    }

    [TestMethod]
    public async Task O_codigo_vem_inteiro_ou_nulo()
    {
        var item = new CatalogItem(CatalogKind.Procedure, "Vendas", "dbo", "Fechar", id: "5");
        database.Execute = (_, _) => Task.FromResult(FakeDatabase.Table(2, "parte;"));
        using var catalog = Create();
        Assert.AreEqual("parte;parte;", await catalog.ReadCodeAsync(item));
        database.Execute = (_, _) => Task.FromResult(FakeDatabase.Table(1, DBNull.Value));
        Assert.IsNull(await catalog.ReadCodeAsync(item));
    }

    private static DbDataReader Rows(params (string Schema, string Name, string Detail, string Id)[] rows)
    {
        var table = new DataTable();
        foreach (var name in new[] { "esquema", "nome", "complemento", "numero" }) table.Columns.Add(name, typeof(string));
        foreach (var row in rows) table.Rows.Add(row.Schema, row.Name, row.Detail, row.Id);
        return table.CreateDataReader();
    }

    private CatalogSession Create() => new(database, new ConnectionSettings("servidor-exemplo"));

    private async Task WaitUntilClosedAsync(int index)
    {
        for (var i = 0; database.Connections[index].State != ConnectionState.Closed && i < 100; i++) await Task.Delay(20);
        Assert.AreEqual(ConnectionState.Closed, database.Connections[index].State);
    }
}
