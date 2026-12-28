using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Querion.Core.Profiles;

namespace Querion.UI;

/// <summary>Algo que uma tecla pode fazer.</summary>
/// <param name="id">Código no arquivo de preferências. Não mude: ele está nos computadores de quem usa.</param>
internal sealed class ShortcutAction(string id, string title, Keys standard)
{
    public string Id { get; } = id;

    public string Title { get; } = title;

    /// <summary>Tecla de fábrica, ou None.</summary>
    public Keys Standard { get; } = standard;
}

/// <summary>Qual tecla faz o quê. As trocas do usuário ficam nas preferências.</summary>
internal sealed class ShortcutMap
{
    public const string Run = "executar";
    public const string RunAgain = "executar-2";
    public const string Stop = "parar";
    public const string Tables = "tabelas";
    public const string Scripts = "scripts";
    public const string SaveScript = "salvar-script";
    public const string Export = "exportar";
    public const string SameTab = "nova-aba";
    public const string NewTab = "nova-conexao";
    public const string CloseTab = "fechar-aba";
    public const string NextTab = "proxima-aba";
    public const string PreviousTab = "aba-anterior";
    public const string Shortcuts = "atalhos";

    private const string ScriptPrefix = "script:";
    private const string NotAllowed = "Use de F1 a F24, ou Ctrl ou Alt com uma letra ou um número.";

    private static readonly ShortcutAction[] Actions =
    [
        new(Run, "Executar", Keys.F5),
        new(RunAgain, "Executar, segunda tecla", Keys.Control | Keys.Enter),
        new(Stop, "Parar a execução", Keys.Escape),
        new(Tables, "Mostrar ou esconder as tabelas", Keys.F8),
        new(Scripts, "Mostrar ou esconder os scripts salvos", Keys.F9),
        new(SaveScript, "Salvar o script", Keys.Control | Keys.S),
        new(Export, "Exportar o resultado para CSV", Keys.Control | Keys.E),
        new(SameTab, "Nova aba com a mesma conexão", Keys.Control | Keys.T),
        new(NewTab, "Nova aba com outra conexão", Keys.Control | Keys.Shift | Keys.T),
        new(CloseTab, "Fechar a aba", Keys.Control | Keys.W),
        new(NextTab, "Próxima aba", Keys.Control | Keys.Tab),
        new(PreviousTab, "Aba anterior", Keys.Control | Keys.Shift | Keys.Tab),
        new(Shortcuts, "Configurar os atalhos", Keys.None),
    ];

    /// <summary>Teclas que o editor, a grade ou o Windows já usam.</summary>
    private static readonly HashSet<Keys> Reserved =
    [
        Keys.Control | Keys.A, Keys.Control | Keys.C, Keys.Control | Keys.V, Keys.Control | Keys.X, Keys.Control | Keys.Y,
        Keys.Control | Keys.Z, Keys.Control | Keys.Shift | Keys.Z, Keys.Control | Keys.Shift | Keys.C, Keys.Control | Keys.F4,
        Keys.Alt | Keys.F4, Keys.Shift | Keys.F10, Keys.Alt | Keys.Tab, Keys.Alt | Keys.Shift | Keys.Tab,
    ];

    private readonly Preferences preferences;
    private readonly string scriptPrefix;
    private readonly Dictionary<Keys, string> actions = [];

    /// <param name="product">Programa. Os scripts de cada um são outros, então as teclas deles também.</param>
    public ShortcutMap(Preferences preferences, string product)
    {
        this.preferences = preferences;
        scriptPrefix = $"{ScriptPrefix}{product}:";
        Load();
    }

    public event Action? Changed;

    /// <summary>Código da ação desta tecla, ou nulo.</summary>
    public string? Find(Keys keys) => actions.TryGetValue(keys, out var id) ? id : null;

    /// <summary>Tecla de uma ação, ou None.</summary>
    public Keys KeysOf(string id) => actions.FirstOrDefault(pair => pair.Value == id).Key;

    public string IdOfScript(string name) => scriptPrefix + name;

    /// <summary>Nome do script que esta ação abre, ou nulo.</summary>
    public string? ScriptOf(string id) => id.StartsWith(scriptPrefix, StringComparison.Ordinal) ? id.Substring(scriptPrefix.Length) : null;

    /// <summary>Tudo que pode ter tecla: as ações do programa e os scripts salvos.</summary>
    public List<ShortcutAction> List(IReadOnlyList<string> scripts) =>
        [.. Actions, .. scripts.Select(name => new ShortcutAction(IdOfScript(name), $"Abrir o script “{name}”", Keys.None))];

