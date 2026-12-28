using System;
using System.IO;

namespace Querion.Core.Profiles;

/// <summary>Arquivos da pasta do usuário.</summary>
internal static class JsonFile
{
    /// <summary>Caminho de um arquivo do Querion na pasta do usuário.</summary>
    public static string PathOf(string file) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Querion", file);

    /// <summary>Grava ao lado e troca, para uma queda de energia não deixar o arquivo pela metade.</summary>
    public static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".novo";
        File.WriteAllText(temporary, content);
        if (File.Exists(path)) File.Replace(temporary, path, null);
        else File.Move(temporary, path);
    }
}
