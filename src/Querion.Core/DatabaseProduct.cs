using Querion.Core.Sql;

namespace Querion.Core;

/// <summary>O que a tela precisa saber sobre o banco de cada executável.</summary>
internal sealed class DatabaseProduct(
    string name, SqlDialect dialect, string connectionsFile, bool acceptsWindowsAccount, string serverHint = "")
{
    /// <summary>Nome do banco, como em "Querion para SQL Server".</summary>
    public string Name { get; } = name;

    public SqlDialect Dialect { get; } = dialect;

    /// <summary>Arquivo das conexões salvas. Cada executável tem o seu, porque um não abre o banco do outro.</summary>
    public string ConnectionsFile { get; } = connectionsFile;

    /// <summary>Dá para entrar com a conta do Windows, sem senha.</summary>
    public bool AcceptsWindowsAccount { get; } = acceptsWindowsAccount;

    /// <summary>Exemplo que aparece no campo do servidor vazio.</summary>
    public string ServerHint { get; } = serverHint;
}
