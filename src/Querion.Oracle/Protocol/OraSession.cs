using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Querion.Core.Drivers;
using Querion.Core.Execution;

namespace Querion.Oracle.Protocol;

/// <summary>Uma coluna do resultado, como o servidor descreveu.</summary>
internal sealed class OraColumn(string name, int type, long size, bool isNational)
{
    public string Name { get; } = name;

    public int Type { get; } = type;

    public long Size { get; } = size;

    /// <summary>NCHAR, NVARCHAR2 ou NCLOB: usam o outro conjunto de caracteres do banco.</summary>
    public bool IsNational { get; } = isNational;

    /// <summary>
    /// Um CLOB ou BLOB vem como LONG: o conteúdo chega junto da linha, sem uma ida à rede por valor. O Oracle 11 não
    /// converte um CLOB para o LONG comum, só para o LONG VARCHAR.
    /// </summary>
    public int FetchType => Type switch
    {
        OraType.Clob => OraType.LongVarchar,
        OraType.Blob => OraType.LongRaw,
        _ => Type,
    };
}

/// <summary>Resposta a um comando.</summary>
internal sealed class OraResult
{
    public IReadOnlyList<OraColumn> Columns { get; set; } = [];

    /// <summary>Linhas que já chegaram e ainda não foram lidas.</summary>
    public Queue<object?[]> Rows { get; } = new();

    /// <summary>Número do cursor aberto no servidor, ou zero.</summary>
    public int Cursor { get; set; }

    /// <summary>O servidor ainda tem linhas para mandar.</summary>
    public bool HasMore { get; set; }

    /// <summary>Linhas alteradas, ou -1 se o comando não altera linhas.</summary>
    public long RowsAffected { get; set; } = -1;

    public bool HasCutValue { get; set; }

    /// <summary>Última linha lida. O servidor não repete um valor igual ao da linha de cima.</summary>
    public object?[] Last { get; set; } = [];
}

/// <summary>
/// Uma sessão no servidor: login, execução, busca de linhas e cancelamento. Os métodos esperam a rede, então são
/// chamados fora da linha de execução da tela.
/// </summary>
/// <remarks>
/// Protocolo escrito a partir de dois drivers de código aberto, o python-oracledb e o go-ora. Ver LICENCAS-DE-TERCEIROS.md.
/// </remarks>
internal sealed class OraSession : IDisposable
{
    private const int NoDataFound = 1403;
    private const int Cancelled = 1013;
    private const int FirstRows = 100;
    private const int MoreRows = 500;

    /// <summary>Com CLOB ou BLOB, cada linha pode ter vários megabytes.</summary>
    private const int LargeRows = 20;

    private const int MaximumRedirects = 5;

    private readonly object gate = new();
    private readonly OraOptions options;
    private readonly Action<string> onMessage;
    private readonly List<int> cursorsToClose = [];
    private Socket socket;
    private NetworkStream network;
    private OraStream stream;
    private bool usesTls;
    private volatile bool isOpen = true;
    private bool isBusy;
    private bool isInterrupted;
    private bool isAnswering;
    private bool wasRestarted;
    private byte[] serverCapabilities = [];
    private byte version = OraCapabilities.Newest;
    private int nationalCharset;

    // Situação da resposta que está sendo lida.
    private bool isFinished;
    private OraException? failure;
    private byte[]? sentColumns;
    private long lastCount;
    private int lastCursor;

    private OraSession(OraOptions options, Action<string> onMessage)
    {
        this.options = options;
        this.onMessage = onMessage;
        socket = null!;
        network = null!;
        stream = null!;
    }

    public bool IsOpen => isOpen;

    /// <summary>Há uma alteração não gravada nem desfeita.</summary>
    public bool HasTransaction { get; private set; }

    /// <summary>Versão do servidor, como 19 ou 11.</summary>
    public int ServerVersion { get; private set; }

    public static OraSession Open(OraOptions options, Action<string> onMessage, CancellationToken token)
    {
        var session = new OraSession(options, onMessage);
        try
        {
            using var registration = token.Register(session.Abort);
            session.Connect(token);
            session.RequireSafeNetwork();
            session.Negotiate();
            session.LogIn();
            token.ThrowIfCancellationRequested();
            return session;
        }
        catch (Exception)
        {
            session.Abort();
            token.ThrowIfCancellationRequested();
            throw;
        }
    }

