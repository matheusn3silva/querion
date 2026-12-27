using System;
using System.IO;
using System.Text;

namespace Querion.Oracle.Protocol;

internal enum OraPacket : byte
{
    Connect = 1,
    Accept = 2,
    Refuse = 4,
    Redirect = 5,
    Data = 6,
    Resend = 11,
    Marker = 12,
    Control = 14,
}

/// <summary>O servidor interrompeu a resposta. O que vem agora é o motivo, em outra mensagem.</summary>
internal sealed class OraInterruptedException : Exception;

/// <summary>
/// Monta e lê os pacotes do protocolo da Oracle e, dentro deles, números e textos.
/// </summary>
/// <remarks>
/// As mensagens não dizem o próprio tamanho: só se sabe onde uma termina depois de ler tudo. Por isso a leitura é
/// direta, fora da linha de execução da tela, e não assíncrona.
/// </remarks>
internal sealed class OraStream(Stream stream) : IDisposable
{
    private const int HeaderLength = 8;
    private const int DataHeaderLength = HeaderLength + 2;

    /// <summary>Tamanho máximo de um texto que leva só um byte de tamanho.</summary>
    private const int MaximumShortLength = 252;

    private const byte LongLength = 254;
    private const byte NullLength = 255;
    private const byte ResetMarker = 2;
    private const byte InterruptMarker = 3;

    /// <summary>Nenhum pacote passa disto. Um maior significa que quem respondeu não é um Oracle.</summary>
    private const int MaximumPacket = 2 * 1024 * 1024;

    public static readonly Encoding Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly object writing = new();
    private readonly MemoryStream output = new();
    private byte[] input = new byte[OraCapabilities.PacketSize];
    private int position;
    private int end;
    private byte sequence;
    private byte sentSequence;

    /// <summary>Tipo do pacote que está sendo lido.</summary>
    public OraPacket Packet { get; private set; }

    /// <summary>Opções do pacote que está sendo lido.</summary>
    public byte PacketFlags { get; private set; }

    /// <summary>Do Oracle 12 em diante, o tamanho do pacote ocupa quatro bytes, e não dois.</summary>
    public bool HasLongHeaders { get; set; }

    /// <summary>Do Oracle 12 em diante, um texto grande vem em pedaços de até 32 KB, e não de 64 bytes.</summary>
    public bool HasLongPieces { get; set; }

    /// <summary>Maior pacote que os dois lados aceitam.</summary>
    public int PacketSize { get; set; } = OraCapabilities.PacketSize;

    /// <summary>Protege os pacotes de dados, se o servidor aceitou.</summary>
    public OraCipher? Cipher { get; set; }

    public OraStream WriteByte(int value)
    {
        output.WriteByte((byte)value);
        return this;
    }

    public OraStream WriteInt16(int value) => WriteByte(value >> 8).WriteByte(value);

    public OraStream WriteInt32(long value) => WriteInt16((int)(value >> 16)).WriteInt16((int)value);

    /// <summary>Número com o tamanho antes: 0 é um byte só.</summary>
    public OraStream WriteNumber(long value)
    {
        if (value == 0) return WriteByte(0);
        var size = value <= byte.MaxValue ? 1 : value <= ushort.MaxValue ? 2 : value <= uint.MaxValue ? 4 : 8;
        WriteByte(size);
        for (var shift = (size - 1) * 8; shift >= 0; shift -= 8) WriteByte((byte)(value >> shift));
        return this;
    }

    public OraStream WriteRaw(byte[] value)
    {
        output.Write(value, 0, value.Length);
        return this;
    }

    /// <summary>Conteúdo com o tamanho antes, em pedaços se for grande.</summary>
    public OraStream WriteBytes(byte[] value)
    {
        if (value.Length <= MaximumShortLength) return WriteByte(value.Length).WriteRaw(value);

        var piece = HasLongPieces ? 32767 : 64;
        WriteByte(LongLength);
        for (var start = 0; start < value.Length; start += piece)
        {
            var size = Math.Min(piece, value.Length - start);
            if (HasLongPieces) WriteNumber(size);
            else WriteByte(size);
            output.Write(value, start, size);
        }

        return WriteByte(0);
    }

