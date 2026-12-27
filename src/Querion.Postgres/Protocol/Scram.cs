using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Querion.Postgres.Protocol;

/// <summary>
/// Login SCRAM-SHA-256 (RFC 5802 e RFC 7677): prova que o usuário sabe a senha sem enviá-la, e confere que o servidor
/// também a conhece.
/// </summary>
internal sealed class Scram
{
    public const string Mechanism = "SCRAM-SHA-256";

    /// <summary>O padrão é 4.096. O limite impede que um servidor falso trave o programa em uma conta sem fim.</summary>
    private const int MaximumRounds = 10_000_000;

    private readonly byte[] password;
    private readonly string nonce;
    private readonly string user;
    private byte[]? signature;

    /// <param name="password">Senha em UTF-8. É apagada depois de usada.</param>
    /// <param name="nonce">Só para testes. O normal é um valor sorteado.</param>
    /// <param name="user">O PostgreSQL ignora: o usuário já foi informado na abertura.</param>
    public Scram(byte[] password, string? nonce = null, string user = "")
    {
        this.password = password;
        this.nonce = nonce ?? CreateNonce();
        this.user = user;
    }

    /// <summary>O servidor provou que conhece a senha.</summary>
    public bool IsVerified { get; private set; }

    /// <summary>Primeira mensagem. O "n" diz que o programa não amarra o login ao certificado.</summary>
    public string FirstMessage => "n,," + FirstMessageBare;

    private string FirstMessageBare => $"n={user},r={nonce}";

    /// <summary>Resposta ao desafio do servidor.</summary>
    public string Answer(string challenge)
    {
        string? fullNonce = null;
        string? salt = null;
        var rounds = 0;
        foreach (var part in challenge.Split(','))
        {
            if (part.StartsWith("r=", StringComparison.Ordinal)) fullNonce = part.Substring(2);
            else if (part.StartsWith("s=", StringComparison.Ordinal)) salt = part.Substring(2);
            else if (part.StartsWith("i=", StringComparison.Ordinal)) int.TryParse(part.Substring(2), NumberStyles.None, CultureInfo.InvariantCulture, out rounds);
        }

        // O valor sorteado aqui precisa voltar, com o do servidor no fim. Senão, pode ser uma resposta antiga repetida.
        if (fullNonce is null || salt is null || rounds is < 1 or > MaximumRounds
            || fullNonce.Length <= nonce.Length || !fullNonce.StartsWith(nonce, StringComparison.Ordinal))
        {
            throw new PgConnectionException(PgProblem.WrongProof, "O servidor enviou um desafio de login inválido.");
        }

        byte[] salted;
        try
        {
            salted = Stretch(password, Convert.FromBase64String(salt), rounds);
        }
        catch (FormatException)
        {
            throw new PgConnectionException(PgProblem.WrongProof, "O servidor enviou um desafio de login inválido.");
        }
        finally
        {
            Array.Clear(password, 0, password.Length);
        }

        var final = "c=biws,r=" + fullNonce;
        var conversation = $"{FirstMessageBare},{challenge},{final}";
        var clientKey = Sign(salted, "Client Key");
        byte[] storedKey;
        using (var hash = SHA256.Create()) storedKey = hash.ComputeHash(clientKey);
        var proof = Sign(storedKey, conversation);
        for (var i = 0; i < proof.Length; i++) proof[i] ^= clientKey[i];
        signature = Sign(Sign(salted, "Server Key"), conversation);
        Array.Clear(salted, 0, salted.Length);
        Array.Clear(clientKey, 0, clientKey.Length);
        return $"{final},p={Convert.ToBase64String(proof)}";
    }

    /// <summary>Confere a prova do servidor.</summary>
    public void Verify(string message)
    {
        if (signature is null || message != "v=" + Convert.ToBase64String(signature))
        {
            throw new PgConnectionException(PgProblem.WrongProof, "O servidor não provou que conhece a senha.");
        }

        IsVerified = true;
    }

    /// <summary>PBKDF2 com SHA-256. O do .NET 4.6.2 só tem SHA-1.</summary>
    private static byte[] Stretch(byte[] key, byte[] salt, int rounds)
    {
        using var hmac = new HMACSHA256(key);
        var block = new byte[salt.Length + 4];
        salt.CopyTo(block, 0);
        block[block.Length - 1] = 1;
        var step = hmac.ComputeHash(block);
        var result = (byte[])step.Clone();
        for (var i = 1; i < rounds; i++)
        {
            step = hmac.ComputeHash(step);
            for (var j = 0; j < result.Length; j++) result[j] ^= step[j];
        }

        return result;
    }

    private static byte[] Sign(byte[] key, string text)
    {
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(text));
    }

    private static string CreateNonce()
    {
        var bytes = new byte[18];
        using var random = RandomNumberGenerator.Create();
        random.GetBytes(bytes);
        return Convert.ToBase64String(bytes);
    }
}
