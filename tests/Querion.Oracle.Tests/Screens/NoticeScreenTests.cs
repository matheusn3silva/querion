using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core;
using Querion.Core.Execution;
using Querion.Oracle.Protocol;
using Querion.Tests.Screens;

namespace Querion.Oracle.Tests.Screens;

/// <summary>A posição do aviso de conexão sem criptografia. Não precisa de um banco.</summary>
[TestClass]
[DoNotParallelize]
public sealed class NoticeScreenTests
{
    /// <summary>A barra de rolagem que some no meio da arrumação já deixou o aviso fora do lugar.</summary>
    [TestMethod]
    [DataRow(1F, 1008, 668)]
    [DataRow(1.5F, 672, 445)]
    [DataRow(1.5F, 672, 380)]
    public void O_aviso_fica_alinhado_com_os_campos(float zoom, int width, int height)
    {
        ScreenTest.Run(new UnencryptedProvider(), async screen =>
        {
            screen.SetClientSize(width, height);
            var server = screen.Find<TextBox>("Servidor");
            var service = screen.Find<TextBox>("Serviço");
            server.Text = "servidor-exemplo";
            screen.Find<TextBox>("Usuário").Text = "usuario-exemplo";
            screen.Find<TextBox>("Senha").Text = "senha-de-teste";

            // O erro de antes aumenta o conteúdo e pode trazer a barra de rolagem.
            screen.Button("Conectar").PerformClick();
            await ScreenTest.WaitAsync(() => screen.Button("Conectar").Visible);
            service.Text = "EXEMPLO";
            screen.Button("Conectar").PerformClick();
            await ScreenTest.WaitAsync(() => screen.Notice.Visible, seconds: 10);
            Assert.AreEqual(server.Parent!.Left, screen.Notice.Left);
            Assert.IsLessThanOrEqualTo(1, Math.Abs(service.Parent!.Right - screen.Notice.Right));
        }, zoom);
    }

    /// <summary>Chega só até o aviso.</summary>
    private sealed class UnencryptedProvider : IDatabaseProvider
    {
        private readonly OracleProvider inner = new();

        public DatabaseProduct Product => inner.Product;

        public async Task<DbConnection> OpenAsync(ConnectionSettings settings, string? database, Action<string> onMessage, CancellationToken token)
        {
            await Task.Yield();
            throw new OraConnectionException(string.IsNullOrEmpty(settings.Database) ? OraProblem.MissingService : OraProblem.Unencrypted, "");
        }

        public DatabaseError Describe(Exception error, string? database) => inner.Describe(error, database);

        public Task<IReadOnlyList<string>> ListDatabasesAsync(DbConnection connection, CancellationToken token) => throw new NotSupportedException();

        public Task ChangeDatabaseAsync(DbConnection connection, string database, CancellationToken token) => throw new NotSupportedException();

        public Task<TransactionState> BeginTransactionAsync(DbConnection connection, int commits, CancellationToken token) => throw new NotSupportedException();

        public Task<TransactionState> ReadTransactionAsync(DbConnection connection, CancellationToken token) => throw new NotSupportedException();

        public Task PrepareCheckAsync(DbConnection connection, CancellationToken token) => throw new NotSupportedException();

        public Task<bool> CommitAsync(DbConnection connection, CancellationToken token) => throw new NotSupportedException();

        public Task RollbackAsync(DbConnection connection, CancellationToken token) => throw new NotSupportedException();
    }
}