    /// <summary>Executa um comando. Se for uma consulta, traz as primeiras linhas.</summary>
    public OraResult Execute(string sql, CancellationToken token)
    {
        var text = OraStream.Encoding.GetBytes(sql);
        var word = FirstWord(sql);
        var isQuery = word is "SELECT" or "WITH";
        var isBlock = word is "BEGIN" or "DECLARE" or "CALL" or "<<";
        var result = new OraResult();
        var isReading = false;
        Enter(token);
        try
        {
            const int parse = 0x01;
            const int execute = 0x20;
            const int fetch = 0x40;
            const int notBlock = 0x8000;
            WriteExecute(parse | execute | (isQuery ? fetch : 0) | (isBlock ? 0 : notBlock), 0, text, isQuery, []);
            Exchange(type => HandleRows(type, result));
            EndExecute(result, isQuery);
            if (failure is not null)
            {
                failure.Locate(text);
                throw failure;
            }

            if (word is "INSERT" or "UPDATE" or "DELETE" or "MERGE") result.RowsAffected = lastCount;

            if (isQuery && result.Columns.Any(column => column.FetchType != column.Type))
            {
                // Com CLOB ou BLOB, o servidor só descreve. Agora o programa diz como quer receber cada coluna.
                result.Rows.Clear();
                const int define = 0x10;
                WriteExecute(define, result.Cursor, [], isQuery: true, result.Columns);
                Exchange(type => HandleRows(type, result));
                EndExecute(result, isQuery);
                if (failure is not null) throw failure;
            }

            isReading = isQuery;
            return result;
        }
        finally
        {
            // Só uma consulta continua sendo lida. O servidor limita os cursores abertos por sessão, em geral a 300.
            if (!isReading) CloseCursor(result);
            Leave();
        }
    }

    /// <summary>Busca mais linhas de uma consulta aberta.</summary>
    public void Fetch(OraResult result, CancellationToken token)
    {
        Enter(token);
        try
        {
            WriteFunction(5).WriteNumber(result.Cursor).WriteNumber(HasLargeColumn(result) ? LargeRows : MoreRows);
            Exchange(type => HandleRows(type, result));
            EndExecute(result, isQuery: true);
            if (failure is not null) throw failure;
        }
        finally
        {
            Leave();
        }
    }

    /// <summary>O programa não vai ler mais. O servidor é avisado no próximo pedido.</summary>
    public void CloseCursor(OraResult result)
    {
        if (result.Cursor != 0) cursorsToClose.Add(result.Cursor);
        result.Cursor = 0;
        result.HasMore = false;
    }

    public void Commit() => ExecuteFunction(14);

    public void Rollback() => ExecuteFunction(15);

    /// <summary>Pede ao servidor para parar o comando em andamento. Pode ser chamado de outra linha de execução.</summary>
    public void RequestCancel()
    {
        lock (gate)
        {
            if (!isBusy || !isOpen || isInterrupted) return;
            isInterrupted = true;

            // Entre um pedido e outro, não há o que interromper: o próximo nem é enviado.
            if (!isAnswering) return;
            try
            {
                stream.SendInterrupt();
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException)
            {
                // A conexão caiu. Quem está lendo vai perceber.
            }
        }
    }

    /// <summary>Fecha sem avisar o servidor, que desfaz o que estiver aberto.</summary>
    public void Abort()
    {
        isOpen = false;
        socket?.Dispose();
    }

    /// <summary>
    /// Fecha a sessão sem gravar nada. No Oracle, a despedida grava o que estiver pendente. Por isso ela só é enviada
    /// depois que o servidor confirma que desfez. Se algo der errado, a conexão cai, e o servidor desfaz.
    /// </summary>
    /// <remarks>
    /// Pode levar alguns segundos. Um comando em andamento é cancelado antes: se a conexão só caísse, o servidor
    /// continuaria executando, com as tabelas presas.
    /// </remarks>
    public void Dispose()
    {
        const int patience = 2000;
        try
        {
            RequestCancel();
            if (WaitUntilIdle(patience))
            {
                socket.SendTimeout = socket.ReceiveTimeout = patience;
                WriteFunction(15);
                Exchange(_ => false);
                if (failure is null && !HasTransaction)
                {
                    WriteFunction(9);
                    stream.Send();
                }
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or SocketException or OraException or OraConnectionException)
        {
            // Quem fecha não espera mais nada do servidor.
        }

        Abort();
    }

    internal static string FirstWord(string sql)
    {
        var match = Regex.Match(sql, @"\G(?:\s+|\(|--[^\n]*(?:\n|$)|/\*[\s\S]*?\*/)*(<<|[A-Za-z]+)");
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : "";
    }

    private static bool HasLargeColumn(OraResult result) =>
        result.Columns.Any(column => IsLong(column.FetchType));

    private static bool IsLong(int type) => type is OraType.Long or OraType.LongVarchar or OraType.LongRaw;

    /// <remarks>
    /// Um cancelamento que chega com a sessão parada não tem o que interromper. Por isso o pedido é conferido aqui, na mesma
    /// trava: ou ele aparece agora, ou encontra a sessão ocupada.
    /// </remarks>
    private void Enter(CancellationToken token)
    {
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (!isOpen) throw new EndOfStreamException("A conexão está fechada.");
            if (isBusy) throw new InvalidOperationException("A conexão já está executando um comando.");
            isBusy = true;
            isInterrupted = false;
        }
    }

    private void Leave()
    {
        lock (gate) isBusy = false;
    }

    /// <summary>Espera o comando em andamento terminar e ocupa a sessão.</summary>
    private bool WaitUntilIdle(int milliseconds)
    {
        var watch = Stopwatch.StartNew();
        while (isOpen)
        {
            lock (gate)
            {
                if (!isBusy)
                {
                    isBusy = true;
                    isInterrupted = false;
                    return true;
                }
            }

            if (watch.ElapsedMilliseconds > milliseconds) return false;
            Thread.Sleep(20);
        }

        return false;
    }

