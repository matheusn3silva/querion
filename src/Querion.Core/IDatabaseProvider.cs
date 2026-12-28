using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Querion.Core.Catalog;
using Querion.Core.Execution;

namespace Querion.Core;

/// <summary>O que muda de um banco para outro.</summary>
internal interface IDatabaseProvider
{
    DatabaseProduct Product { get; }

    /// <summary>Como listar o que existe em cada banco.</summary>
    DatabaseCatalog Catalog { get; }

    /// <summary>Abre uma conexão. Avisos do servidor vão para <paramref name="onMessage"/>.</summary>
    /// <param name="database">Banco em uso antes de a conexão cair, ou nulo para o que está em <paramref name="settings"/>.</param>
    Task<DbConnection> OpenAsync(ConnectionSettings settings, string? database, Action<string> onMessage, CancellationToken token);

    /// <summary>Bancos que o usuário pode abrir.</summary>
    Task<IReadOnlyList<string>> ListDatabasesAsync(DbConnection connection, CancellationToken token);

    Task ChangeDatabaseAsync(DbConnection connection, string database, CancellationToken token);

    /// <summary>
    /// Abre a transação do programa por fora do script, preparada para que um COMMIT dele não grave.
    /// </summary>
    /// <param name="commits">Quantos COMMIT o script pode executar.</param>
    Task<TransactionState> BeginTransactionAsync(DbConnection connection, int commits, CancellationToken token);

    /// <summary>Lê a situação da transação, sem abrir nem fechar nada.</summary>
    Task<TransactionState> ReadTransactionAsync(DbConnection connection, CancellationToken token);

    /// <summary>Prepara a conexão para um SELECT que não pode derrubar a transação aberta.</summary>
    Task PrepareCheckAsync(DbConnection connection, CancellationToken token);

    /// <summary>Grava. Um erro significa que não dá para saber se gravou.</summary>
    /// <returns>Falso se o servidor respondeu que não gravou.</returns>
    Task<bool> CommitAsync(DbConnection connection, CancellationToken token);

    /// <summary>Desfaz, se houver o que desfazer, e devolve a conexão ao estado normal.</summary>
    Task RollbackAsync(DbConnection connection, CancellationToken token);

    /// <param name="database">Banco em uso, para citar na explicação.</param>
    DatabaseError Describe(Exception error, string? database);
}
