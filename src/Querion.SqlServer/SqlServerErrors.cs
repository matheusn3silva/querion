using System;
using System.ComponentModel;
using System.Data.SqlClient;
using Querion.Core;

namespace Querion.SqlServer;

/// <summary>Explica em português os erros mais comuns do SQL Server.</summary>
internal static class SqlServerErrors
{
    public static DatabaseError Describe(Exception error)
    {
        if (error is not SqlException sql) return new DatabaseError("Não foi possível concluir a operação.", error.Message);

        var native = (sql.InnerException as Win32Exception)?.NativeErrorCode ?? 0;
        if (IsUntrustedCertificate(sql.Number) || IsUntrustedCertificate(native))
        {
            return new DatabaseError(
                "Não foi possível confirmar a identidade deste servidor", sql.Message, kind: DatabaseErrorKind.UntrustedCertificate);
        }

        // Classe 20 ou maior encerra a conexão, e a linha não se refere ao script.
        int? line = sql.LineNumber > 0 && sql.Class < 20 ? sql.LineNumber : null;
        return new DatabaseError(Explain(sql.Number, native), sql.Message, line);
    }

    /// <summary>Códigos do Windows para certificado que não passou na validação.</summary>
    private static bool IsUntrustedCertificate(int code) => unchecked((uint)code) switch
    {
        0x80090322 => true, // o nome no certificado é outro
        0x80090325 => true, // emitido por autoridade desconhecida
        0x80090327 => true, // certificado desconhecido
        0x80090328 => true, // vencido
        0x800B0101 => true, // fora da validade
        0x800B0109 => true, // raiz não confiável
        0x800B010A => true, // cadeia incompleta
        0x800B010F => true, // o nome no certificado é outro
        _ => false,
    };

    private static string Explain(int number, int native)
    {
        // Sem algoritmo de criptografia em comum: servidor antigo, só com TLS 1.0.
        if (unchecked((uint)number) is 0x80090331 || unchecked((uint)native) is 0x80090331)
        {
            return "Este servidor só aceita uma criptografia antiga, que este Windows não usa mais.";
        }

        return number switch
        {
            -2 => "O servidor demorou demais para responder.",
            -1 or 2 or 53 or 1225 or 10060 or 10061 or 11001 =>
                "Não foi possível encontrar o servidor. Confira o nome, a rede e se o SQL Server aceita conexões remotas.",
            20 => "Este servidor não aceita conexão criptografada, e o Querion não conecta sem ela.",
            64 or 121 or 233 or 10053 or 10054 => "A conexão com o servidor caiu. Execute de novo para reconectar.",
            4060 => "Este usuário não consegue abrir o banco informado, ou o banco não existe.",
            18456 => "Usuário ou senha incorretos.",
            18452 => "O servidor não reconheceu esta conta do Windows.",
            18470 => "Este usuário está desativado no servidor.",
            18486 => "Este usuário está bloqueado no servidor.",
            18487 or 18488 => "A senha deste usuário venceu e precisa ser trocada.",
            102 or 105 or 156 or 170 or 319 => "O comando tem um erro de escrita.",
            207 => "Uma das colunas não existe.",
            208 => "A tabela não existe neste banco, ou o nome está errado.",
            209 => "Uma coluna existe em mais de uma tabela. Indique de qual tabela ela é.",
            229 or 230 => "Este usuário não tem permissão para ler estes dados.",
            245 or 8114 => "Um valor não pôde ser convertido para o tipo esperado.",
            1205 => "O servidor interrompeu a consulta por causa de um bloqueio com outra sessão. Tente de novo.",
            8134 => "A consulta tentou dividir por zero.",
            _ => "O SQL Server informou um erro.",
        };
    }
}