    private void ExecuteFunction(byte function)
    {
        Enter(CancellationToken.None);
        try
        {
            WriteFunction(function);
            Exchange(_ => false);
            if (failure is not null) throw failure;
        }
        finally
        {
            Leave();
        }
    }

    private void Connect(CancellationToken token)
    {
        const byte startTlsAgain = 0x08;

        var descriptor = options.Describe();
        string host = options.Host;
        var port = options.Port;
        byte flags = 0;
        usesTls = options.UsesTls;
        for (var redirects = 0; redirects <= MaximumRedirects; redirects++)
        {
            OpenSocket(host, port, token);
            SendConnect(descriptor, flags);
            ReadFirstAnswer();
            while (stream.Packet == OraPacket.Resend)
            {
                // O ouvinte passou a conexão para outro processo, que não conhece a chave do primeiro.
                if (usesTls && (stream.PacketFlags & startTlsAgain) != 0) OpenStream(host);
                SendConnect(descriptor, flags);
                stream.ReadPacket();
            }

            switch (stream.Packet)
            {
                case OraPacket.Accept:
                    ReadAccept();
                    return;
                case OraPacket.Refuse:
                    stream.Skip(2);
                    throw Refused(OraStream.Encoding.GetString(stream.ReadRaw(stream.ReadInt16())));
                case OraPacket.Redirect:
                    // O ouvinte manda conectar em outro endereço, como em um RAC.
                    var target = OraStream.Encoding.GetString(stream.ReadRaw(stream.ReadInt16()));
                    var separator = target.IndexOf('\0');
                    var address = separator < 0 ? target : target.Substring(0, separator);
                    var newHost = Regex.Match(address, @"\(\s*HOST\s*=\s*([^)\s]+)\s*\)", RegexOptions.IgnoreCase);
                    var newPort = Regex.Match(address, @"\(\s*PORT\s*=\s*(\d+)\s*\)", RegexOptions.IgnoreCase);
                    if (!newHost.Success || !newPort.Success) throw OraConnectionException.NotOracle();
                    host = newHost.Groups[1].Value;
                    port = int.Parse(newPort.Groups[1].Value, CultureInfo.InvariantCulture);
                    usesTls = Regex.IsMatch(address, @"\(\s*PROTOCOL\s*=\s*tcps\s*\)", RegexOptions.IgnoreCase);
                    if (separator >= 0)
                    {
                        descriptor = target.Substring(separator + 1);
                        flags = 0x04;
                    }

                    socket.Dispose();
                    break;
                default:
                    throw OraConnectionException.NotOracle();
            }
        }

        throw new OraConnectionException(OraProblem.Refused, "O servidor redirecionou a conexão vezes demais.");
    }

    private void ReadFirstAnswer()
    {
        try
        {
            stream.ReadPacket();
        }
        catch (IOException error) when (isOpen && !usesTls)
        {
            // É o que uma porta TCPS faz quando a conversa começa sem criptografia.
            throw new OraConnectionException(OraProblem.NoAnswer, error.Message);
        }
    }

    private void OpenSocket(string host, int port, CancellationToken token)
    {
        var addresses = IPAddress.TryParse(host, out var fixedAddress) ? [fixedAddress] : Dns.GetHostAddresses(host);
        SocketException? error = null;

        foreach (var address in Network.Sort(addresses))
        {
            token.ThrowIfCancellationRequested();
            socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                socket.Connect(new IPEndPoint(address, port));
                Network.KeepAlive(socket);
            }
            catch (SocketException failed)
            {
                error ??= failed;
                socket.Dispose();
                continue;
            }

            network = new NetworkStream(socket, ownsSocket: true);
            OpenStream(host);
            return;
        }

