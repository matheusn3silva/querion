using System;

namespace Querion.Core.Editing;

/// <summary>Lugar no texto. Linha e coluna contam de 0.</summary>
internal readonly struct TextPosition(int line, int column) : IEquatable<TextPosition>, IComparable<TextPosition>
{
    public int Line { get; } = line;

    public int Column { get; } = column;

    public static bool operator ==(TextPosition left, TextPosition right) => left.Equals(right);

    public static bool operator !=(TextPosition left, TextPosition right) => !left.Equals(right);

    public static bool operator <(TextPosition left, TextPosition right) => left.CompareTo(right) < 0;

    public static bool operator >(TextPosition left, TextPosition right) => left.CompareTo(right) > 0;

    public bool Equals(TextPosition other) => Line == other.Line && Column == other.Column;

    public override bool Equals(object? obj) => obj is TextPosition other && Equals(other);

    public override int GetHashCode() => (Line * 397) ^ Column;

    public int CompareTo(TextPosition other) => Line != other.Line ? Line.CompareTo(other.Line) : Column.CompareTo(other.Column);
}
