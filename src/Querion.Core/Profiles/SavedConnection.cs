namespace Querion.Core.Profiles;

/// <summary>Cor que identifica uma conexão. Vermelho não existe de propósito: ele significa perigo.</summary>
internal enum ConnectionColor
{
    Blue,
    Green,
    Purple,
    Ochre,
    Pink,
    Gray,
}

/// <summary>Conexão que o usuário mandou salvar.</summary>
internal sealed class SavedConnection(
    string id, string name, string server, string? database, string? user, ConnectionColor color, string? protectedPassword)
{
    public string Id { get; } = id;

    public string Name { get; } = name;

    public string Server { get; } = server;

    public string? Database { get; } = database;

    /// <summary>Usuário do banco, ou nulo para entrar com a conta do Windows.</summary>
    public string? User { get; } = user;

    public ConnectionColor Color { get; } = color;

    /// <summary>Senha protegida pela conta do Windows, em Base64, ou nulo se o usuário não quis salvar.</summary>
    public string? ProtectedPassword { get; } = protectedPassword;
}