        throw error ?? new SocketException((int)SocketError.HostNotFound);
    }

    /// <summary>Começa a conversa, pela criptografia do Windows se o endereço pedir.</summary>
    private void OpenStream(string host)
    {
        if (!usesTls)
        {
            stream = new OraStream(network);
            return;
        }

        try
        {
            stream = new OraStream(Tls.OpenAsync(network, host, options.TrustsAnyCertificate || IsLocal).GetAwaiter().GetResult());
        }
        catch (UntrustedCertificateException error)
        {
            throw new OraConnectionException(OraProblem.UntrustedCertificate, error.Message);
        }
        catch (IOException error) when (isOpen)
        {
            // O servidor desligou no meio da combinação, em vez de dizer o motivo.
            throw new AuthenticationException(error.Message, error);
        }
    }

    /// <summary>O servidor está neste computador, então nada passa pela rede.</summary>
    private bool IsLocal => Network.IsLocal(((IPEndPoint)socket.RemoteEndPoint!).Address);

    /// <summary>
    /// Sem uma boa criptografia, só continua se o usuário aceitar. A senha nunca vai aberta, e nesta hora ela ainda não foi usada.
    /// </summary>
    private void RequireSafeNetwork()
    {
        if (usesTls || options.AllowsUnencrypted || IsLocal) return;
        if (stream.Cipher is not { Encrypts: true }) throw new OraConnectionException(OraProblem.Unencrypted, "A conexão com este servidor não é criptografada.");
        if (stream.Cipher.HasShortKey) throw new OraConnectionException(OraProblem.WeakEncryption, "A chave deste servidor é curta demais.");
    }

    private void SendConnect(string descriptor, byte flags)
    {
        const int newestVersion = 317;
        const int oldestVersion = 300;
        const int dataOffset = 74;
        const int maximumInside = 230;
        const byte wantsNativeEncryption = 0x01;
        const byte onlyTls = 0x80 | 0x04;

        // Com o certificado, a criptografia da Oracle por cima não acrescentaria nada.
        var security = usesTls ? onlyTls : wantsNativeEncryption;
        var data = OraStream.Encoding.GetBytes(descriptor);
        stream.WriteInt16(newestVersion).WriteInt16(oldestVersion).WriteInt16(1)
            .WriteInt16(OraCapabilities.PacketSize).WriteInt16(OraCapabilities.PacketSize).WriteInt16(0x4F98)
            .WriteInt16(0).WriteInt16(1).WriteInt16(data.Length).WriteInt16(dataOffset).WriteInt32(0)
            .WriteByte(security).WriteByte(security).WriteRaw(new byte[24])
            .WriteInt32(OraCapabilities.PacketSize).WriteInt32(OraCapabilities.PacketSize).WriteInt32(0).WriteInt32(0);

        // Um pedido grande vai em outro pacote.
        if (data.Length > maximumInside) stream.Send(OraPacket.Connect, flags);
        stream.WriteRaw(data);
        stream.Send(data.Length > maximumInside ? OraPacket.Data : OraPacket.Connect, data.Length > maximumInside ? (byte)0 : flags);
    }

    private void ReadAccept()
    {
        const int longHeaders = 315;
        const byte hasNegotiation = 0x01;
        const byte refusesNegotiation = 0x04;
        const byte needsNegotiation = 0x10;
        const byte cannotNegotiate = 0x08;

        var protocol = stream.ReadInt16();
        stream.Skip(2);
        long size = stream.ReadInt16();
        stream.Skip(8);
        var security = stream.ReadByte();
        var other = stream.ReadByte();
        if (usesTls && (security & needsNegotiation) != 0)
        {
            throw new OraConnectionException(OraProblem.IncompatibleEncryption, "O servidor exige a criptografia nativa da Oracle além do TCPS.");
        }

        if (protocol >= longHeaders)
        {
            stream.Skip(8);
            size = stream.ReadInt32();
            stream.HasLongHeaders = true;
        }

        if (size is < 512 or > 2 * 1024 * 1024) throw OraConnectionException.NotOracle();
        stream.PacketSize = (int)size;
        if (!usesTls && (security & hasNegotiation) != 0 && (security & refusesNegotiation) == 0 && (other & cannotNegotiate) == 0)
        {
            stream.Cipher = OraNegotiation.Run(stream);
        }
    }

    private static OraConnectionException Refused(string answer)
    {
        var match = Regex.Match(answer, @"\(ERR\s*=\s*(\d+)\)", RegexOptions.IgnoreCase);
        var number = match.Success && int.TryParse(match.Groups[1].Value, out var parsed) ? parsed : 0;
        var message = number > 0 ? "ORA-" + number.ToString("00000", CultureInfo.InvariantCulture) : answer.Trim();
        return number is 12660 or 12650 or 12268 or 12269
            ? new OraConnectionException(OraProblem.IncompatibleEncryption, message, number)
            : new OraConnectionException(OraProblem.Refused, message, number);
    }

    /// <summary>Combina com o servidor o formato das mensagens e dos dados.</summary>
    private void Negotiate()
    {
        const byte protocol = 1;
        const byte dataTypes = 2;

        stream.WriteByte(protocol).WriteByte(6).WriteByte(0).WriteRaw(Encoding.ASCII.GetBytes("Querion\0"));
        Exchange(type =>
        {
            if (type != protocol) return false;
            stream.Skip(2);
            while (stream.ReadByte() != 0)
            {
                // Nome do sistema do servidor.
            }

            stream.Skip(3);
            var elements = stream.ReadByte() | (stream.ReadByte() << 8);
            stream.Skip(elements * 5);
            var formats = stream.ReadRaw(stream.ReadInt16());
            if (formats.Length < 7 || formats.Length < 11 + formats[5] + formats[6]) throw OraConnectionException.NotOracle();
            var start = 6 + formats[5] + formats[6];
            nationalCharset = (formats[start + 3] << 8) | formats[start + 4];
            serverCapabilities = stream.ReadBytes() ?? [];
            stream.ReadBytes();
            return isFinished = true;
        });

        if (serverCapabilities.Length <= OraCapabilities.VersionIndex) throw OraConnectionException.NotOracle();
        version = Math.Min(OraCapabilities.Newest, serverCapabilities[OraCapabilities.VersionIndex]);
        if (version < 6) throw new OraConnectionException(OraProblem.OldServer, "O servidor é anterior ao Oracle 11.2.");
        stream.HasLongPieces = OraCapabilities.HasLongPieces(serverCapabilities);

        // Os conjuntos de caracteres vão com o byte menor na frente.
        stream.WriteByte(dataTypes);
        for (var i = 0; i < 2; i++) stream.WriteByte(OraCapabilities.Utf8).WriteByte(OraCapabilities.Utf8 >> 8);
        stream.WriteByte(3).WriteBytes(OraCapabilities.Compile(version)).WriteBytes(OraCapabilities.Runtime());
        foreach (var pair in OraCapabilities.Types(version))
        {
            stream.WriteInt16(pair.Type).WriteInt16(pair.Converted).WriteInt16(pair.Representation).WriteInt16(0);
        }

        stream.WriteInt16(0);
        Exchange(type =>
        {
            if (type != dataTypes) return false;
            while (stream.ReadInt16() != 0)
            {
                if (stream.ReadInt16() != 0) stream.Skip(4);
            }

            return isFinished = true;
        });
    }

    private void LogIn()
    {
        const byte firstPhase = 118;
        const byte secondPhase = 115;
        const int logOn = 0x001;
        const int withPassword = 0x100;

        var values = new Dictionary<string, string>();
        var verifier = 0;
        WriteLogin(firstPhase, logOn,
        [
            new("AUTH_TERMINAL", "unknown"),
            new("AUTH_PROGRAM_NM", "Querion"),
            new("AUTH_MACHINE", Environment.MachineName),
            new("AUTH_PID", "1234"),
            new("AUTH_SID", Environment.UserName),
        ]);
        Exchange(ReadValues);
        if (failure is not null) throw failure;

        var password = ReadPassword();
        OraLogin login;
        try
        {
            login = new OraLogin(password, verifier, values);
        }
        finally
        {
            Array.Clear(password, 0, password.Length);
        }

        var pairs = new List<LoginValue> { new("AUTH_SESSKEY", login.SessionKeyPart, 1) };
        if (login.SpeedyKey is { } speedyKey) pairs.Add(new("AUTH_PBKDF2_SPEEDY_KEY", speedyKey));
        pairs.Add(new("AUTH_PASSWORD", login.EncryptedPassword));
        pairs.Add(new("SESSION_CLIENT_CHARSET", OraCapabilities.Utf8.ToString(CultureInfo.InvariantCulture)));
        pairs.Add(new("SESSION_CLIENT_DRIVER_NAME", "Querion"));
        pairs.Add(new("SESSION_CLIENT_VERSION", "16777216"));
        pairs.Add(new("AUTH_ALTER_SESSION", $"ALTER SESSION SET TIME_ZONE='{LocalZone()}'\0", 1));
        WriteLogin(secondPhase, logOn | withPassword, pairs);
        Exchange(ReadValues);
        if (failure is not null) throw failure;
        login.Verify(values);
        if (long.TryParse(values.TryGetValue("AUTH_VERSION_NO", out var text) ? text : "", out var number)) ServerVersion = (int)(number >> 24);

        bool ReadValues(byte type)
        {
            const byte parameters = 8;
            if (type != parameters) return false;
            for (var count = stream.ReadNumber(); count > 0; count--)
            {
                var name = stream.ReadSizedText();
                values[name] = stream.ReadSizedText();
                var flags = (int)stream.ReadNumber();
                if (name == "AUTH_VFR_DATA") verifier = flags;
            }

            return true;
        }
    }

    private static string LocalZone()
    {
        var offset = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
        return (offset < TimeSpan.Zero ? "-" : "+") + offset.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
    }

    private void WriteLogin(byte phase, int mode, IReadOnlyCollection<LoginValue> pairs)
    {
        var user = OraStream.Encoding.GetBytes(options.User);
        WriteFunction(phase).WriteByte(user.Length > 0 ? 1 : 0).WriteNumber(user.Length).WriteNumber(mode)
            .WriteByte(1).WriteNumber(pairs.Count).WriteByte(1).WriteByte(1);
        if (user.Length > 0) stream.WriteBytes(user);
        foreach (var pair in pairs) stream.WriteText(pair.Name).WriteText(pair.Value).WriteNumber(pair.Flags);
    }

    /// <summary>Começa um pedido. Os cursores que ninguém lê mais vão de carona.</summary>
    private OraStream WriteFunction(byte function)
    {
        const byte closeCursors = 105;
        if (cursorsToClose.Count > 0)
        {
            stream.BeginFunction(closeCursors, isPiggyback: true).WriteByte(1).WriteNumber(cursorsToClose.Count);
            foreach (var cursor in cursorsToClose) stream.WriteNumber(cursor);
        }

        return stream.BeginFunction(function);
    }

    private void WriteExecute(int options, int cursor, byte[] sql, bool isQuery, IReadOnlyList<OraColumn> defines)
    {
        const byte execute = 94;
        const int lengthOfList = 13;
        var rows = isQuery ? FirstRows : 1;

        WriteFunction(execute).WriteNumber(options).WriteNumber(cursor).WriteByte(cursor == 0 ? 1 : 0).WriteNumber(sql.Length)
            .WriteByte(1).WriteNumber(lengthOfList)
            .WriteByte(0).WriteByte(0).WriteNumber(0).WriteNumber(rows).WriteNumber(int.MaxValue)
            .WriteByte(0).WriteNumber(0)
            .WriteRaw(new byte[5])
            .WriteByte(defines.Count > 0 ? 1 : 0).WriteNumber(defines.Count)
            .WriteNumber(0).WriteByte(0).WriteByte(1)
            .WriteRaw(new byte[5]);
        if (version >= OraCapabilities.Version12) stream.WriteRaw(new byte[3]);
        if (version >= OraCapabilities.Version12R2) stream.WriteRaw(new byte[5]);
        if (version >= OraCapabilities.Version12R2Extended) stream.WriteRaw(new byte[2]);
        if (cursor == 0) stream.WriteBytes(sql);

        // Lista de 13 opções. Só estas mudam de um comando para outro.
        stream.WriteNumber(cursor == 0 ? 1 : 0).WriteNumber(isQuery ? cursor == 0 ? 0 : rows : 1).WriteRaw(new byte[5])
            .WriteNumber(isQuery ? 1 : 0).WriteRaw(new byte[5]);
        foreach (var column in defines) WriteDefine(column);
    }

    private void WriteDefine(OraColumn column)
    {
        const int maximumLong = 0x3FFFFFFF;
        var isText = column.FetchType is OraType.Varchar or OraType.Char or OraType.Long or OraType.LongVarchar;
        var type = column.FetchType is OraType.RowId or OraType.UniversalRowId ? OraType.Varchar : column.FetchType;
        var size = column.FetchType switch
        {
            OraType.Long or OraType.LongVarchar or OraType.LongRaw => maximumLong,
            OraType.RowId or OraType.UniversalRowId => 5267,
            _ => column.Size,
        };
        stream.WriteByte(type).WriteByte(3).WriteByte(0).WriteByte(0).WriteNumber(size).WriteNumber(0).WriteNumber(0)
            .WriteNumber(0).WriteNumber(0).WriteNumber(isText ? OraCapabilities.Utf8 : 0).WriteByte(isText ? column.IsNational ? 2 : 1 : 0).WriteNumber(0);
        if (version >= OraCapabilities.Version12R2) stream.WriteNumber(0);
    }

    /// <summary>Envia o que foi montado e lê a resposta até o fim.</summary>
    /// <param name="handle">Trata um tipo de mensagem, e devolve falso se não conhecer.</param>
    private void Exchange(Func<byte, bool> handle)
    {
        failure = null;
        sentColumns = null;
        lastCursor = 0;
        wasRestarted = false;
        lock (gate)
        {
            if (isInterrupted)
            {
                // Nada foi enviado, então a conexão continua boa.
                stream.Discard();
                throw new OperationCanceledException();
            }

            isAnswering = true;
        }

        try
        {
            stream.Send();
            cursorsToClose.Clear();
            ReadAnswer(handle);
            bool mustConsume;
            lock (gate)
            {
                isAnswering = false;
                mustConsume = isInterrupted && !wasRestarted;
            }

            if (mustConsume)
            {
                // O pedido de parar chegou depois do fim. A resposta a ele não pode sobrar para o próximo comando.
                var previous = failure;
                socket.ReceiveTimeout = 5000;
                ReadAnswer(_ => false);
                socket.ReceiveTimeout = 0;
                if (failure is { Number: Cancelled }) failure = previous;
            }
        }
        catch (Exception error)
        {
            // Sem saber onde a resposta termina, a conexão não serve mais.
            Abort();
            if (failure is not null && error is IOException) throw failure;
            throw;
        }
    }

    private void ReadAnswer(Func<byte, bool> handle)
    {
        isFinished = false;
        stream.ReadPacket();
        if (stream.Packet == OraPacket.Marker) Restart();
        while (!isFinished)
        {
            try
            {
                if (stream.Packet != OraPacket.Data) throw OraConnectionException.NotOracle();
                var type = stream.ReadByte();
                if (!handle(type)) HandleCommon(type);
            }
            catch (OraInterruptedException)
            {
                Restart();
            }
        }
    }

    private void Restart()
    {
        lock (gate) wasRestarted = true;
        stream.Restart();
    }

    /// <summary>Mensagens que podem vir em qualquer resposta.</summary>
    private void HandleCommon(byte type)
    {
        switch (type)
        {
            case 4:
                ReadError();
                break;
            case 8:
                ReadParameters();
                break;
            case 9:
                ReadStatus();
                if (OraCapabilities.SendsSequence(serverCapabilities)) stream.ReadNumber();
                isFinished = true;
                break;
            case 15:
                var number = stream.ReadNumber();
                var length = stream.ReadNumber();
                stream.ReadNumber();
                if (number != 0 && length > 0) onMessage(stream.ReadText().TrimEnd());
                break;
            case 23:
                ReadServerNotice();
                break;
            default:
                throw new OraConnectionException(OraProblem.NotOracle, $"O servidor enviou uma mensagem desconhecida (tipo {type}).");
        }
    }

    private void ReadStatus()
    {
        const int inTransaction = 0x02;
        HasTransaction = (stream.ReadNumber() & inTransaction) != 0;
    }

    /// <summary>Fim de um comando. Apesar do nome no protocolo, vem também quando deu certo.</summary>
    private void ReadError()
    {
        if (OraCapabilities.SendsStatus(serverCapabilities)) ReadStatus();
        if (OraCapabilities.SendsSequence(serverCapabilities)) stream.ReadNumber();
        lastCount = stream.ReadNumber();
        var number = (int)stream.ReadNumber();
        stream.SkipNumbers(2);
        lastCursor = (int)stream.ReadNumber();
        var offset = (int)stream.ReadNumber();

        // Tipo do comando, gravidade, opções, opções do cursor, parâmetro e aviso.
        stream.Skip(6);
        SkipRowId();
        stream.ReadNumber();
        stream.Skip(2);
        stream.SkipNumbers(2);
        stream.ReadSizedBytes();
        if (version < OraCapabilities.Version12)
        {
            for (var i = 0; i < 3; i++) stream.ReadSizedBytes();
        }
        else
        {
            SkipBatchErrors();
            number = (int)stream.ReadNumber();
            lastCount = stream.ReadNumber();
        }

        if (number != 0) failure = new OraException(number, stream.ReadText().TrimEnd(), Math.Max(0, offset));
        if (failure is { EndsSession: true }) Abort();
        isFinished = true;
    }

    private void SkipRowId()
    {
        stream.SkipNumbers(2);
        stream.Skip(1);
        stream.SkipNumbers(2);
    }

    /// <summary>Só vêm preenchidos em comandos em lote, que o programa não usa.</summary>
    private void SkipBatchErrors()
    {
        if (stream.ReadNumber() != 0 || stream.ReadNumber() != 0 || stream.ReadNumber() != 0) throw OraConnectionException.NotOracle();
    }

    private void ReadParameters()
    {
        stream.SkipNumbers((int)stream.ReadNumber());
        stream.Skip(stream.ReadNumber());
        ReadPairs((int)stream.ReadNumber());
        if (version > 4) stream.Skip(stream.ReadNumber());
    }

    private void ReadPairs(int count)
    {
        for (var i = 0; i < count; i++)
        {
            stream.ReadSizedBytes();
            stream.ReadSizedBytes();
            stream.ReadNumber();
        }
    }

    /// <summary>Avisos do servidor sobre a sessão. O programa só precisa pular o tamanho certo de cada um.</summary>
    private void ReadServerNotice()
    {
        switch (stream.ReadByte())
        {
            case 1 or 3:
                break;
            case 2:
                stream.ReadNumber();
                stream.ReadBytes();
                break;
            case 4:
                stream.ReadNumber();
                stream.Skip(1);
                var count = (int)stream.ReadNumber();
                if (count > 0) stream.Skip(1);
                ReadPairs(count);
                stream.SkipNumbers(3);
                break;
            case 5:
                stream.ReadNumber();
                stream.Skip(1);
                var pairs = (int)stream.ReadNumber();
                stream.Skip(1);
                ReadPairs(pairs);
                stream.ReadNumber();
                break;
            case 7:
                stream.ReadSizedBytes();
                break;
            case 8:
                stream.ReadNumber();
                stream.Skip(1);
                stream.SkipNumbers(2);
                stream.Skip(1);
                stream.ReadSizedBytes();
                break;
            case 9:
                stream.ReadNumber();
                stream.Skip(1);
                break;
            case 10:
                stream.ReadNumber();
                stream.Skip(1);
                stream.ReadNumber();
                break;
            default:
                throw OraConnectionException.NotOracle();
        }
    }

    private bool HandleRows(byte type, OraResult result)
    {
        switch (type)
        {
            case 6:
                // Início de um grupo de linhas.
                stream.Skip(1);
                stream.SkipNumbers(4);
                var length = (int)stream.ReadNumber();
                if (length > 0)
                {
                    stream.Skip(1);
                    sentColumns = stream.ReadRaw(length);
                }

                stream.ReadSizedBytes();
                return true;
            case 7:
                ReadRow(result);
                return true;
            case 16:
                stream.ReadBytes();
                result.Columns = ReadColumns();
                return true;
            case 21:
                stream.ReadNumber();
                sentColumns = stream.ReadRaw((result.Columns.Count + 7) / 8);
                return true;
            default:
                return false;
        }
    }

    private List<OraColumn> ReadColumns()
    {
        stream.ReadNumber();
        var count = (int)stream.ReadNumber();
        var columns = new List<OraColumn>(count);
        if (count > 0) stream.Skip(1);
        for (var i = 0; i < count; i++) columns.Add(ReadColumn());

        // Data da consulta e opções do cursor.
        stream.ReadSizedBytes();
        stream.SkipNumbers(4);
        stream.ReadSizedBytes();
        return columns;
    }

    private OraColumn ReadColumn()
    {
        const byte national = 2;
        var type = stream.ReadByte();
        stream.Skip(3);
        var size = stream.ReadNumber();
        stream.SkipNumbers(2);
        stream.ReadSizedBytes();
        stream.SkipNumbers(2);
        var form = stream.ReadByte();
        stream.ReadNumber();
        if (version >= OraCapabilities.Version12R2) stream.ReadNumber();
        stream.Skip(2);
        var name = stream.ReadSizedText();
        stream.ReadSizedBytes();
        stream.ReadSizedBytes();
        stream.SkipNumbers(2);
        return new OraColumn(name, type, size, form == national);
    }

    private void ReadRow(OraResult result)
    {
        var row = new object?[result.Columns.Count];
        for (var i = 0; i < row.Length; i++)
        {
            var isRepeated = sentColumns is { } sent && (sent[i / 8] & (1 << (i % 8))) == 0;
            row[i] = isRepeated ? result.Last[i] : ReadValue(result.Columns[i], result);
        }

        sentColumns = null;
        result.Last = row;
        result.Rows.Enqueue(row);
    }

    private object? ReadValue(OraColumn column, OraResult result)
    {
        var type = column.FetchType;
        if (column.Size == 0 && !IsLong(type) && type != OraType.UniversalRowId) return null;
        switch (type)
        {
            case OraType.RowId:
                if (stream.ReadByte() is 0 or 255) return null;
                var segment = stream.ReadNumber();
                var file = stream.ReadNumber();
                stream.Skip(1);
                return OraValues.FormatRowId(segment, file, stream.ReadNumber(), stream.ReadNumber());
            case OraType.UniversalRowId:
                return stream.ReadBytes() is null ? null : stream.ReadBytes() is { } address ? OraValues.ReadUniversalRowId(address) : null;
            case OraType.Cursor:
                stream.Skip(1);
                stream.ReadBytes();
                ReadColumns();
                cursorsToClose.Add((int)stream.ReadNumber());
                return "(cursor)";
            case OraType.BinaryFile:
                if (stream.ReadNumber() == 0) return null;
                stream.ReadBytes();
                return "(BFILE)";
            case OraType.Object:
                stream.ReadSizedBytes();
                stream.ReadSizedBytes();
                stream.ReadSizedBytes();
                stream.ReadNumber();
                var length = stream.ReadNumber();
                stream.ReadNumber();
                if (length == 0) return null;
                stream.ReadBytes();
                return "(objeto)";
        }

        var bytes = stream.ReadBytes(DatabaseSession.MaximumValueBytes, out var wasCut);
        if (wasCut) result.HasCutValue = true;
        if (IsLong(type)) stream.SkipNumbers(2);
        if (bytes is null) return null;
        return type switch
        {
            OraType.Varchar or OraType.Char or OraType.Long or OraType.LongVarchar => TextOf(column).GetString(bytes),
            OraType.Number or OraType.Integer => new LongNumber(OraValues.ReadNumber(bytes)),
            OraType.Date or OraType.Timestamp or OraType.TimestampZone or OraType.TimestampLocal => OraValues.ReadDate(bytes),
            OraType.IntervalYears => OraValues.ReadIntervalYears(bytes),
            OraType.IntervalDays => OraValues.ReadIntervalDays(bytes),
            OraType.BinaryFloat => OraValues.ReadFloat(bytes),
            OraType.BinaryDouble => OraValues.ReadDouble(bytes),
            OraType.Boolean => bytes[bytes.Length - 1] == 1 ? "true" : "false",
            _ => bytes,
        };
    }

    private Encoding TextOf(OraColumn column)
    {
        const int utf16 = 2000;
        return column.IsNational && nationalCharset == utf16 ? Encoding.BigEndianUnicode : OraStream.Encoding;
    }

    private void EndExecute(OraResult result, bool isQuery)
    {
        if (lastCursor != 0) result.Cursor = lastCursor;
        if (!isQuery) return;
        result.HasMore = failure is null;
        if (failure?.Number == NoDataFound) failure = null;
    }

    private byte[] ReadPassword()
    {
        if (options.Password is not { Length: > 0 } password) return [];

        var characters = new char[password.Length];
        var pointer = IntPtr.Zero;
        try
        {
            pointer = Marshal.SecureStringToGlobalAllocUnicode(password);
            Marshal.Copy(pointer, characters, 0, characters.Length);
            return OraStream.Encoding.GetBytes(characters);
        }
        finally
        {
            Array.Clear(characters, 0, characters.Length);
            if (pointer != IntPtr.Zero) Marshal.ZeroFreeGlobalAllocUnicode(pointer);
        }
    }

    /// <summary>Um dos pares de nome e valor do login.</summary>
    private sealed class LoginValue(string name, string value, int flags = 0)
    {
        public string Name { get; } = name;

        public string Value { get; } = value;

        public int Flags { get; } = flags;
    }
}
