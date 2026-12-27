// As anotações de nulo das classes base mudam entre o .NET Framework e o .NET moderno.
#pragma warning disable CS8764, CS8765

using System;
using System.Collections;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Querion.Core.Execution;

namespace Querion.Core.Drivers;

/// <summary>
/// Resposta de um comando, lida linha a linha conforme chega. Cada comando tem um resultado só.
/// </summary>
internal abstract class DriverReader : DbDataReader, ICutsValues
{
    public abstract bool HasCutValue { get; }

    public override bool HasRows => throw new NotSupportedException();

    public override int Depth => 0;

    /// <summary>Valores da linha atual.</summary>
    protected object?[] Row { get; set; } = [];

    public override object this[int ordinal] => GetValue(ordinal);

    public override object this[string name] => throw new NotSupportedException();

    /// <summary>Quem lê já tem o bastante: o servidor pode parar, e isso não é um erro.</summary>
    public abstract void Stop();

    /// <summary>Lê até o fim, para um erro atrasado aparecer.</summary>
    public override async Task<bool> NextResultAsync(CancellationToken cancellationToken)
    {
        while (await ReadAsync(cancellationToken).ConfigureAwait(false))
        {
        }

        return false;
    }

    public override bool Read() => ReadAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override bool NextResult() => NextResultAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override void Close()
    {
        if (!IsClosed) NextResult();
    }

    public override object GetValue(int ordinal) => Row[ordinal] ?? DBNull.Value;

    public override bool IsDBNull(int ordinal) => Row[ordinal] is null;

    public override string GetString(int ordinal) => (string)GetValue(ordinal);

    public override Type GetFieldType(int ordinal) => typeof(object);

    public override int GetValues(object[] values) => throw new NotSupportedException();

    public override int GetOrdinal(string name) => throw new NotSupportedException();

    public override IEnumerator GetEnumerator() => throw new NotSupportedException();

    public override DataTable GetSchemaTable() => throw new NotSupportedException();

    public override bool GetBoolean(int ordinal) => throw new NotSupportedException();

    public override byte GetByte(int ordinal) => throw new NotSupportedException();

    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();

    public override char GetChar(int ordinal) => throw new NotSupportedException();

    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();

    public override DateTime GetDateTime(int ordinal) => throw new NotSupportedException();

    public override decimal GetDecimal(int ordinal) => throw new NotSupportedException();

    public override double GetDouble(int ordinal) => throw new NotSupportedException();

    public override float GetFloat(int ordinal) => throw new NotSupportedException();

    public override Guid GetGuid(int ordinal) => throw new NotSupportedException();

    public override short GetInt16(int ordinal) => throw new NotSupportedException();

    public override int GetInt32(int ordinal) => throw new NotSupportedException();

    public override long GetInt64(int ordinal) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) Close();
        base.Dispose(disposing);
    }
}
