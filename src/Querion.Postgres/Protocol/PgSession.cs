using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Querion.Core.Sql;
using Querion.Postgres.Sql;

namespace Querion.Postgres.Protocol;

/// <summary>O que os comandos do usuário podem fazer agora.</summary>
internal enum PgGuard
{
    /// <summary>Só ler. Cada comando roda em uma transação somente leitura, e o servidor recusa qualquer alteração.</summary>
    ReadOnly,

    /// <summary>Alterar, dentro da transação do programa.</summary>
    Change,

    /// <summary>Só ler, dentro da transação que espera a confirmação. O que o comando fizer é desfeito em seguida.</summary>
    Check,

    /// <summary>Sem transação: o comando vale na hora. Só para o que o usuário autorizou sabendo que não tem volta.</summary>
    Immediate,
}

/// <summary>Uma sessão no servidor: login, envio de comandos, cancelamento e situação da transação.</summary>
internal sealed class PgSession : IDisposable
{
    private const int ProtocolVersion = 3 << 16;
    private const int CancelCode = 80877102;

    /// <summary>Nenhuma transação aberta, na resposta do servidor.</summary>
    private const char Idle = 'I';

    /// <summary>Transação aberta e saudável.</summary>
    private const char InTransaction = 'T';

    private const string UndoCheck = "ROLLBACK TO SAVEPOINT querion_confere; RELEASE SAVEPOINT querion_confere";

    private static readonly TimeSpan OpenLimit = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan CancelLimit = TimeSpan.FromSeconds(5);

    private readonly object gate = new();
    private readonly PgSocket socket;
    private readonly Action<string> onMessage;
    private Task cancelling = Task.CompletedTask;
    private volatile bool isOpen = true;
    private bool isBusy;
    private char status = Idle;
    private int processId;
    private int cancelKey;

    /// <summary>
    /// A barra invertida é um caractere comum em '...'. O leitor de SQL do programa conta com isto. É o padrão do
    /// servidor desde a versão 9.1, mas ele e o usuário podem mudar.
    /// </summary>
    private bool hasStandardTexts = true;

    /// <summary>Proteção usada no último comando do usuário.</summary>
    private PgGuard applied;

    private PgSession(PgSocket socket, PgOptions options, Action<string> onMessage)
    {
        this.socket = socket;
        this.onMessage = onMessage;
        Options = options;
        Stream = new PgStream(socket.Stream);
    }

    public PgOptions Options { get; }

    public PgStream Stream { get; }

    public PgGuard Guard { get; set; }

    public bool IsOpen => isOpen;

    public bool IsEncrypted => socket.IsEncrypted;

    public bool HasTransaction => status != Idle;

    /// <summary>Houve um erro, e o servidor só aceita desfazer.</summary>
    public bool IsTransactionBroken => status is not (Idle or InTransaction);

    /// <summary>Muda a cada transação, para perceber se ela foi trocada por outra.</summary>
    public long TransactionNumber { get; private set; }

