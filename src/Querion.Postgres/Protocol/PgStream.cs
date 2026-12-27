using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Querion.Postgres.Protocol;

/// <summary>Tipo e tamanho de uma mensagem do servidor.</summary>
internal readonly struct PgHeader(char type, int length)
{
    public char Type { get; } = type;

    /// <summary>Bytes do conteúdo.</summary>
    public int Length { get; } = length;
}

/// <summary>
/// Monta e lê as mensagens do protocolo 3.0: https://www.postgresql.org/docs/current/protocol-message-formats.html
/// </summary>
internal sealed class PgStream(Stream stream) : IDisposable
{
    /// <summary>
    /// Só uma linha de resultado pode passar disto. Outra mensagem maior significa que quem respondeu não é um PostgreSQL.
    /// </summary>
    private const int MaximumLength = 32 * 1024 * 1024;

    public static readonly Encoding Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly byte[] input = new byte[16 * 1024];
    private readonly MemoryStream output = new();
    private int position;
    private int end;
    private long lengthPosition;

    /// <summary>Começa uma mensagem. Só as da abertura da conexão não têm tipo.</summary>
    public PgStream Begin(char type = '\0')
    {
        if (type != '\0') output.WriteByte((byte)type);
        lengthPosition = output.Position;
        return Write(0);
    }

    public PgStream Write(int value)
    {
        for (var shift = 24; shift >= 0; shift -= 8) output.WriteByte((byte)(value >> shift));
        return this;
    }

    public PgStream WriteShort(int value)
    {
        output.WriteByte((byte)(value >> 8));
        output.WriteByte((byte)value);
        return this;
    }

    public PgStream Write(byte[] value)
    {
        output.Write(value, 0, value.Length);
        return this;
    }

    /// <summary>Texto terminado em zero.</summary>
    public PgStream Write(string text)
    {
        // Um zero no meio cortaria o comando: "DELETE FROM x\0 WHERE ..." apagaria tudo.
        if (text.IndexOf('\0') >= 0) throw new PgConnectionException(PgProblem.NullCharacter, "Caractere nulo (U+0000) no texto.");
        Write(Encoding.GetBytes(text));
        output.WriteByte(0);
        return this;
    }

    public PgStream End()
    {
        var finish = output.Position;
        output.Position = lengthPosition;
        Write((int)(finish - lengthPosition));
        output.Position = finish;
        return this;
    }

    /// <summary>Joga fora o que foi montado e ainda não enviado.</summary>
    public void Discard()
    {
        // O que foi enviado pode ser a senha.
        Array.Clear(output.GetBuffer(), 0, (int)output.Length);
        output.SetLength(0);
    }

    public async Task FlushAsync()
    {
        await stream.WriteAsync(output.GetBuffer(), 0, (int)output.Length).ConfigureAwait(false);
        await stream.FlushAsync().ConfigureAwait(false);
        Discard();
    }

    public async Task<PgHeader> ReadHeaderAsync()
    {
        var header = await ReadAsync(5).ConfigureAwait(false);
        var type = (char)header[0];
        var length = PgBody.ToInt32(header, 1) - 4;
        if (length < 0 || (length > MaximumLength && type != 'D'))
        {
            throw new PgConnectionException(PgProblem.NotPostgres, "A resposta do servidor não segue o protocolo do PostgreSQL.");
        }

        return new PgHeader(type, length);
    }

    public async Task<byte[]> ReadAsync(int count)
    {
        var result = new byte[count];
        for (var done = 0; done < count;)
        {
            if (position == end) await FillAsync().ConfigureAwait(false);
            var part = Math.Min(count - done, end - position);
            Buffer.BlockCopy(input, position, result, done, part);
            position += part;
            done += part;
        }

        return result;
    }

    public async Task SkipAsync(int count)
    {
        while (count > 0)
        {
            if (position == end) await FillAsync().ConfigureAwait(false);
            var part = Math.Min(count, end - position);
            position += part;
            count -= part;
        }
    }

    public void Dispose() => stream.Dispose();

    private async Task FillAsync()
    {
        position = 0;
        end = 0;
        end = await stream.ReadAsync(input, 0, input.Length).ConfigureAwait(false);
        if (end == 0) throw new EndOfStreamException("O servidor encerrou a conexão.");
    }
}

/// <summary>Lê o conteúdo de uma mensagem, do começo ao fim.</summary>
internal sealed class PgBody(byte[] data)
{
    private int position;

    public static int ToInt32(byte[] data, int start) =>
        (data[start] << 24) | (data[start + 1] << 16) | (data[start + 2] << 8) | data[start + 3];

    public int ReadInt32()
    {
        Require(4);
        position += 4;
        return ToInt32(data, position - 4);
    }

    public int ReadInt16()
    {
        Require(2);
        position += 2;
        return (short)((data[position - 2] << 8) | data[position - 1]);
    }

    public string ReadText()
    {
        var stop = Array.IndexOf(data, (byte)0, position);
        if (stop < 0) throw Broken();
        var text = PgStream.Encoding.GetString(data, position, stop - position);
        position = stop + 1;
        return text;
    }

    public byte[] ReadBytes(int count)
    {
        Require(count);
        var result = new byte[count];
        Buffer.BlockCopy(data, position, result, 0, count);
        position += count;
        return result;
    }

    public byte[] ReadRest() => ReadBytes(data.Length - position);

    /// <summary>Campos de um erro ou aviso, cada um com a sua letra.</summary>
    public Dictionary<char, string> ReadFields()
    {
        var fields = new Dictionary<char, string>();
        while (position < data.Length && data[position] != 0)
        {
            var key = (char)data[position++];
            fields[key] = ReadText();
        }

        return fields;
    }

    private static PgConnectionException Broken() => new(PgProblem.NotPostgres, "O servidor enviou uma mensagem incompleta.");

    private void Require(int count)
    {
        if (count < 0 || count > data.Length - position) throw Broken();
    }
}
