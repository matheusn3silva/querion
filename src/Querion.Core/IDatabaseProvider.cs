using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace Querion.Core;

/// <summary>O que muda de um banco para outro.</summary>
internal interface IDatabaseProvider
{
    /// <summary>Abre uma conexão. Avisos do servidor vão para <paramref name="onMessage"/>.</summary>
    Task<DbConnection> OpenAsync(ConnectionSettings settings, string? database, Action<string> onMessage, CancellationToken token);

    /// <summary>Bancos que o usuário pode abrir.</summary>
    Task<IReadOnlyList<string>> ListDatabasesAsync(DbConnection connection, CancellationToken token);

    Task ChangeDatabaseAsync(DbConnection connection, string database, CancellationToken token);

    /// <param name="database">Banco em uso, para citar na explicação.</param>
    DatabaseError Describe(Exception error, string? database);
}
