using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Querion.Core.Profiles;

/// <summary>
/// Scripts prontos do usuário: arquivos .sql comuns em uma pasta, que ele pode copiar, levar em um pen drive ou abrir em
/// outro programa. A pasta só é criada quando o primeiro script é salvo.
/// </summary>
internal sealed class ScriptFolder(string path)
{
    public const int MaximumBytes = 5 * 1024 * 1024;

    private const string Extension = ".sql";

    /// <summary>Nomes que o Windows guarda para aparelhos, com qualquer extensão.</summary>
    private static readonly HashSet<string> ReservedNames = new(
        ("CON PRN AUX NUL COM1 COM2 COM3 COM4 COM5 COM6 COM7 COM8 COM9 LPT1 LPT2 LPT3 LPT4 LPT5 LPT6 LPT7 LPT8 LPT9").Split(' '),
        StringComparer.OrdinalIgnoreCase);

    public string Path { get; } = path;

    /// <summary>Nomes sem a extensão, em ordem alfabética.</summary>
    public IReadOnlyList<string> List() => !Directory.Exists(Path)
        ? []
        : Directory.GetFiles(Path, "*" + Extension)
            .Where(file => file.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
            .Select(file => System.IO.Path.GetFileNameWithoutExtension(file)!)
            .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    public bool Exists(string name) => File.Exists(PathOf(name));

    /// <exception cref="IOException">O arquivo sumiu, está em uso ou é grande demais para o editor.</exception>
    public string Read(string name)
    {
        var file = new FileInfo(PathOf(name));
        if (file.Length > MaximumBytes) throw new IOException("O arquivo tem mais de 5 MB.");
        return Decode(File.ReadAllBytes(file.FullName));
    }

    /// <summary>Grava em UTF-8 com marca no início, que é como o SSMS reconhece os acentos.</summary>
    public void Save(string name, string text)
    {
        var target = PathOf(name);
        Directory.CreateDirectory(Path);
        var temporary = target + ".novo";
        File.WriteAllText(temporary, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        if (File.Exists(target)) File.Replace(temporary, target, null);
        else File.Move(temporary, target);
    }

    public void Rename(string name, string newName)
    {
        // Trocar só maiúsculas por minúsculas é o mesmo arquivo para o Windows.
        if (!string.Equals(name, newName, StringComparison.OrdinalIgnoreCase) && Exists(newName))
        {
            throw new IOException("Já existe um script com esse nome.");
        }

        File.Move(PathOf(name), PathOf(newName));
    }

    public void Delete(string name) => File.Delete(PathOf(name));

    /// <summary>Por que este nome não serve para um arquivo, ou nulo.</summary>
    public static string? FindProblem(string name)
    {
        if (name.Trim().Length == 0) return "Escreva um nome.";
        if (name != name.Trim() || name.EndsWith(".", StringComparison.Ordinal)) return "O nome não pode começar com espaço nem terminar com espaço ou ponto.";
        if (name.Length > 100) return "O nome pode ter até 100 letras.";
        if (name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0 || name.Any(char.IsControl))
        {
            return "O nome não pode ter \\ / : * ? \" < > |";
        }

        return ReservedNames.Contains(name.Split('.')[0]) ? "O Windows não aceita esse nome." : null;
    }

    private string PathOf(string name) => FindProblem(name) is { } problem
        ? throw new IOException(problem)
        : System.IO.Path.Combine(Path, name + Extension);

    /// <summary>Um arquivo sem marca no início é UTF-8 ou, se não for válido, o padrão antigo do Windows.</summary>
    private static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF))
            || (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF))
        {
            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }

        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(1252).GetString(bytes);
        }
    }
}