    /// <summary>Texto com o tamanho duas vezes, como nos pares de nome e valor do login.</summary>
    public OraStream WriteText(string text)
    {
        var value = Encoding.GetBytes(text);
        WriteNumber(value.Length);
        return value.Length > 0 ? WriteBytes(value) : this;
    }

    /// <summary>Começa o pedido de uma função do servidor.</summary>
    public OraStream BeginFunction(byte function, bool isPiggyback = false)
    {
        if (++sequence == 0) sequence = 1;
        return WriteByte(isPiggyback ? 17 : 3).WriteByte(function).WriteByte(sequence);
    }

    /// <summary>Esquece o que foi montado e não foi enviado.</summary>
    public void Discard()
    {
        Array.Clear(output.GetBuffer(), 0, (int)output.Length);
        output.SetLength(0);
        sequence = sentSequence;
    }

    /// <summary>Envia o que foi montado, em quantos pacotes precisar.</summary>
    public void Send(OraPacket type = OraPacket.Data, byte flags = 0)
    {
        sentSequence = sequence;
        var length = (int)output.Length;
        var content = output.GetBuffer();
        try
        {
            var header = type == OraPacket.Data ? DataHeaderLength + (Cipher?.Overhead ?? 0) : HeaderLength;
            for (var start = 0; start < length;)
            {
                var size = Math.Min(length - start, PacketSize - header);
                SendPacket(type, flags, content, start, size);
                start += size;
            }
        }
        finally
        {
            // O que foi enviado pode ser parte do login.
            Array.Clear(content, 0, length);
            output.SetLength(0);
        }
    }

    /// <summary>Pede ao servidor para parar o comando. Pode ser chamado enquanto outra linha de execução lê.</summary>
    public void SendInterrupt() => SendMarker(InterruptMarker);

    /// <summary>Lê o próximo pacote e para no começo do conteúdo dele.</summary>
    public void ReadPacket()
    {
        do
        {
            var header = new byte[HeaderLength];
            Fill(header, HeaderLength);
            var length = HasLongHeaders
                ? (header[0] << 24) | (header[1] << 16) | (header[2] << 8) | header[3]
                : (header[0] << 8) | header[1];
            if (length is < HeaderLength or > MaximumPacket) throw OraConnectionException.NotOracle();

            Packet = (OraPacket)header[4];
            PacketFlags = header[5];
            position = 0;
            end = length - HeaderLength;
            if (input.Length < end) input = new byte[end];
            Fill(input, end);

            // Um aviso fora de hora, como o de que o banco vai desligar. O motivo aparece no próximo comando.
        }
        while (Packet == OraPacket.Control);

        if (Packet != OraPacket.Data) return;

        // Depois do cabeçalho de um pacote de dados, há dois bytes de opções.
        position = 2;
        if (Cipher is not null && end > position + 1) end = position + Cipher.Unprotect(input, position, end - position);
    }

    /// <summary>O servidor parou no meio. Combina com ele o recomeço e para no começo da explicação.</summary>
    public void Restart()
    {
        SendMarker(ResetMarker);
        Cipher?.Restart();
        while (Packet != OraPacket.Marker || end < 3 || input[2] != ResetMarker) ReadPacket();
        while (Packet == OraPacket.Marker) ReadPacket();
    }

    public byte ReadByte()
    {
        Require();
        return input[position++];
    }

    public int ReadInt16() => (ReadByte() << 8) | ReadByte();

    public uint ReadInt32() => ((uint)ReadInt16() << 16) | (uint)ReadInt16();

    /// <summary>Número com o tamanho antes.</summary>
    public long ReadNumber()
    {
        var size = ReadByte();
        var isNegative = (size & 0x80) != 0;
        size &= 0x7F;
        if (size > 8) throw OraConnectionException.NotOracle();
        long value = 0;
        for (var i = 0; i < size; i++) value = (value << 8) | ReadByte();
        return isNegative ? -value : value;
    }

