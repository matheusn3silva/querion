using System.Collections.Generic;

namespace Querion.Core.Execution;

internal sealed class ResultColumn(string name, string typeName)
{
    public string Name { get; } = name;

    /// <summary>Nome do tipo no banco, como "date" ou "varchar".</summary>
    public string TypeName { get; } = typeName;
}

/// <summary>
/// Linhas de um resultado. A leitura do banco acrescenta linhas em segundo plano enquanto a tela
/// mostra as que já chegaram.
/// </summary>
internal sealed class ResultSet(IReadOnlyList<ResultColumn> columns)
{
    private readonly List<object?[]> rows = [];

    public IReadOnlyList<ResultColumn> Columns { get; } = columns;

    public int RowCount
    {
        get { lock (rows) return rows.Count; }
    }

    /// <summary>A leitura parou antes do fim.</summary>
    public bool IsPartial { get; set; }

    /// <summary>Algum valor passou do tamanho máximo e está incompleto.</summary>
    public bool HasCutValue { get; set; }

    /// <summary>Valor de uma célula. Nulo significa NULL no banco.</summary>
    public object? GetValue(int row, int column)
    {
        lock (rows) return rows[row][column];
    }

    public void Add(object?[] row)
    {
        lock (rows) rows.Add(row);
    }
}
