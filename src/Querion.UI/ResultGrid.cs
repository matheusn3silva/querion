using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Querion.Core.Execution;

namespace Querion.UI;

/// <summary>Mostra um resultado sem copiar as linhas: cada célula é pedida quando aparece.</summary>
internal sealed class ResultGrid : DataGridView
{
    private const int MaximumColumnWidth = 360;

    private ResultSet? result;
    private bool isSized;

    public ResultGrid()
    {
        DoubleBuffered = true;
        VirtualMode = true;
        ReadOnly = true;
        AllowUserToAddRows = false;
        AllowUserToDeleteRows = false;
        AllowUserToResizeRows = false;
        AutoGenerateColumns = false;
        RowHeadersVisible = false;
        BorderStyle = BorderStyle.None;
        CellBorderStyle = DataGridViewCellBorderStyle.Single;
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        ColumnHeadersHeight = Dpi.Px(27);
        RowTemplate.Height = Dpi.Px(27);
        EnableHeadersVisualStyles = false;
        BackgroundColor = Theme.Surface;
        Font = Theme.Fonts.Interface;
        GridColor = Theme.Border;
        DefaultCellStyle.BackColor = Theme.Surface;
        DefaultCellStyle.ForeColor = Theme.Text;
        DefaultCellStyle.Padding = new Padding(Dpi.Px(6), 0, Dpi.Px(6), 0);
        DefaultCellStyle.SelectionBackColor = Theme.Accent;
        DefaultCellStyle.SelectionForeColor = Color.White;
        ColumnHeadersDefaultCellStyle.BackColor = Theme.GridHeader;
        ColumnHeadersDefaultCellStyle.Font = Theme.Fonts.Bold;
        ColumnHeadersDefaultCellStyle.ForeColor = Theme.Text;
        ColumnHeadersDefaultCellStyle.Padding = DefaultCellStyle.Padding;
        ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.GridHeader;
        ColumnHeadersDefaultCellStyle.SelectionForeColor = Theme.Text;
        ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;

        // A cópia padrão usaria os textos encurtados da tela. A nossa usa os valores inteiros.
        ClipboardCopyMode = DataGridViewClipboardCopyMode.Disable;
    }

    /// <summary>O usuário pediu para exportar pelo menu.</summary>
    public event Action? ExportRequested;

    public ResultSet? Result => result;

    /// <summary>Mostra o resultado e as linhas que chegaram desde a última chamada.</summary>
    public void Render(ResultSet? value)
    {
        if (!ReferenceEquals(result, value))
        {
            RowCount = 0;
            Columns.Clear();
            result = value;
            isSized = false;
            if (value is not null) Columns.AddRange(CreateColumns(value));
        }

        if (value is null) return;

        var rows = value.RowCount;
        if (rows != RowCount) RowCount = rows;
        if (isSized || rows == 0) return;

        isSized = true;
        AutoResizeColumns(DataGridViewAutoSizeColumnsMode.DisplayedCells);
        var maximum = Dpi.Px(MaximumColumnWidth);
        foreach (DataGridViewColumn column in Columns)
        {
            if (column.Width > maximum) column.Width = maximum;
        }
    }

