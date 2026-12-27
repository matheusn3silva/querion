using System;
using System.Collections.Generic;
using System.Text;

namespace Querion.Core.Editing;

/// <summary>Texto do editor, com cursor, seleção, desfazer e refazer. Não conhece a tela.</summary>
internal sealed class TextDocument
{
    private const int MaximumUndo = 1000;
    private const string Indent = "    ";

    private readonly List<string> lines = [""];
    private readonly LinkedList<Edit> undo = [];
    private readonly Stack<Edit> redo = new();

    /// <summary>A próxima letra digitada pode se juntar à edição anterior no desfazer.</summary>
    private bool canMerge;

    public event Action? TextChanged;

    public int LineCount => lines.Count;

    public TextPosition Caret { get; private set; }

    /// <summary>Outra ponta da seleção. Igual ao cursor quando não há seleção.</summary>
    public TextPosition Anchor { get; private set; }

    public bool HasSelection => Caret != Anchor;

    public TextPosition SelectionStart => Caret < Anchor ? Caret : Anchor;

    public TextPosition SelectionEnd => Caret < Anchor ? Anchor : Caret;

    public TextPosition End => new(lines.Count - 1, lines[lines.Count - 1].Length);

    public bool CanUndo => undo.Count > 0;

    public bool CanRedo => redo.Count > 0;

    /// <summary>Texto inteiro, com linhas separadas por \r\n. Trocar o texto apaga o histórico.</summary>
    public string Text
    {
        get => string.Join("\r\n", lines);
        set
        {
            lines.Clear();
            lines.AddRange(SplitLines(value));
            undo.Clear();
            redo.Clear();
            canMerge = false;
            Caret = Anchor = default;
            TextChanged?.Invoke();
        }
    }

    public string SelectedText => GetText(SelectionStart, SelectionEnd);

    public string GetLine(int line) => lines[line];

    /// <summary>Move o cursor. Com <paramref name="extend"/>, aumenta a seleção.</summary>
    public void MoveTo(TextPosition position, bool extend)
    {
        Caret = Clamp(position);
        if (!extend) Anchor = Caret;
        canMerge = false;
    }

    public void SelectAll()
    {
        Anchor = default;
        Caret = End;
        canMerge = false;
    }

    public void SelectWord(TextPosition position)
    {
        position = Clamp(position);
        var line = lines[position.Line];
        var start = position.Column;
        var end = position.Column;
        while (start > 0 && IsWord(line[start - 1])) start--;
        while (end < line.Length && IsWord(line[end])) end++;
        if (start == end && end < line.Length) end++;
        Anchor = new TextPosition(position.Line, start);
        Caret = new TextPosition(position.Line, end);
        canMerge = false;
    }

    public void SelectLine(int line)
    {
        Anchor = Clamp(new TextPosition(line, 0));
        Caret = line + 1 < lines.Count ? new TextPosition(line + 1, 0) : End;
        canMerge = false;
    }

    /// <summary>Escreve no lugar da seleção.</summary>
    public void Insert(string text)
    {
        var merge = canMerge && !HasSelection && text.Length == 1 && !char.IsWhiteSpace(text[0]);
        Replace(SelectionStart, SelectionEnd, text, merge);
        canMerge = text.Length == 1;
    }

    /// <summary>Quebra a linha e repete o recuo dela.</summary>
    public void InsertNewLine()
    {
        var line = lines[SelectionStart.Line];
        var indent = 0;
        while (indent < SelectionStart.Column && line[indent] is ' ' or '\t') indent++;
        Replace(SelectionStart, SelectionEnd, "\n" + line.Substring(0, indent), merge: false);
        canMerge = false;
    }

    public void DeleteBackward(bool word)
    {
        if (!HasSelection) Anchor = word ? FindWordStart(Caret) : Previous(Caret);
        DeleteSelection();
    }

    public void DeleteForward(bool word)
    {
        if (!HasSelection) Anchor = word ? FindNextWord(Caret) : Next(Caret);
        DeleteSelection();
    }

    public void DeleteSelection()
    {
        if (!HasSelection) return;
        Replace(SelectionStart, SelectionEnd, "", merge: false);
        canMerge = false;
    }

    /// <summary>Recua as linhas selecionadas ou, em uma linha só, escreve o recuo.</summary>
    public void IndentSelection()
    {
        if (SelectionStart.Line == SelectionEnd.Line)
        {
            Insert(Indent.Substring(SelectionStart.Column % Indent.Length));
            canMerge = false;
            return;
        }

        ReplaceSelectedLines(line => line.Length > 0 ? Indent + line : line);
    }

    public void UnindentSelection() => ReplaceSelectedLines(line =>
    {
        if (line.StartsWith("\t", StringComparison.Ordinal)) return line.Substring(1);
        var spaces = 0;
        while (spaces < Indent.Length && spaces < line.Length && line[spaces] == ' ') spaces++;
        return line.Substring(spaces);
    });

    public void Undo()
    {
        if (undo.Last is not { } last) return;
        var edit = last.Value;
        undo.RemoveLast();
        redo.Push(edit);
        Apply(edit.Start, Advance(edit.Start, edit.Inserted), edit.Removed);
        Anchor = edit.AnchorBefore;
        Caret = edit.CaretBefore;
        canMerge = false;
        TextChanged?.Invoke();
    }

    public void Redo()
    {
        if (redo.Count == 0) return;
        var edit = redo.Pop();
        undo.AddLast(edit);
        Caret = Anchor = Apply(edit.Start, Advance(edit.Start, edit.Removed), edit.Inserted);
        canMerge = false;
        TextChanged?.Invoke();
    }

