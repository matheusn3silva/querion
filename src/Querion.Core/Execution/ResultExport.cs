using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Querion.Core.Execution;

/// <summary>Leva um resultado para fora do programa, com os valores inteiros.</summary>
internal static class ResultExport
{
    /// <summary>Grava as linhas que já foram lidas.</summary>
    /// <remarks>NULL fica vazio e texto vazio vira "", para continuarem diferentes.</remarks>
    public static void WriteCsv(TextWriter output, ResultSet result, string separator)
    {
        var columns = result.Columns;
        for (var i = 0; i < columns.Count; i++)
        {
            if (i > 0) output.Write(separator);
            output.Write(Quote(columns[i].Name, separator));
        }

        output.Write("\r\n");
        var rows = result.RowCount;
        for (var row = 0; row < rows; row++)
        {
            for (var i = 0; i < columns.Count; i++)
            {
                if (i > 0) output.Write(separator);
                if (result.GetValue(row, i) is not { } value) continue;
                var text = CellText.FormatFull(value, columns[i].TypeName);
                output.Write(text.Length == 0 ? "\"\"" : Quote(text, separator));
            }

            output.Write("\r\n");
        }
    }

    /// <summary>Texto separado por tabulação, que as planilhas entendem ao colar.</summary>
    /// <param name="isSelected">Diz se uma célula entra; nulo inclui todas.</param>
    public static string ToTabbedText(
        ResultSet result, IReadOnlyList<int> rows, IReadOnlyList<int> columns, bool withHeader, Func<int, int, bool>? isSelected = null)
    {
        var output = new StringBuilder();
        if (withHeader) AppendLine(column => result.Columns[column].Name);
        foreach (var row in rows)
        {
            AppendLine(column => isSelected?.Invoke(row, column) == false
                ? ""
                : result.GetValue(row, column) is { } value
                ? CellText.FormatFull(value, result.Columns[column].TypeName)
                : "NULL");
        }

        // Uma célula só vai pura, para colar no meio de um texto.
        if (rows.Count == 1 && columns.Count == 1 && !withHeader)
        {
            return result.GetValue(rows[0], columns[0]) is { } single
                ? CellText.FormatFull(single, result.Columns[columns[0]].TypeName)
                : "NULL";
        }

        return output.ToString();

        void AppendLine(Func<int, string> getText)
        {
            if (output.Length > 0) output.Append("\r\n");
            for (var i = 0; i < columns.Count; i++)
            {
                if (i > 0) output.Append('\t');
                output.Append(Quote(getText(columns[i]), "\t"));
            }
        }
    }

    private static string Quote(string text, string separator)
    {
        var needsQuotes = text.IndexOfAny(['"', '\r', '\n']) >= 0 || text.IndexOf(separator, StringComparison.Ordinal) >= 0;
        return needsQuotes ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
    }
}