    /// <summary>Guarda as teclas escolhidas. O que ficou no padrão não vai para o arquivo.</summary>
    public void Save(IReadOnlyDictionary<ShortcutAction, Keys> chosen)
    {
        var changed = new Dictionary<string, string>();
        foreach (var pair in chosen)
        {
            if (pair.Value != pair.Key.Standard) changed[pair.Key.Id] = Format(pair.Value);
        }

        preferences.SetShortcuts(changed, IsOwn);
        Load();
        Changed?.Invoke();
    }

    /// <summary>Leva a tecla de um script para o nome novo ou, se for nulo, a libera.</summary>
    public void MoveScript(string name, string? newName)
    {
        if (!preferences.Shortcuts.ContainsKey(IdOfScript(name))) return;
        var changed = preferences.Shortcuts.Where(pair => IsOwn(pair.Key) && pair.Key != IdOfScript(name)).ToDictionary(p => p.Key, p => p.Value);
        if (newName is not null) changed[IdOfScript(newName)] = preferences.Shortcuts[IdOfScript(name)];
        preferences.SetShortcuts(changed, IsOwn);
        Load();
        Changed?.Invoke();
    }

    /// <summary>Por que esta tecla não serve para esta ação, ou nulo.</summary>
    public static string? FindProblem(ShortcutAction action, Keys keys)
    {
        // Sem Ctrl ou Alt, uma letra é texto. O Esc só faz sentido para parar.
        if (keys == Keys.Escape) return action.Id == Stop ? null : NotAllowed;
        if (Reserved.Contains(keys)) return $"{Format(keys)} já tem uso no editor ou no Windows. Escolha outra tecla.";
        if ((keys & (Keys.Control | Keys.Alt)) == (Keys.Control | Keys.Alt)) return "Ctrl+Alt digita símbolos em alguns teclados. Escolha outra tecla.";
        var code = keys & Keys.KeyCode;
        if (code is >= Keys.F1 and <= Keys.F24) return null;
        return (keys & (Keys.Control | Keys.Alt)) != 0 && NameOf(code) is not null ? null : NotAllowed;
    }

    /// <summary>Como "Ctrl+Shift+T", ou vazio se não houver tecla.</summary>
    public static string Format(Keys keys)
    {
        if (keys == Keys.None) return "";
        var modifiers = ((keys & Keys.Control) != 0 ? "Ctrl+" : "") + ((keys & Keys.Alt) != 0 ? "Alt+" : "") + ((keys & Keys.Shift) != 0 ? "Shift+" : "");
        return modifiers + (NameOf(keys & Keys.KeyCode) ?? (keys & Keys.KeyCode).ToString());
    }

    /// <returns>None se o texto estiver vazio, ou nulo se não for uma tecla conhecida.</returns>
    public static Keys? Parse(string text)
    {
        if (text.Length == 0) return Keys.None;
        var result = Keys.None;
        var parts = text.Split('+');
        for (var i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i])
            {
                case "Ctrl": result |= Keys.Control; break;
                case "Alt": result |= Keys.Alt; break;
                case "Shift": result |= Keys.Shift; break;
                default: return null;
            }
        }

        var name = parts[parts.Length - 1];
        for (var code = Keys.Tab; code <= Keys.F24; code++)
        {
            if (NameOf(code) == name) return result | code;
        }

        return null;
    }

    private static string? NameOf(Keys code) => code switch
    {
        >= Keys.F1 and <= Keys.F24 => "F" + (code - Keys.F1 + 1),
        >= Keys.A and <= Keys.Z => ((char)code).ToString(),
        >= Keys.D0 and <= Keys.D9 => ((char)code).ToString(),
        >= Keys.NumPad0 and <= Keys.NumPad9 => "Num" + (code - Keys.NumPad0),
        Keys.Enter => "Enter",
        Keys.Tab => "Tab",
        Keys.Escape => "Esc",
        _ => null,
    };

    private bool IsOwn(string id) => !id.StartsWith(ScriptPrefix, StringComparison.Ordinal) || ScriptOf(id) is not null;

    private void Load()
    {
        actions.Clear();
        var chosen = preferences.Shortcuts;

        // O que o usuário escolheu vem antes, para uma tecla de fábrica nova não tomar o lugar dela.
        foreach (var pair in chosen)
        {
            var action = Array.Find(Actions, a => a.Id == pair.Key) ?? (ScriptOf(pair.Key) is null ? null : new ShortcutAction(pair.Key, "", Keys.None));
            if (action is not null && Parse(pair.Value) is { } keys && keys != Keys.None && FindProblem(action, keys) is null) Add(keys, action.Id);
        }

        foreach (var action in Actions)
        {
            if (action.Standard != Keys.None && !chosen.ContainsKey(action.Id)) Add(action.Standard, action.Id);
        }

        void Add(Keys keys, string id)
        {
            if (!actions.ContainsKey(keys)) actions.Add(keys, id);
        }
    }
}