    public void SkipNumbers(int count)
    {
        for (var i = 0; i < count; i++) ReadNumber();
    }

    public void Skip(long count)
    {
        while (count > 0)
        {
            Require();
            var part = (int)Math.Min(count, end - position);
            position += part;
            count -= part;
        }
    }

    public byte[] ReadRaw(int count)
    {
        var result = new byte[count];
        ReadInto(result, 0, count);
        return result;
    }

    /// <summary>Conteúdo com o tamanho antes, ou nulo.</summary>
    public byte[]? ReadBytes() => ReadBytes(int.MaxValue, out _);

    /// <param name="maximum">O que passar disto é lido e descartado.</param>
    /// <param name="wasCut">Havia mais do que o máximo.</param>
    public byte[]? ReadBytes(int maximum, out bool wasCut)
    {
        wasCut = false;
        var size = ReadByte();
        if (size is 0 or NullLength) return null;
        if (size != LongLength) return ReadRaw(size);

        using var result = new MemoryStream();
        while (true)
        {
            var piece = HasLongPieces ? ReadNumber() : ReadByte();
            if (piece == 0) return result.ToArray();
            if (piece < 0) throw OraConnectionException.NotOracle();
            var wanted = Math.Min(piece, maximum - result.Length);
            while (wanted > 0)
            {
                Require();
                var part = (int)Math.Min(wanted, end - position);
                result.Write(input, position, part);
                position += part;
                wanted -= part;
                piece -= part;
            }

            if (piece > 0) wasCut = true;
            Skip(piece);
        }
    }

    /// <summary>Conteúdo com o tamanho duas vezes, ou nulo.</summary>
    public byte[]? ReadSizedBytes() => ReadNumber() > 0 ? ReadBytes() : null;

    public string ReadText() => ReadBytes() is { } value ? Encoding.GetString(value) : "";

    /// <summary>Texto com o tamanho duas vezes.</summary>
    public string ReadSizedText() => ReadSizedBytes() is { } value ? Encoding.GetString(value) : "";

    public void Dispose()
    {
        Cipher?.Dispose();
        stream.Dispose();
    }

    private void SendMarker(byte marker) => SendPacket(OraPacket.Marker, 0, [1, 0, marker], 0, 3);

    private void SendPacket(OraPacket type, byte flags, byte[] content, int start, int size)
    {
        var header = type == OraPacket.Data ? DataHeaderLength : HeaderLength;
        if (type == OraPacket.Data && Cipher is not null)
        {
            content = Cipher.Protect(content, start, size);
            start = 0;
            size = content.Length;
        }

        var packet = new byte[header + size];
        var length = packet.Length;
        if (HasLongHeaders)
        {
            packet[0] = (byte)(length >> 24);
            packet[1] = (byte)(length >> 16);
            packet[2] = (byte)(length >> 8);
            packet[3] = (byte)length;
        }
        else
        {
            packet[0] = (byte)(length >> 8);
            packet[1] = (byte)length;
        }

        packet[4] = (byte)type;
        packet[5] = flags;
        Buffer.BlockCopy(content, start, packet, header, size);
        try
        {
            lock (writing) stream.Write(packet, 0, length);
        }
        finally
        {
            Array.Clear(packet, 0, length);
        }
    }

    private void ReadInto(byte[] target, int start, int count)
    {
        while (count > 0)
        {
            Require();
            var part = Math.Min(count, end - position);
            Buffer.BlockCopy(input, position, target, start, part);
            position += part;
            start += part;
            count -= part;
        }
    }

    /// <summary>Garante que há o que ler, buscando outro pacote se preciso.</summary>
    private void Require()
    {
        while (position >= end)
        {
            ReadPacket();
            if (Packet == OraPacket.Marker) throw new OraInterruptedException();
        }
    }

    private void Fill(byte[] target, int count)
    {
        for (var done = 0; done < count;)
        {
            var read = stream.Read(target, done, count - done);
            if (read == 0) throw new EndOfStreamException("O servidor encerrou a conexão.");
            done += read;
        }
    }
}
