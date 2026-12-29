using System;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Querion.Core.Editing;
using Querion.Core.Sql;

namespace Querion.UI;

/// <summary>Editor de SQL com cores e número de linha. Desenha só as linhas que aparecem.</summary>
internal sealed class CodeEditor : Control
{
    private const int TabSize = 4;

    private readonly SqlDialect dialect;
    private readonly TextDocument document = new();
    private readonly EditorFont font = new(Theme.Fonts.Editor, Theme.Fonts.EditorBold);
    private readonly VScrollBar vertical = new() { Cursor = Cursors.Default, Dock = DockStyle.Right, Visible = false };
    private readonly HScrollBar horizontal = new() { Cursor = Cursors.Default, Dock = DockStyle.Bottom, Visible = false };
    private readonly int lineHeight;

    private SyntaxMap? syntax;
    private int topLine;
    private int leftColumn;
    private int? errorLine;

    /// <summary>Coluna que o cursor tenta manter ao subir e descer por linhas curtas.</summary>
    private int? wantedColumn;

    public CodeEditor(SqlDialect dialect)
    {
        this.dialect = dialect;
        SetStyle(
            ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw | ControlStyles.Selectable,
            true);
        AccessibleRole = AccessibleRole.Text;
        BackColor = Theme.Surface;
        Cursor = Cursors.IBeam;
        lineHeight = font.Height + Dpi.Px(4);
        Controls.Add(vertical);
        Controls.Add(horizontal);
        vertical.ValueChanged += (_, _) => ScrollTo(vertical.Value, leftColumn);
        horizontal.ValueChanged += (_, _) => ScrollTo(topLine, horizontal.Value);
        document.TextChanged += OnDocumentChanged;
        TabStop = true;
    }

    /// <summary>O texto mudou.</summary>
    public event Action? Edited;

    /// <summary>Texto inteiro. Não use em cada letra digitada: ele é montado de novo a cada leitura.</summary>
    public override string Text
    {
        get => document.Text;
        set => document.Text = value ?? "";
    }

    public bool HasSelection => document.HasSelection;

    public string SelectedText => document.SelectedText;

    /// <summary>Linha em que a seleção começa, contando de 1.</summary>
    public int SelectionFirstLine => document.SelectionStart.Line + 1;

    /// <summary>Linha destacada por causa de um erro, contando de 1. Some quando o texto muda.</summary>
    public int? ErrorLine
    {
        get => errorLine;
        set
        {
            errorLine = value;
            Invalidate();
        }
    }

    public void SelectAll()
    {
        document.SelectAll();
        AfterMove();
    }

    /// <summary>Escreve no lugar da seleção, como se o usuário colasse.</summary>
    public void Write(string text)
    {
        document.Insert(text);
        AfterMove();
    }

    public void GoToLine(int line)
    {
        document.MoveTo(new TextPosition(line - 1, 0), extend: false);
        AfterMove();
        Focus();
    }

