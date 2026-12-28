using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Querion.Core.Profiles;

/// <summary>
/// Atalhos e pastas de scripts que o usuário trocou, em um arquivo na pasta dele. Vale para os três programas. Sem o
/// arquivo, tudo fica no padrão.
/// </summary>
internal sealed class Preferences
{
    private readonly string path;
    private Dictionary<string, string> shortcuts = new(StringComparer.Ordinal);
    private Dictionary<string, string> scriptFolders = new(StringComparer.Ordinal);

    public Preferences(string path)
    {
        this.path = path;
        try
        {
            Load();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException)
        {
            // Sem as preferências, o programa funciona do mesmo jeito. O arquivo fica como está até a próxima gravação.
        }
    }

    /// <summary>Teclas trocadas, pelo código da ação. Vazio significa sem atalho.</summary>
    public IReadOnlyDictionary<string, string> Shortcuts => shortcuts;

    /// <summary>Pasta de scripts de um programa, ou a padrão, ao lado deste arquivo.</summary>
    public string GetScriptFolder(string product) =>
        scriptFolders.TryGetValue(product, out var folder) ? folder : Path.Combine(Path.GetDirectoryName(path)!, "scripts", product);

    public void SetScriptFolder(string product, string folder) => Update(() => scriptFolders[product] = folder);

    /// <summary>Troca os atalhos. Uma ação que não está em <paramref name="changed"/> volta ao padrão.</summary>
    /// <param name="isOwn">Diz se um código é deste programa. Os dos outros ficam como estão.</param>
    public void SetShortcuts(IReadOnlyDictionary<string, string> changed, Func<string, bool> isOwn) => Update(() =>
    {
        foreach (var name in shortcuts.Keys.Where(isOwn).ToList()) shortcuts.Remove(name);
        foreach (var pair in changed) shortcuts[pair.Key] = pair.Value;
    });

    private void Update(Action change)
    {
        // Outro programa do Querion pode ter gravado depois da abertura deste.
        try
        {
            Load();
        }
        catch (FormatException)
        {
            File.Copy(path, path + ".invalido", overwrite: true);
        }

        change();
        var json = new StringBuilder("{\n  \"versao\": 1");
        Append("atalhos", shortcuts);
        Append("pastasDeScripts", scriptFolders);
        JsonFile.Write(path, json.Append("\n}\n").ToString());

        void Append(string name, Dictionary<string, string> values)
        {
            json.Append(",\n  ");
            JsonReader.WriteString(json, name);
            json.Append(": {");
            var isFirst = true;
            foreach (var pair in values.OrderBy(v => v.Key, StringComparer.Ordinal))
            {
                json.Append(isFirst ? "\n    " : ",\n    ");
                isFirst = false;
                JsonReader.WriteString(json, pair.Key);
                json.Append(": ");
                JsonReader.WriteString(json, pair.Value);
            }

            json.Append(isFirst ? "}" : "\n  }");
        }
    }

    private void Load()
    {
        if (!File.Exists(path)) return;
        if (JsonReader.Parse(File.ReadAllText(path)) is not Dictionary<string, object?> root)
        {
            throw new FormatException("O arquivo de preferências não tem o formato esperado.");
        }

        shortcuts = Read("atalhos");
        scriptFolders = Read("pastasDeScripts");

        Dictionary<string, string> Read(string name)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!root.TryGetValue(name, out var found) || found is not Dictionary<string, object?> values) return result;
            foreach (var pair in values)
            {
                if (pair.Value is string value) result[pair.Key] = value;
            }

            return result;
        }
    }
}
