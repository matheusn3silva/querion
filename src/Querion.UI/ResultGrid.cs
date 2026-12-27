using System;
using System.Drawing;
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
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        EnableHeadersVisualStyles = false;
        BackgroundColor = Theme.Surface;
        GridColor = Theme.Border;
        DefaultCellStyle.BackColor = Theme.Surface;
        DefaultCellStyle.ForeColor = Theme.Text;
        DefaultCellStyle.SelectionBackColor = Theme.Accent;
        DefaultCellStyle.SelectionForeColor = Color.White;
        ColumnHeadersDefaultCellStyle.BackColor = Theme.Background;
        ColumnHeadersDefaultCellStyle.ForeColor = Theme.Text;
        ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.Background;
        ColumnHeadersDefaultCellStyle.SelectionForeColor = Theme.Text;

        // A grade mostra textos encurtados. Copiar daqui entregaria dados cortados sem avisar;
        // a cópia completa entra na fase 2.
        ClipboardCopyMode = DataGridViewClipboardCopyMode.Disable;
    }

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
        using var graphics = CreateGraphics();
        var maximum = (int)(MaximumColumnWidth * graphics.DpiX / 96);
        foreach (DataGridViewColumn column in Columns)
        {
            if (column.Width > maximum) column.Width = maximum;
        }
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
        if (result.GetValue(e.RowIndex, e.ColumnIndex) is null) e.CellStyle.ForeColor = Theme.MutedText;
    }

    private static DataGridViewColumn[] CreateColumns(ResultSet result)
    {
        var columns = new DataGridViewColumn[result.Columns.Count];
        for (var i = 0; i < columns.Length; i++)
        {
            var name = result.Columns[i].Name;
            columns[i] = new DataGridViewTextBoxColumn
            {
                HeaderText = name.Length > 0 ? name : "(sem nome)",
                SortMode = DataGridViewColumnSortMode.NotSortable,

                // A soma dos pesos tem limite, e um resultado pode ter milhares de colunas.
                FillWeight = 1,
            };
        }

        return columns;
    }
}