    /// <summary>Dá à janela do editor um nome que outros programas, como leitores de tela, encontram.</summary>
    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.Caption = AccessibleName;
            return parameters;
        }
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new EditorAccessibleObject(this);

    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) switch
    {
        Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown => true,
        Keys.Enter => (keyData & Keys.Control) == 0,
        Keys.Tab => (keyData & (Keys.Control | Keys.Alt)) == 0,
        _ => base.IsInputKey(keyData),
    };

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Alt) return;
        e.Handled = e.SuppressKeyPress = e.Control ? HandleControlKey(e.KeyCode, e.Shift) : HandleKey(e.KeyCode, e.Shift);
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        if (e.Handled || char.IsControl(e.KeyChar)) return;
        document.Insert(e.KeyChar.ToString());
        e.Handled = true;
        AfterMove();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        var position = GetPosition(e.Location);
        if (e.Button == MouseButtons.Right)
        {
            if (!document.HasSelection) document.MoveTo(position, extend: false);
            AfterMove();
            ShowMenu(e.Location);
            return;
        }

        if (e.Button != MouseButtons.Left) return;
        if (e.X < GutterWidth) document.SelectLine(position.Line);
        else if (e.Clicks == 2) document.SelectWord(position);
        else document.MoveTo(position, extend: (ModifierKeys & Keys.Shift) != 0);
        AfterMove();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Cursor = e.X < GutterWidth ? Cursors.Default : Cursors.IBeam;
        if (e.Button != MouseButtons.Left || !Capture || e.Clicks > 1) return;
        var position = GetPosition(e.Location);
        if (position == document.Caret) return;
        document.MoveTo(position, extend: true);
        AfterMove();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ScrollTo(topLine - (e.Delta * SystemInformation.MouseWheelScrollLines / SystemInformation.MouseWheelScrollDelta), leftColumn);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);

        // O cursor do Windows não gasta processador e é o que lupa e leitor de tela acompanham.
        _ = CreateCaret(Handle, IntPtr.Zero, Math.Max(1, Dpi.Px(1)), lineHeight);
        PlaceCaret();
        _ = ShowCaret(Handle);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        _ = DestroyCaret();
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateScrollBars();
        PlaceCaret();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var canvas = new TextCanvas(e.Graphics, font);
        canvas.Fill(0, 0, Width, Height, Theme.Surface);
        var last = Math.Min(document.LineCount - 1, topLine + VisibleLines);
        for (var i = topLine; i <= last; i++) PaintLine(canvas, i, Dpi.Px(6) + ((i - topLine) * lineHeight));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) font.Dispose();
        base.Dispose(disposing);
    }

    private SyntaxMap Syntax => syntax ??= new SyntaxMap(document, dialect);

    private int GutterWidth =>
        Dpi.Px(24) + (Math.Max(2, document.LineCount.ToString(CultureInfo.InvariantCulture).Length) * font.CharacterWidth);

    private int VisibleLines => Math.Max(1, (Height - Dpi.Px(6) - (horizontal.Visible ? horizontal.Height : 0)) / lineHeight);

    private int VisibleColumns =>
        Math.Max(1, (Width - GutterWidth - (vertical.Visible ? vertical.Width : 0)) / font.CharacterWidth);

    private void PaintLine(TextCanvas canvas, int index, int y)
    {
        var line = document.GetLine(index);
        var gutter = GutterWidth;
        var isError = errorLine == index + 1;
        if (isError) canvas.Fill(0, y, Width, lineHeight, Theme.ErrorLine);
        else if (Focused && !document.HasSelection && document.Caret.Line == index) canvas.Fill(0, y, Width, lineHeight, Theme.CurrentLine);

        PaintSelection(canvas, index, line, y);

        var textY = y + ((lineHeight - font.Height) / 2);
        var done = 0;
        foreach (var run in Syntax.GetRuns(index, line.Length))
        {
            WriteText(done, run.Column, Theme.Text, false);
            WriteText(run.Column, run.Column + run.Length, run.Color, run.IsBold);
            done = run.Column + run.Length;
        }

        WriteText(done, line.Length, Theme.Text, false);

        // O número vem por último, para cobrir o texto que rolou para baixo dele.
        var background = isError ? Theme.ErrorLine : Theme.Surface;
        if (leftColumn > 0) canvas.Fill(0, y, gutter - Dpi.Px(2), lineHeight, background);
        var number = (index + 1).ToString(CultureInfo.InvariantCulture);
        var numberX = gutter - Dpi.Px(12) - (number.Length * font.CharacterWidth);
        canvas.Write(number, numberX, textY, isError ? Theme.Danger : Theme.MutedText, false);

        void WriteText(int from, int to, Color color, bool isBold)
        {
            if (to <= from) return;
            var column = ToScreenColumn(line, from);
            var text = line.Substring(from, to - from);
            if (text.IndexOf('\t') >= 0) text = ExpandTabs(text, column);

            // Só o que cabe na tela: uma linha pode ter centenas de milhares de letras.
            var hidden = Math.Max(0, leftColumn - column);
            if (hidden >= text.Length || column - leftColumn > VisibleColumns) return;
            var visible = Math.Min(text.Length - hidden, VisibleColumns + 1);
            canvas.Write(text.Substring(hidden, visible), gutter + ((column + hidden - leftColumn) * font.CharacterWidth), textY, color, isBold);
        }
    }

    private void PaintSelection(TextCanvas canvas, int index, string line, int y)
    {
        if (!document.HasSelection) return;
        var start = document.SelectionStart;
        var end = document.SelectionEnd;
        if (index < start.Line || index > end.Line) return;

        var from = index == start.Line ? ToScreenColumn(line, start.Column) : 0;
        var to = index == end.Line ? ToScreenColumn(line, end.Column) : ToScreenColumn(line, line.Length) + 1;
        from = Math.Max(from, leftColumn);
        to = Math.Min(to, leftColumn + VisibleColumns + 1);
        canvas.Fill(
            GutterWidth + ((from - leftColumn) * font.CharacterWidth), y, (to - from) * font.CharacterWidth, lineHeight, Theme.EditorSelection);
    }

    private static int ToScreenColumn(string line, int column)
    {
        var result = 0;
        for (var i = 0; i < column; i++) result += line[i] == '\t' ? TabSize - (result % TabSize) : 1;
        return result;
    }

    private static int FromScreenColumn(string line, int screenColumn)
    {
        var current = 0;
        for (var i = 0; i < line.Length; i++)
        {
            var width = line[i] == '\t' ? TabSize - (current % TabSize) : 1;
            if (screenColumn < current + ((width + 1) / 2)) return i;
            current += width;
        }

        return line.Length;
    }

    private static string ExpandTabs(string text, int column)
    {
        var result = new System.Text.StringBuilder();
        foreach (var character in text)
        {
            if (character == '\t') result.Append(' ', TabSize - ((column + result.Length) % TabSize));
            else result.Append(character);
        }

        return result.ToString();
    }

    private bool HandleControlKey(Keys key, bool shift)
    {
        switch (key)
        {
            case Keys.A:
                document.SelectAll();
                break;
            case Keys.C or Keys.Insert:
                Copy();
                break;
            case Keys.X:
                Cut();
                break;
            case Keys.V:
                Paste();
                break;
            case Keys.Z when shift:
            case Keys.Y:
                document.Redo();
                break;
            case Keys.Z:
                document.Undo();
                break;
            case Keys.Left:
                document.MoveTo(document.FindWordStart(document.Caret), shift);
                break;
            case Keys.Right:
                document.MoveTo(document.FindNextWord(document.Caret), shift);
                break;
            case Keys.Home:
                document.MoveTo(default, shift);
                break;
            case Keys.End:
                document.MoveTo(document.End, shift);
                break;
            case Keys.Up:
                ScrollTo(topLine - 1, leftColumn);
                return true;
            case Keys.Down:
                ScrollTo(topLine + 1, leftColumn);
                return true;
            case Keys.Back:
                document.DeleteBackward(word: true);
                break;
            case Keys.Delete:
                document.DeleteForward(word: true);
                break;
            default:
                return false;
        }

        AfterMove();
        return true;
    }

    private bool HandleKey(Keys key, bool shift)
    {
        switch (key)
        {
            case Keys.Left:
                document.MoveTo(document.HasSelection && !shift ? document.SelectionStart : document.Previous(document.Caret), shift);
                break;
            case Keys.Right:
                document.MoveTo(document.HasSelection && !shift ? document.SelectionEnd : document.Next(document.Caret), shift);
                break;
            case Keys.Up:
                MoveVertically(-1, shift);
                return true;
            case Keys.Down:
                MoveVertically(1, shift);
                return true;
            case Keys.PageUp:
                MoveVertically(-VisibleLines, shift);
                return true;
            case Keys.PageDown:
                MoveVertically(VisibleLines, shift);
                return true;
            case Keys.Home:
                MoveToLineStart(shift);
                break;
            case Keys.End:
                document.MoveTo(new TextPosition(document.Caret.Line, int.MaxValue), shift);
                break;
            case Keys.Enter:
                document.InsertNewLine();
                break;
            case Keys.Tab when shift:
                document.UnindentSelection();
                break;
            case Keys.Tab:
                document.IndentSelection();
                break;
            case Keys.Back:
                document.DeleteBackward(word: false);
                break;
            case Keys.Delete when shift:
                Cut();
                break;
            case Keys.Delete:
                document.DeleteForward(word: false);
                break;
            case Keys.Insert when shift:
                Paste();
                break;
            default:
                return false;
        }

        AfterMove();
        return true;
    }

    /// <summary>Vai para o começo do texto da linha; se já estiver nele, para a coluna zero.</summary>
    private void MoveToLineStart(bool extend)
    {
        var line = document.GetLine(document.Caret.Line);
        var indent = line.Length - line.TrimStart().Length;
        document.MoveTo(new TextPosition(document.Caret.Line, document.Caret.Column == indent ? 0 : indent), extend);
    }

    private void MoveVertically(int distance, bool extend)
    {
        var caret = document.Caret;
        var wanted = wantedColumn ?? ToScreenColumn(document.GetLine(caret.Line), caret.Column);
        var line = Math.Max(0, Math.Min(caret.Line + distance, document.LineCount - 1));
        document.MoveTo(new TextPosition(line, FromScreenColumn(document.GetLine(line), wanted)), extend);
        AfterMove();
        wantedColumn = wanted;
    }

    private void Copy()
    {
        if (document.HasSelection) TrySetClipboard(document.SelectedText);
    }

    private void Cut()
    {
        if (document.HasSelection && TrySetClipboard(document.SelectedText)) document.DeleteSelection();
    }

    private void Paste()
    {
        try
        {
            if (Clipboard.ContainsText()) document.Insert(Clipboard.GetText());
        }
        catch (ExternalException)
        {
            // Outro programa está usando a área de transferência.
            System.Media.SystemSounds.Beep.Play();
        }
    }

    private static bool TrySetClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (ExternalException)
        {
            System.Media.SystemSounds.Beep.Play();
            return false;
        }
    }

    private void ShowMenu(Point location)
    {
        var menu = new ContextMenuStrip { Font = Theme.Fonts.Interface };
        Add("Desfazer", "Ctrl+Z", document.CanUndo, document.Undo);
        Add("Refazer", "Ctrl+Y", document.CanRedo, document.Redo);
        menu.Items.Add(new ToolStripSeparator());
        Add("Recortar", "Ctrl+X", document.HasSelection, Cut);
        Add("Copiar", "Ctrl+C", document.HasSelection, Copy);
        Add("Colar", "Ctrl+V", true, Paste);
        menu.Items.Add(new ToolStripSeparator());
        Add("Selecionar tudo", "Ctrl+A", true, document.SelectAll);
        menu.Closed += (_, _) => BeginInvoke(new Action(menu.Dispose));
        menu.Show(this, location);

        void Add(string text, string shortcut, bool isEnabled, Action action)
        {
            var item = new ToolStripMenuItem(text) { Enabled = isEnabled, ShortcutKeyDisplayString = shortcut };
            item.Click += (_, _) =>
            {
                action();
                AfterMove();
            };
            menu.Items.Add(item);
        }
    }

    private TextPosition GetPosition(Point point)
    {
        var row = (int)Math.Floor((point.Y - Dpi.Px(6)) / (double)lineHeight);
        var line = Math.Max(0, Math.Min(topLine + row, document.LineCount - 1));
        var column = leftColumn + (int)Math.Round((point.X - GutterWidth) / (double)font.CharacterWidth);
        return new TextPosition(line, FromScreenColumn(document.GetLine(line), Math.Max(0, column)));
    }

    private void OnDocumentChanged()
    {
        syntax = null;
        errorLine = null;
        wantedColumn = null;
        UpdateScrollBars();
        Invalidate();
        Edited?.Invoke();
    }

    private void AfterMove()
    {
        wantedColumn = null;
        var caret = document.Caret;
        var column = ToScreenColumn(document.GetLine(caret.Line), caret.Column);
        var top = Math.Min(topLine, caret.Line);
        if (caret.Line >= top + VisibleLines) top = caret.Line - VisibleLines + 1;
        var left = Math.Min(leftColumn, column);
        if (column >= left + VisibleColumns) left = column - VisibleColumns + 1;
        ScrollTo(top, left);
        Invalidate();
    }

    private void ScrollTo(int top, int left)
    {
        top = Math.Max(0, Math.Min(top, document.LineCount - 1));
        left = Math.Max(0, left);
        if (top != topLine || left != leftColumn)
        {
            topLine = top;
            leftColumn = left;
            UpdateScrollBars();
            Invalidate();
        }

        PlaceCaret();
    }

    private void UpdateScrollBars()
    {
        if (!IsHandleCreated) return;
        Update(vertical, document.LineCount, VisibleLines, topLine);
        Update(horizontal, Syntax.LongestLine + 1, VisibleColumns, leftColumn);

        static void Update(ScrollBar bar, int total, int visible, int value)
        {
            bar.Visible = total > visible || value > 0;
            bar.LargeChange = visible;
            bar.Maximum = Math.Max(total - 1, value + visible - 1);
            bar.Value = value;
        }
    }

    private void PlaceCaret()
    {
        if (!Focused) return;
        var caret = document.Caret;
        var x = GutterWidth + ((ToScreenColumn(document.GetLine(caret.Line), caret.Column) - leftColumn) * font.CharacterWidth);
        var y = Dpi.Px(6) + ((caret.Line - topLine) * lineHeight);
        _ = SetCaretPos(x < GutterWidth ? -100 : x, y);
    }

    [DllImport("user32.dll")]
    private static extern bool CreateCaret(IntPtr window, IntPtr image, int width, int height);

    [DllImport("user32.dll")]
    private static extern bool ShowCaret(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool SetCaretPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool DestroyCaret();

    private sealed class EditorAccessibleObject(CodeEditor editor) : ControlAccessibleObject(editor)
    {
        public override string Value
        {
            get => editor.Text;
            set => editor.Text = value;
        }
    }
}