    public static async Task<PgSession> OpenAsync(PgOptions options, Action<string> onMessage, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(OpenLimit);
        PgSocket? socket = null;
        try
        {
            socket = await PgSocket.OpenAsync(options, limit.Token).ConfigureAwait(false);
            using var registration = limit.Token.Register(socket.Dispose);
            var session = new PgSession(socket, options, onMessage);
            await session.LogInAsync().ConfigureAwait(false);
            limit.Token.ThrowIfCancellationRequested();
            return session;
        }
        catch (Exception) when (limit.IsCancellationRequested)
        {
            socket?.Dispose();
            token.ThrowIfCancellationRequested();
            throw new TimeoutException("O servidor não respondeu em 15 segundos.");
        }
        catch (Exception)
        {
            socket?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Envia comandos do próprio programa, como BEGIN e COMMIT, e espera terminarem. Aceita vários de uma vez.
    /// </summary>
    /// <returns>A resposta do último, como "COMMIT".</returns>
    public async Task<string> ExecuteAsync(string sql, CancellationToken token = default)
    {
        // Estes comandos são imediatos. Se não voltam a tempo, é a rede, e só resta abandonar a conexão.
        using var registration = token.Register(Abort);
        await WaitUntilFreeAsync().ConfigureAwait(false);
        PgException? failure = null;
        var tag = "";
        try
        {
            Stream.Begin('Q').Write(sql).End();
            await Stream.FlushAsync().ConfigureAwait(false);
            while (true)
            {
                var header = await Stream.ReadHeaderAsync().ConfigureAwait(false);
                var body = new PgBody(await Stream.ReadAsync(header.Length).ConfigureAwait(false));
                switch (header.Type)
                {
                    case 'C':
                        tag = body.ReadText();
                        break;
                    case 'E':
                        failure ??= new PgException(body.ReadFields());
                        break;
                    case 'Z':
                        EndExchange(body);
                        return failure is null ? tag : throw failure;
                    default:
                        Handle(header.Type, body);
                        break;
                }
            }
        }
        catch (Exception error) when (error is not PgException)
        {
            Abort();
            if (failure is not null) throw failure;
            throw;
        }
    }

    /// <summary>
    /// Envia um comando do usuário, cercado pela proteção de <see cref="Guard"/>, em uma ida só à rede.
    /// </summary>
    /// <remarks>
    /// Usa o protocolo estendido, em que o servidor recusa dois comandos no mesmo envio. Se um comando do começo
    /// falhar, o servidor ignora os seguintes, então o do usuário nunca roda sem a proteção.
    /// </remarks>
    /// <returns>Quantos comandos de proteção vêm antes da resposta do usuário.</returns>
    public async Task<int> SendAsync(string sql)
    {
        await WaitUntilFreeAsync().ConfigureAwait(false);
        string[] before = [];
        string[] after = [];

        // Entre os comandos sem volta pode haver um SELECT. Ele continua sem poder alterar nada.
        applied = Guard == PgGuard.Immediate && !ChangesStructure(sql) ? PgGuard.ReadOnly : Guard;
        switch (applied)
        {
            case PgGuard.ReadOnly when status == Idle:
                before = ["BEGIN READ ONLY"];
                after = ["COMMIT"];
                break;
            case PgGuard.Check when status == InTransaction:
                before = ["SAVEPOINT querion_confere", "SET LOCAL transaction_read_only = on"];
                after = ["ROLLBACK TO SAVEPOINT querion_confere", "RELEASE SAVEPOINT querion_confere"];
                break;
            case PgGuard.Change when status == InTransaction:
            case PgGuard.Immediate when status == Idle:
                break;
            default:
                lock (gate) isBusy = false;
                throw new InvalidOperationException("A transação não está na situação esperada. O comando não foi enviado.");
        }

        // Fora de uma transação, o servidor aceitaria só um comando por envio. Ver UseStandardTextsAsync.
        if (!hasStandardTexts && applied != PgGuard.Immediate) before = [.. before, "SET LOCAL standard_conforming_strings = on"];
        try
        {
            foreach (var command in before) Write(command, isUserCommand: false);
            Write(sql, isUserCommand: true);
            foreach (var command in after) Write(command, isUserCommand: false);
            Stream.Begin('S').End();
        }
        catch (PgConnectionException)
        {
            // O texto tem um caractere inválido. Nada foi enviado, e a conexão continua boa.
            Stream.Discard();
            lock (gate) isBusy = false;
            throw;
        }

        try
        {
            await Stream.FlushAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            Abort();
            throw;
        }

        return before.Length;
    }

    /// <summary>O servidor terminou de responder ao último envio.</summary>
    public void EndExchange(PgBody ready)
    {
        SetStatus((char)ready.ReadBytes(1)[0]);
        lock (gate) isBusy = false;
    }

    /// <summary>Depois de um comando do usuário, encerra a transação de leitura ou volta ao ponto salvo.</summary>
    public async Task RestoreAsync(bool hasFailed)
    {
        if (applied == PgGuard.ReadOnly && status != Idle) await ExecuteAsync("ROLLBACK").ConfigureAwait(false);
        if (applied == PgGuard.Check && hasFailed) await ExecuteAsync(UndoCheck).ConfigureAwait(false);
    }

    /// <summary>Garante a barra invertida como caractere comum antes de um comando que não aceita transação.</summary>
    public Task UseStandardTextsAsync(CancellationToken token) =>
        hasStandardTexts ? Task.CompletedTask : ExecuteAsync("SET standard_conforming_strings = on", token);

    /// <summary>O usuário rodou um comando que troca de transação. O classificador recusa todos, então é um engano dele.</summary>
    public void NoticeTransactionCommand() => TransactionNumber++;

    /// <summary>Mensagens que podem chegar a qualquer momento.</summary>
    public void Handle(char type, PgBody body)
    {
        switch (type)
        {
            case 'N':
                onMessage(body.ReadFields().TryGetValue('M', out var message) ? message : "");
                break;
            case 'S':
                SetParameter(body.ReadText(), body.ReadText());
                break;
            case 'K':
                processId = body.ReadInt32();
                cancelKey = body.ReadInt32();
                break;
            case 'G' or 'W':
                // O servidor espera dados de um COPY. O dialeto recusa COPY, então não há o que enviar.
                throw new PgConnectionException(PgProblem.NotPostgres, "O servidor pediu dados que o programa não tem.");
        }
    }

    /// <summary>
    /// Pede ao servidor para cancelar o comando em andamento, por outra conexão, como o protocolo exige.
    /// </summary>
    public void RequestCancel()
    {
        lock (gate)
        {
            if (isBusy && isOpen && cancelling.IsCompleted) cancelling = Task.Run(SendCancelAsync);
        }
    }

    /// <summary>Fecha sem avisar o servidor, que desfaz o que estiver aberto.</summary>
    public void Abort()
    {
        isOpen = false;
        socket.Dispose();
    }

    public void Dispose()
    {
        bool canSayGoodbye;
        lock (gate)
        {
            canSayGoodbye = isOpen && !isBusy;
            isBusy = true;
        }

        isOpen = false;
        if (canSayGoodbye)
        {
            try
            {
                Stream.Begin('X').End();
                Stream.FlushAsync().Wait(TimeSpan.FromMilliseconds(500));
            }
            catch (Exception)
            {
                // Era só uma despedida.
            }
        }

        socket.Dispose();
    }

    /// <summary>Um pedido de cancelamento atrasado atingiria o próximo comando. Por isso, espera ele chegar.</summary>
    private async Task WaitUntilFreeAsync()
    {
        Task previous;
        lock (gate) previous = cancelling;
        await previous.ConfigureAwait(false);
        lock (gate)
        {
            if (!isOpen) throw new EndOfStreamException("A conexão está fechada.");
            if (isBusy) throw new InvalidOperationException("A conexão já está executando um comando.");
            isBusy = true;
        }
    }

    private void Write(string sql, bool isUserCommand)
    {
        Stream.Begin('P').Write("").Write(sql).WriteShort(0).End();
        Stream.Begin('B').Write("").Write("").WriteShort(0).WriteShort(0).WriteShort(0).End();
        if (isUserCommand) Stream.Begin('D').Write([(byte)'P']).Write("").End();
        Stream.Begin('E').Write("").Write(0).End();
    }

    private static bool ChangesStructure(string sql)
    {
        foreach (var statement in PostgresClassifier.Classify(sql))
        {
            if (statement.Kind is not (SqlStatementKind.Structure or SqlStatementKind.Permanent)) return false;
        }

        return true;
    }

    private void SetStatus(char value)
    {
        if (status == Idle && value != Idle) TransactionNumber++;
        status = value;
    }

    private void SetParameter(string name, string value)
    {
        if (name == "standard_conforming_strings") hasStandardTexts = value == "on";
    }

    private async Task LogInAsync()
    {
        lock (gate) isBusy = true;
        Stream.Begin().Write(ProtocolVersion)
            .Write("user").Write(Options.User)
            .Write("database").Write(Options.Database)
            .Write("application_name").Write("Querion")
            .Write("client_encoding").Write("UTF8")
            .Write("DateStyle").Write("ISO")
            .Write("").End();
        await Stream.FlushAsync().ConfigureAwait(false);

        Scram? scram = null;
        while (true)
        {
            var header = await Stream.ReadHeaderAsync().ConfigureAwait(false);
            var body = new PgBody(await Stream.ReadAsync(header.Length).ConfigureAwait(false));
            switch (header.Type)
            {
                case 'E':
                    throw new PgException(body.ReadFields());
                case 'R':
                    scram = await AuthenticateAsync(body, scram).ConfigureAwait(false);
                    break;
                case 'Z':
                    EndExchange(body);
                    return;
                default:
                    Handle(header.Type, body);
                    break;
            }
        }
    }

    private async Task<Scram?> AuthenticateAsync(PgBody request, Scram? scram)
    {
        const int accepted = 0;
        const int openPassword = 3;
        const int md5 = 5;
        const int sasl = 10;
        const int saslContinue = 11;
        const int saslFinal = 12;
        switch (request.ReadInt32())
        {
            case accepted when scram is { IsVerified: false }:
                throw new PgConnectionException(PgProblem.WrongProof, "O servidor aceitou o login sem provar que conhece a senha.");
            case accepted:
                return scram;
            case openPassword when !socket.IsEncrypted && !socket.IsLocal:
                throw new PgConnectionException(PgProblem.ExposedPassword, "O servidor pediu a senha aberta (password), sem criptografia.");
            case openPassword:
                var plain = ReadPassword(normalizes: false);
                await AnswerAsync(plain, endsWithZero: true).ConfigureAwait(false);
                Array.Clear(plain, 0, plain.Length);
                return scram;
            case md5:
                await AnswerAsync(HashWithMd5(request.ReadBytes(4)), endsWithZero: true).ConfigureAwait(false);
                return scram;
            case sasl:
                var isKnown = false;
                for (var name = request.ReadText(); name.Length > 0; name = request.ReadText()) isKnown |= name == Scram.Mechanism;
                if (!isKnown) goto default;
                scram = new Scram(ReadPassword(normalizes: true));
                var first = PgStream.Encoding.GetBytes(scram.FirstMessage);
                Stream.Begin('p').Write(Scram.Mechanism).Write(first.Length).Write(first).End();
                await Stream.FlushAsync().ConfigureAwait(false);
                return scram;
            case saslContinue when scram is not null:
                var answer = scram.Answer(PgStream.Encoding.GetString(request.ReadRest()));
                await AnswerAsync(PgStream.Encoding.GetBytes(answer), endsWithZero: false).ConfigureAwait(false);
                return scram;
            case saslFinal when scram is not null:
                scram.Verify(PgStream.Encoding.GetString(request.ReadRest()));
                return scram;
            default:
                throw new PgConnectionException(PgProblem.UnsupportedLogin, "O servidor pediu um login que não é por senha (GSSAPI, SSPI ou outro).");
        }
    }

    private Task AnswerAsync(byte[] answer, bool endsWithZero)
    {
        Stream.Begin('p').Write(answer);
        if (endsWithZero) Stream.Write([0]);
        Stream.End();
        return Stream.FlushAsync();
    }

    /// <summary>Formato definido pelo protocolo: "md5" e o resumo de (resumo de senha e usuário) e sal.</summary>
    private byte[] HashWithMd5(byte[] salt)
    {
        var password = ReadPassword(normalizes: false);
        try
        {
            var inner = Hash(password, PgStream.Encoding.GetBytes(Options.User));
            return PgStream.Encoding.GetBytes("md5" + Hash(PgStream.Encoding.GetBytes(inner), salt));
        }
        finally
        {
            Array.Clear(password, 0, password.Length);
        }

        static string Hash(byte[] first, byte[] second)
        {
            using var md5 = MD5.Create();
            var all = new byte[first.Length + second.Length];
            first.CopyTo(all, 0);
            second.CopyTo(all, first.Length);
            var text = new StringBuilder(32);
            foreach (var value in md5.ComputeHash(all)) text.Append(value.ToString("x2"));
            Array.Clear(all, 0, all.Length);
            return text.ToString();
        }
    }

    /// <param name="normalizes">O SCRAM iguala formas diferentes de escrever o mesmo acento.</param>
    private byte[] ReadPassword(bool normalizes)
    {
        if (Options.Password is not { Length: > 0 } password) return [];

        var characters = new char[password.Length];
        var pointer = IntPtr.Zero;
        try
        {
            pointer = Marshal.SecureStringToGlobalAllocUnicode(password);
            Marshal.Copy(pointer, characters, 0, characters.Length);
            return normalizes && Array.Exists(characters, c => c > 127)
                ? PgStream.Encoding.GetBytes(new string(characters).Normalize(NormalizationForm.FormKC))
                : PgStream.Encoding.GetBytes(characters);
        }
        finally
        {
            Array.Clear(characters, 0, characters.Length);
            if (pointer != IntPtr.Zero) Marshal.ZeroFreeGlobalAllocUnicode(pointer);
        }
    }

    private async Task SendCancelAsync()
    {
        try
        {
            using var limit = new CancellationTokenSource(CancelLimit);
            using var other = await PgSocket.OpenAsync(socket.Address, Options, limit.Token).ConfigureAwait(false);
            using var registration = limit.Token.Register(other.Dispose);
            var message = new PgStream(other.Stream);
            message.Begin().Write(CancelCode).Write(processId).Write(cancelKey).End();
            await message.FlushAsync().ConfigureAwait(false);

            // O servidor não responde: ele fecha esta conexão depois de repassar o pedido.
            await other.Stream.ReadAsync(new byte[1], 0, 1).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Sem o cancelamento, a tela é liberada do mesmo jeito: a conexão é abandonada.
        }
    }
}
