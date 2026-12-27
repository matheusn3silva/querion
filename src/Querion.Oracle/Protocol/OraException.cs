using System;
using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Querion.Oracle.Protocol;

/// <summary>Erro informado pelo servidor.</summary>
internal sealed class OraException(int number, string message, int offset) : DbException(message)
{
    /// <summary>Número do erro, como 942 em ORA-00942.</summary>
    public int Number { get; } = number;

    /// <summary>Byte do comando em que está o erro, contando de zero.</summary>
    public int Offset { get; } = offset;

    /// <summary>Linha do comando em que está o erro, contando de 1.</summary>
    public int Line { get; private set; } = 1;

    /// <summary>O servidor encerrou a sessão, por exemplo por tempo parado ou a pedido do administrador.</summary>
    public bool EndsSession => Number is 28 or 1012 or 1041 or 1089 or 1090 or 1092 or 2396 or 2399 or 3113 or 3114 or 3135;

    /// <summary>Calcula a linha a partir do comando enviado.</summary>
    public void Locate(byte[] sql)
    {
        // Em um bloco de PL/SQL, a linha vem na mensagem. A que tem um nome entre aspas é do código de uma procedure.
        var match = Regex.Match(Message, @"^ORA-(?:06550|06512):[^""\d\n]*(\d+)", RegexOptions.Multiline);
        if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var line))
        {
            Line = line;
            return;
        }

        for (var i = 0; i < Offset && i < sql.Length; i++)
        {
            if (sql[i] == '\n') Line++;
        }
    }
}

internal enum OraProblem
{
    /// <summary>A identidade do servidor não pôde ser confirmada.</summary>
    UntrustedCertificate,

    /// <summary>A conexão não tem criptografia.</summary>
    Unencrypted,

    /// <summary>A conexão tem criptografia, mas com uma chave curta demais.</summary>
    WeakEncryption,

    /// <summary>O servidor exige um tipo de criptografia que o programa não tem.</summary>
    IncompatibleEncryption,

    /// <summary>O servidor pede um tipo de login que o programa não tem.</summary>
    UnsupportedLogin,

    /// <summary>O servidor não provou que conhece a senha.</summary>
    WrongProof,

    /// <summary>O servidor é antigo demais.</summary>
    OldServer,

    /// <summary>O ouvinte recusou, por exemplo por não conhecer o serviço.</summary>
    Refused,

    /// <summary>O nome do serviço não foi informado.</summary>
    MissingService,

    /// <summary>O nome do serviço tem caracteres que mudariam o pedido de conexão.</summary>
    InvalidService,

    /// <summary>O servidor desligou sem responder nada.</summary>
    NoAnswer,

    /// <summary>A resposta não é a de um Oracle.</summary>
    NotOracle,
}

/// <summary>Erro percebido pelo programa, ou pelo ouvinte antes do login.</summary>
internal sealed class OraConnectionException(OraProblem problem, string message, int number = 0) : Exception(message)
{
    public OraProblem Problem { get; } = problem;

    /// <summary>Número do erro do ouvinte, como 12514, ou zero.</summary>
    public int Number { get; } = number;

    public static OraConnectionException NotOracle() => new(OraProblem.NotOracle, "A resposta do servidor não segue o protocolo da Oracle.");
}
