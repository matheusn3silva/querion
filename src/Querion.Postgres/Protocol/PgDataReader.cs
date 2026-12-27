// As anotações de nulo das classes base mudam entre o .NET Framework e o .NET moderno.
#pragma warning disable CS8764, CS8765

using System;
using System.Collections;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Querion.Core.Execution;

namespace Querion.Postgres.Protocol;

/// <summary>Lê a resposta de um comando do usuário, linha a linha, conforme ela chega.</summary>
internal sealed class PgDataReader : DbDataReader, ICutsValues
{
    /// <summary>Código do servidor para um comando cancelado a pedido.</summary>
    private const string Cancelled = "57014";

    private readonly PgSession session;
    private readonly string sql;
    private CancellationTokenRegistration registration;
    private Column[] columns = [];
    private object?[] row = [];

    /// <summary>Respostas que ainda são dos comandos de proteção, antes da do usuário. Depois dela, fica negativo.</summary>
    private int skipped;

    private int recordsAffected = -1;
    private PgException? failure;
    private bool isFinished;
    private volatile bool wasStopped;

    private PgDataReader(PgSession session, string sql)
    {
        this.session = session;
        this.sql = sql;
    }

    public bool HasCutValue { get; private set; }

    public override int FieldCount => columns.Length;

    public override int RecordsAffected => recordsAffected;

    public override bool IsClosed => isFinished;

    public override bool HasRows => throw new NotSupportedException();

    public override int Depth => 0;

    public override object this[int ordinal] => GetValue(ordinal);

    public override object this[string name] => throw new NotSupportedException();

    public static async Task<PgDataReader> ExecuteAsync(PgSession session, string sql, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var reader = new PgDataReader(session, sql) { skipped = await session.SendAsync(sql).ConfigureAwait(false) };
        reader.registration = token.Register(session.RequestCancel);

        // Para na descrição das colunas ou, se não houver resultado, no fim.
        await reader.AdvanceAsync().ConfigureAwait(false);
        return reader;
    }

    /// <summary>Quem lê já tem o bastante: o servidor pode parar, e isso não é um erro.</summary>
    public void Stop()
    {
        if (isFinished) return;
        wasStopped = true;
        session.RequestCancel();
    }

    public override Task<bool> ReadAsync(CancellationToken cancellationToken) => AdvanceAsync();

    /// <summary>Cada comando tem um resultado só. Isto lê até o fim, para um erro atrasado aparecer.</summary>
    public override async Task<bool> NextResultAsync(CancellationToken cancellationToken)
    {
        while (await AdvanceAsync().ConfigureAwait(false))
        {
        }

        return false;
    }

    public override bool Read() => ReadAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override bool NextResult() => NextResultAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override void Close()
    {
        if (!isFinished) NextResult();
    }

    public override object GetValue(int ordinal) => row[ordinal] ?? DBNull.Value;

    public override bool IsDBNull(int ordinal) => row[ordinal] is null;

    public override string GetString(int ordinal) => (string)GetValue(ordinal);

    public override string GetName(int ordinal) => columns[ordinal].Name;

    public override string GetDataTypeName(int ordinal) => PgValues.NameOf(columns[ordinal].Type);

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

    /// <summary>Lê até a próxima linha, ou até a descrição das colunas na primeira vez.</summary>
    /// <returns>Falso quando a resposta terminou.</returns>
    private async Task<bool> AdvanceAsync()
    {
        if (isFinished) return false;
        try
        {
            while (true)
            {
                var header = await session.Stream.ReadHeaderAsync().ConfigureAwait(false);
                if (header.Type == 'D')
                {
                    if (wasStopped)
                    {
                        await session.Stream.SkipAsync(header.Length).ConfigureAwait(false);
                        continue;
                    }

                    await ReadRowAsync(header.Length).ConfigureAwait(false);
                    return true;
                }

                var body = new PgBody(await session.Stream.ReadAsync(header.Length).ConfigureAwait(false));
                switch (header.Type)
                {
                    case 'T':
                        columns = ReadColumns(body);
                        return true;
                    case 'C':
                        if (skipped-- == 0) ReadTag(body.ReadText());
                        break;
                    case 'I':
                        skipped--;
                        break;
                    case 'E':
                        failure ??= new PgException(body.ReadFields());
                        break;
                    case 'Z':
                        session.EndExchange(body);
                        await FinishAsync().ConfigureAwait(false);
                        return false;
                    default:
                        session.Handle(header.Type, body);
                        break;
                }
            }
        }
        catch (Exception error) when (error is not PgException)
        {
            isFinished = true;
            registration.Dispose();
            session.Abort();

            // Antes de fechar a conexão, o servidor costuma dizer o motivo.
            if (failure is not null) throw failure;
            throw;
        }
    }

