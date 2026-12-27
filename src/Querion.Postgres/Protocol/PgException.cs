using System;
using System.Collections.Generic;
using System.Data.Common;

namespace Querion.Postgres.Protocol;

/// <summary>Erro informado pelo servidor.</summary>
internal sealed class PgException : DbException
{
    public PgException(IReadOnlyDictionary<char, string> fields)
        : base(Get(fields, 'M') ?? "")
    {
        // V é a gravidade sem tradução, que existe desde a versão 9.6.
        Severity = Get(fields, 'V') ?? Get(fields, 'S') ?? "";
        Code = Get(fields, 'C') ?? "";
        Detail = Get(fields, 'D');
        Hint = Get(fields, 'H');
        Where = Get(fields, 'W');
        Column = Get(fields, 'c');
        Constraint = Get(fields, 'n');
        Position = int.TryParse(Get(fields, 'P'), out var position) ? position : null;
    }

    public string Severity { get; }

    /// <summary>Código de cinco letras, igual em qualquer idioma do servidor.</summary>
    public string Code { get; }

    public string? Detail { get; }

    public string? Hint { get; }

    /// <summary>Onde aconteceu, dentro de uma função.</summary>
    public string? Where { get; }

    public string? Column { get; }

    public string? Constraint { get; }

    /// <summary>Caractere do comando em que está o erro, contando de 1.</summary>
    public int? Position { get; }

    /// <summary>Linha do comando em que está o erro, contando de 1. Sem posição, é a primeira.</summary>
    public int Line { get; private set; } = 1;

    /// <summary>O servidor encerrou a conexão.</summary>
    public bool IsFatal => Severity is "FATAL" or "PANIC";

    /// <summary>Calcula a linha a partir do comando enviado.</summary>
    public void Locate(string sql)
    {
        if (Position is not { } position) return;
        var line = 1;
        for (int i = 0, character = 1; i < sql.Length && character < position; i++, character++)
        {
            if (sql[i] == '\n') line++;

            // O servidor conta caracteres. Um emoji ocupa duas posições no texto do .NET.
            if (char.IsHighSurrogate(sql[i]) && i + 1 < sql.Length && char.IsLowSurrogate(sql[i + 1])) i++;
        }

        Line = line;
    }

    private static string? Get(IReadOnlyDictionary<char, string> fields, char key) => fields.TryGetValue(key, out var value) ? value : null;
}

internal enum PgProblem
{
    /// <summary>A identidade do servidor não pôde ser confirmada.</summary>
    UntrustedCertificate,

    /// <summary>O servidor não tem criptografia.</summary>
    Unencrypted,

    /// <summary>O servidor pede a senha aberta, e a conexão não tem criptografia.</summary>
    ExposedPassword,

    /// <summary>O servidor pede um tipo de login que o programa não tem.</summary>
    UnsupportedLogin,

    /// <summary>O servidor não provou que conhece a senha.</summary>
    WrongProof,

    /// <summary>A resposta não é a de um PostgreSQL.</summary>
    NotPostgres,

    /// <summary>O texto tem um caractere que encerraria o comando no meio.</summary>
    NullCharacter,
}

/// <summary>Erro percebido pelo programa, e não informado pelo servidor.</summary>
internal sealed class PgConnectionException(PgProblem problem, string message) : Exception(message)
{
    public PgProblem Problem { get; } = problem;
}
