using Querion.Core.Sql;

namespace Querion.Core;

/// <summary>O que a tela precisa saber sobre o banco de cada executável.</summary>
internal sealed class DatabaseProduct(
    string name, SqlDialect dialect, string connectionsFile, bool acceptsWindowsAccount, string serverHint = "")
{
    /// <summary>Nome do banco, como em "Querion para SQL Server".</summary>
    public string Name { get; } = name;

    /// <summary>O mesmo nome, para pastas e arquivos: "sqlserver".</summary>
    public string Key { get; } = name.Replace(" ", "").ToLowerInvariant();

    public SqlDialect Dialect { get; } = dialect;

    /// <summary>Arquivo das conexões salvas. Cada executável tem o seu, porque um não abre o banco do outro.</summary>
    public string ConnectionsFile { get; } = connectionsFile;

    /// <summary>Dá para entrar com a conta do Windows, sem senha.</summary>
    public bool AcceptsWindowsAccount { get; } = acceptsWindowsAccount;

    /// <summary>Exemplo que aparece no campo do servidor vazio.</summary>
    public string ServerHint { get; } = serverHint;

    /// <summary>Nome do campo ao lado do servidor.</summary>
    public string DatabaseField { get; set; } = "Banco (opcional)";

    /// <summary>Exemplo que aparece nesse campo vazio.</summary>
    public string DatabaseHint { get; set; } = "";

    /// <summary>Onde os comandos procuram as tabelas, e que o usuário troca na tela de consulta.</summary>
    public string PlaceName { get; set; } = "banco";
}