    private async Task FinishAsync()
    {
        isFinished = true;
        registration.Dispose();
        await session.RestoreAsync(failure is not null).ConfigureAwait(false);
        if (failure is null || (wasStopped && failure.Code == Cancelled)) return;
        failure.Locate(sql);
        throw failure;
    }

    private static Column[] ReadColumns(PgBody body)
    {
        var result = new Column[body.ReadInt16()];
        for (var i = 0; i < result.Length; i++)
        {
            var name = body.ReadText();

            // Tabela (4 bytes) e coluna (2) de origem, tipo, tamanho (2), detalhe do tipo (4) e formato (2).
            body.ReadBytes(6);
            result[i] = new Column(name, body.ReadInt32());
            body.ReadBytes(8);
        }

        return result;
    }

    private async Task ReadRowAsync(int length)
    {
        const int maximum = DatabaseSession.MaximumValueBytes;
        var values = new object?[columns.Length];
        if (length <= maximum)
        {
            var body = new PgBody(await session.Stream.ReadAsync(length).ConfigureAwait(false));
            CheckCount(body.ReadInt16());
            for (var i = 0; i < values.Length; i++)
            {
                var size = body.ReadInt32();
                if (size >= 0) values[i] = PgValues.Convert(columns[i].Type, PgStream.Encoding.GetString(body.ReadBytes(size)));
            }
        }
        else
        {
            // Um valor pode ter 1 GB. Só o começo dele vai para a memória.
            CheckCount(new PgBody(await session.Stream.ReadAsync(2).ConfigureAwait(false)).ReadInt16());
            for (var i = 0; i < values.Length; i++)
            {
                var size = PgBody.ToInt32(await session.Stream.ReadAsync(4).ConfigureAwait(false), 0);
                if (size < 0) continue;
                var piece = await session.Stream.ReadAsync(Math.Min(size, maximum)).ConfigureAwait(false);
                var usable = piece.Length;
                if (size > maximum)
                {
                    HasCutValue = true;
                    usable = PgValues.WholeCharacters(piece);
                    await session.Stream.SkipAsync(size - maximum).ConfigureAwait(false);
                }

                values[i] = PgValues.Convert(columns[i].Type, PgStream.Encoding.GetString(piece, 0, usable));
            }
        }

        row = values;
    }

    private void CheckCount(int count)
    {
        if (count != columns.Length) throw new PgConnectionException(PgProblem.NotPostgres, "O servidor enviou uma linha com colunas a mais ou a menos.");
    }

    /// <summary>Resumo do comando, como "UPDATE 12" ou "INSERT 0 3".</summary>
    private void ReadTag(string tag)
    {
        var parts = tag.Split(' ');
        switch (parts[0])
        {
            case "INSERT" or "UPDATE" or "DELETE" or "MERGE":
                if (long.TryParse(parts.Last(), NumberStyles.None, CultureInfo.InvariantCulture, out var count))
                {
                    recordsAffected = (int)Math.Min(count, int.MaxValue);
                }

                break;
            case "BEGIN" or "START" or "COMMIT" or "ROLLBACK" or "PREPARE":
                session.NoticeTransactionCommand();
                break;
        }
    }

    private readonly struct Column(string name, int type)
    {
        public string Name { get; } = name;

        /// <summary>Número do tipo no catálogo do servidor. Os dos tipos básicos nunca mudam.</summary>
        public int Type { get; } = type;
    }
}
