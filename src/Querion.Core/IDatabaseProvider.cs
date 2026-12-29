using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Querion.Core.Catalog;
using Querion.Core.Execution;
using Querion.Core.Sql;

namespace Querion.Core;

/// <summary>Um erro que o servidor achou ao guardar uma procedure ou outro código.</summary>
/// <param name="line">Linha do código, contando de 1.</param>
internal sealed class CodeError(int line, string text, string advice)
{
    public int Line { get; } = line;

    public string Text { get; } = text;

    /// <summary>O que fazer, além de corrigir o código.</summary>
    public string Advice { get; } = advice;
}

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

    /// <summary>
    /// Prepara a conexão para comandos que valem na hora, sem transação. O usuário já autorizou cada um. Quem chama devolve a
    /// conexão ao estado normal com <see cref="RollbackAsync"/>.
    /// </summary>
    Task PrepareImmediateAsync(DbConnection connection, CancellationToken token);

    /// <summary>Lê a situação da transação, sem abrir nem fechar nada.</summary>
    Task<TransactionState> ReadTransactionAsync(DbConnection connection, CancellationToken token);

    /// <summary>Prepara a conexão para um SELECT que não pode derrubar a transação aberta.</summary>
    Task PrepareCheckAsync(DbConnection connection, CancellationToken token);

    /// <summary>Grava. Um erro significa que não dá para saber se gravou.</summary>
    /// <returns>Falso se o servidor respondeu que não gravou.</returns>
    Task<bool> CommitAsync(DbConnection connection, CancellationToken token);

    /// <summary>Desfaz, se houver o que desfazer, e devolve a conexão ao estado normal.</summary>
    Task RollbackAsync(DbConnection connection, CancellationToken token);

    /// <summary>
    /// O primeiro erro de um código que acabou de ser criado, ou nulo. Só o Oracle guarda uma procedure com erro; os outros
    /// recusam o comando.
    /// </summary>
    Task<CodeError?> FindCodeErrorAsync(DbConnection connection, CodeReference code, CancellationToken token);

    /// <param name="database">Banco em uso, para citar na explicação.</param>
    DatabaseError Describe(Exception error, string? database);
}