    public TextPosition Previous(TextPosition position)
    {
        if (position.Column == 0) return position.Line == 0 ? position : new TextPosition(position.Line - 1, lines[position.Line - 1].Length);
        var line = lines[position.Line];
        var isPair = position.Column > 1 && char.IsSurrogatePair(line[position.Column - 2], line[position.Column - 1]);
        return new TextPosition(position.Line, position.Column - (isPair ? 2 : 1));
    }

    public TextPosition Next(TextPosition position)
    {
        var line = lines[position.Line];
        if (position.Column == line.Length) return position.Line == lines.Count - 1 ? position : new TextPosition(position.Line + 1, 0);
        var isPair = position.Column + 1 < line.Length && char.IsSurrogatePair(line[position.Column], line[position.Column + 1]);
        return new TextPosition(position.Line, position.Column + (isPair ? 2 : 1));
    }

    /// <summary>Começo da palavra anterior, como em Ctrl+Seta para a esquerda.</summary>
    public TextPosition FindWordStart(TextPosition position)
    {
        if (position.Column == 0) return Previous(position);
        var line = lines[position.Line];
        var column = position.Column;
        while (column > 0 && char.IsWhiteSpace(line[column - 1])) column--;
        if (column > 0)
        {
            var isWord = IsWord(line[column - 1]);
            while (column > 0 && !char.IsWhiteSpace(line[column - 1]) && IsWord(line[column - 1]) == isWord) column--;
        }

        return new TextPosition(position.Line, column);
    }

    /// <summary>Começo da próxima palavra, como em Ctrl+Seta para a direita.</summary>
    public TextPosition FindNextWord(TextPosition position)
    {
        var line = lines[position.Line];
        if (position.Column == line.Length) return Next(position);
        var column = position.Column;
        if (!char.IsWhiteSpace(line[column]))
        {
            var isWord = IsWord(line[column]);
            while (column < line.Length && !char.IsWhiteSpace(line[column]) && IsWord(line[column]) == isWord) column++;
        }

        while (column < line.Length && char.IsWhiteSpace(line[column])) column++;
        return new TextPosition(position.Line, column);
    }

    private static bool IsWord(char value) => char.IsLetterOrDigit(value) || value is '_' or '@' or '#';

    private static string[] SplitLines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    /// <summary>Posição depois de escrever <paramref name="text"/> a partir de <paramref name="start"/>.</summary>
    private static TextPosition Advance(TextPosition start, string text)
    {
        var parts = SplitLines(text);
        return parts.Length == 1
            ? new TextPosition(start.Line, start.Column + text.Length)
            : new TextPosition(start.Line + parts.Length - 1, parts[parts.Length - 1].Length);
    }

    private TextPosition Clamp(TextPosition position)
    {
        var line = Math.Max(0, Math.Min(position.Line, lines.Count - 1));
        return new TextPosition(line, Math.Max(0, Math.Min(position.Column, lines[line].Length)));
    }

    private string GetText(TextPosition start, TextPosition end)
    {
        if (start.Line == end.Line) return lines[start.Line].Substring(start.Column, end.Column - start.Column);

        var text = new StringBuilder(lines[start.Line].Substring(start.Column));
        for (var i = start.Line + 1; i < end.Line; i++) text.Append("\r\n").Append(lines[i]);
        return text.Append("\r\n").Append(lines[end.Line], 0, end.Column).ToString();
    }

    private void ReplaceSelectedLines(Func<string, string> change)
    {
        var first = SelectionStart.Line;
        var last = SelectionEnd.Line;

        // Uma seleção que termina no começo de uma linha não inclui essa linha.
        if (last > first && SelectionEnd.Column == 0) last--;

        var changed = new string[last - first + 1];
        for (var i = 0; i < changed.Length; i++) changed[i] = change(lines[first + i]);

        var start = new TextPosition(first, 0);
        Replace(start, new TextPosition(last, lines[last].Length), string.Join("\n", changed), merge: false);
        Anchor = start;
        canMerge = false;
    }

    private void Replace(TextPosition start, TextPosition end, string text, bool merge)
    {
        var removed = GetText(start, end);
        if (removed.Length == 0 && text.Length == 0) return;

        if (merge && undo.Last is { } last)
        {
            last.Value = last.Value.Append(text);
        }
        else
        {
            undo.AddLast(new Edit(start, removed, text, Caret, Anchor));
            if (undo.Count > MaximumUndo) undo.RemoveFirst();
        }

        redo.Clear();
        Caret = Anchor = Apply(start, end, text);
        TextChanged?.Invoke();
    }

    private TextPosition Apply(TextPosition start, TextPosition end, string text)
    {
        var parts = SplitLines(text);
        var after = lines[end.Line].Substring(end.Column);
        var lastPart = parts[parts.Length - 1];
        var result = new TextPosition(
            start.Line + parts.Length - 1, (parts.Length == 1 ? start.Column : 0) + lastPart.Length);

        parts[0] = lines[start.Line].Substring(0, start.Column) + parts[0];
        parts[parts.Length - 1] += after;
        if (parts.Length == 1 && start.Line == end.Line)
        {
            lines[start.Line] = parts[0];
        }
        else
        {
            lines.RemoveRange(start.Line, end.Line - start.Line + 1);
            lines.InsertRange(start.Line, parts);
        }

        return result;
    }

    private sealed class Edit(TextPosition start, string removed, string inserted, TextPosition caretBefore, TextPosition anchorBefore)
    {
        public TextPosition Start { get; } = start;

        public string Removed { get; } = removed;

        public string Inserted { get; } = inserted;

        public TextPosition CaretBefore { get; } = caretBefore;

        public TextPosition AnchorBefore { get; } = anchorBefore;

        public Edit Append(string text) => new(Start, Removed, Inserted + text, CaretBefore, AnchorBefore);
    }
}
