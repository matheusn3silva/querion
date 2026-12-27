using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Querion.Core.Profiles;

/// <summary>Conexões salvas, em um arquivo na pasta do usuário.</summary>
internal sealed class ConnectionStore
{
    private readonly string path;
    private List<SavedConnection> connections = [];

    public ConnectionStore(string path)
    {
        this.path = path;
        try
        {
            connections = Read();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException)
        {
            // Sem a lista ainda dá para conectar. O arquivo fica como está até a próxima gravação.
            LoadError = error.Message;
        }
    }

    public event Action? Changed;

    /// <summary>Caminho de um arquivo de conexões na pasta do usuário.</summary>
    public static string PathOf(string file) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Querion", file);

    public IReadOnlyList<SavedConnection> Connections => connections;

    /// <summary>Por que a lista não pôde ser lida, ou nulo.</summary>
    public string? LoadError { get; private set; }

    /// <summary>Salva uma conexão nova ou troca a que tem o mesmo código.</summary>
    public void Save(SavedConnection connection) => Update(current =>
    {
        var index = current.FindIndex(c => c.Id == connection.Id);
        if (index >= 0) current[index] = connection;
        else current.Add(connection);
    });

    public void Remove(string id) => Update(current => current.RemoveAll(c => c.Id == id));

    private void Update(Action<List<SavedConnection>> change)
    {
        // Outra janela do programa pode ter gravado depois da abertura desta.
        List<SavedConnection> current;
        try
        {
            current = Read();
        }
        catch (FormatException)
        {
            File.Copy(path, path + ".invalido", overwrite: true);
            current = [];
        }

        change(current);
        Write(current);
        connections = current;
        LoadError = null;
        Changed?.Invoke();
    }

    private List<SavedConnection> Read()
    {
        var result = new List<SavedConnection>();
        if (!File.Exists(path)) return result;

        if (JsonReader.Parse(File.ReadAllText(path)) is not Dictionary<string, object?> root
            || !root.TryGetValue("conexoes", out var list)
            || list is not List<object?> items)
        {
            throw new FormatException("O arquivo de conexões não tem a lista esperada.");
        }

        foreach (var item in items)
        {
            if (item is not Dictionary<string, object?> fields) continue;
            var server = GetText(fields, "servidor");
            if (string.IsNullOrEmpty(server)) continue;
            result.Add(new SavedConnection(
                GetText(fields, "id") ?? CreateId(),
                GetText(fields, "nome") ?? server!,
                server!,
                GetText(fields, "banco"),
                GetText(fields, "usuario"),
                Enum.TryParse(GetText(fields, "cor"), out ConnectionColor color) && Enum.IsDefined(typeof(ConnectionColor), color)
                    ? color
                    : ConnectionColor.Gray,
                GetText(fields, "senha")));
        }

        return result;
    }

    public static string CreateId() => Guid.NewGuid().ToString("N");

    private static string? GetText(Dictionary<string, object?> fields, string name) =>
        fields.TryGetValue(name, out var value) ? value as string : null;

    private void Write(List<SavedConnection> list)
    {
        var json = new StringBuilder("{\n  \"versao\": 1,\n  \"conexoes\": [");
        for (var i = 0; i < list.Count; i++)
        {
            var connection = list[i];
            json.Append(i == 0 ? "\n    {" : ",\n    {");
            Append("id", connection.Id, ", ");
            Append("nome", connection.Name, ", ");
            Append("servidor", connection.Server, ", ");
            Append("banco", connection.Database, ", ");
            Append("usuario", connection.User, ", ");
            Append("cor", connection.Color.ToString(), ", ");
            Append("senha", connection.ProtectedPassword, "}");
        }

        json.Append("\n  ]\n}\n");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // Grava ao lado e troca, para uma queda de energia não deixar o arquivo pela metade.
        var temporary = path + ".novo";
        File.WriteAllText(temporary, json.ToString());
        if (File.Exists(path)) File.Replace(temporary, path, null);
        else File.Move(temporary, path);

        void Append(string name, string? value, string end)
        {
            JsonReader.WriteString(json, name);
            json.Append(": ");
            JsonReader.WriteString(json, value);
            json.Append(end);
        }
    }
}
