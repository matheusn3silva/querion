namespace Querion.Core.Execution;

/// <summary>Leitor que corta por conta própria os valores grandes demais, quando o servidor não faz isso.</summary>
internal interface ICutsValues
{
    /// <summary>Algum valor já lido foi cortado.</summary>
    bool HasCutValue { get; }
}