    public void CopySelection(bool withHeader)
    {
        if (result is null || RowCount == 0) return;

        List<int> rows;
        List<int> columns;
        HashSet<long>? cells = null;
        if (AreAllCellsSelected(includeInvisibleCells: true))
        {
            rows = Enumerable.Range(0, RowCount).ToList();
            columns = Enumerable.Range(0, ColumnCount).ToList();
        }
        else
        {
            var selected = SelectedCells.Cast<DataGridViewCell>().ToList();
            if (selected.Count == 0) return;
            rows = selected.Select(cell => cell.RowIndex).Distinct().OrderBy(row => row).ToList();
            columns = selected.Select(cell => cell.ColumnIndex).Distinct().OrderBy(column => column).ToList();

            // Seleção salteada: o que não foi escolhido sai vazio, e não com um valor que o usuário não pediu.
            if (selected.Count < rows.Count * columns.Count)
            {
                cells = new HashSet<long>(selected.Select(cell => Key(cell.RowIndex, cell.ColumnIndex)));
            }
        }

        var text = ResultExport.ToTabbedText(result, rows, columns, withHeader, cells is null ? null : (row, column) => cells.Contains(Key(row, column)));
        try
        {
            // Texto vazio não é aceito pela área de transferência.
            if (text.Length == 0) Clipboard.Clear();
            else Clipboard.SetText(text);
        }
        catch (ExternalException)
        {
            // Outro programa está usando a área de transferência.
            System.Media.SystemSounds.Beep.Play();
        }

        static long Key(int row, int column) => ((long)row << 32) | (uint)column;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.C:
            case Keys.Control | Keys.Insert:
                CopySelection(withHeader: false);
                return true;
            case Keys.Control | Keys.Shift | Keys.C:
                CopySelection(withHeader: true);
                return true;
            default:
                return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    protected override void OnCellMouseDown(DataGridViewCellMouseEventArgs e)
    {
        // O botão direito mantém a seleção, ou escolhe a célula se ela estava fora.
        if (e is { Button: MouseButtons.Right, RowIndex: >= 0, ColumnIndex: >= 0 } && !this[e.ColumnIndex, e.RowIndex].Selected)
        {
            CurrentCell = this[e.ColumnIndex, e.RowIndex];
        }

        base.OnCellMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Right && RowCount > 0) ShowMenu(e.Location);
    }

    protected override void OnCellValueNeeded(DataGridViewCellValueEventArgs e)
    {
        if (result is null || e.RowIndex >= result.RowCount) return;
        e.Value = result.GetValue(e.RowIndex, e.ColumnIndex) is { } value
            ? CellText.Format(value, result.Columns[e.ColumnIndex].TypeName)
            : "NULL";
    }

    protected override void OnCellFormatting(DataGridViewCellFormattingEventArgs e)
    {
        base.OnCellFormatting(e);
        if (result is null || e.RowIndex < 0 || e.RowIndex >= result.RowCount || e.CellStyle is null) return;
        if (result.GetValue(e.RowIndex, e.ColumnIndex) is not null) return;
        e.CellStyle.ForeColor = Theme.MutedText;
        e.CellStyle.Font = Theme.Fonts.Italic;
    }

    private static DataGridViewColumn[] CreateColumns(ResultSet result)
    {
        var columns = new DataGridViewColumn[result.Columns.Count];
        for (var i = 0; i < columns.Length; i++)
        {
            var name = result.Columns[i].Name;
            var column = new DataGridViewTextBoxColumn
            {
                HeaderText = name.Length > 0 ? name : "(sem nome)",
                SortMode = DataGridViewColumnSortMode.NotSortable,

                // A soma dos pesos tem limite, e um resultado pode ter milhares de colunas.
                FillWeight = 1,
            };
            if (CellText.IsNumber(result.Columns[i].TypeName))
            {
                column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
                column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
            }

            columns[i] = column;
        }

        return columns;
    }

    private void ShowMenu(Point location)
    {
        var menu = new ContextMenuStrip { Font = Theme.Fonts.Interface };
        Add("Copiar", "Ctrl+C", () => CopySelection(withHeader: false));
        Add("Copiar com cabeçalho", "Ctrl+Shift+C", () => CopySelection(withHeader: true));
        Add("Selecionar tudo", "Ctrl+A", SelectAll);
        menu.Items.Add(new ToolStripSeparator());
        var isPartial = result?.IsPartial == true;
        Add(isPartial ? string.Format(CultureInfo.CurrentCulture, "Exportar {0:N0} linhas para CSV…", RowCount) : "Exportar para CSV…", "", () => ExportRequested?.Invoke());
        menu.Closed += (_, _) => BeginInvoke(new Action(menu.Dispose));
        menu.Show(this, location);

        void Add(string text, string shortcut, Action action)
        {
            var item = new ToolStripMenuItem(text) { ShortcutKeyDisplayString = shortcut };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
    }
}
