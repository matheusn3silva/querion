using System;
using System.Data.Common;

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

    /// <summary>Calcula a linha a partir do comando enviado.</summary>
    public void Locate(byte[] sql)
    {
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

    /// <summary>O servidor só aceita a criptografia própria da Oracle, que o programa não tem.</summary>
    RequiresNativeEncryption,

    /// <summary>O servidor pede um tipo de login que o programa não tem.</summary>
    UnsupportedLogin,

    /// <summary>O servidor não provou que conhece a senha.</summary>
    WrongProof,

    /// <summary>O servidor é antigo demais.</summary>
    OldServer,

    /// <summary>O ouvinte recusou, por exemplo por não conhecer o serviço.</summary>
    Refused,

    /// <summary>O nome do serviço tem caracteres que mudariam o pedido de conexão.</summary>
    InvalidService,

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
