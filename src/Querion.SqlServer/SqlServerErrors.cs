using System;
using System.ComponentModel;
using System.Data.SqlClient;
using System.Linq;
using Querion.Core;

namespace Querion.SqlServer;

/// <summary>Explica em português os erros mais comuns do SQL Server.</summary>
internal static class SqlServerErrors
{
    /// <summary>Marca, em Exception.Data, um erro que aconteceu ao abrir a conexão.</summary>
    public const string Opening = "Querion.Abrindo";

    public static DatabaseError Describe(Exception error, string? database)
    {
        if (error is not SqlException sql)
        {
            return new DatabaseError("Não foi possível concluir a operação", "Tente de novo.", error.Message);
        }

        var native = (sql.InnerException as Win32Exception)?.NativeErrorCode ?? 0;
        if (IsUntrustedCertificate(sql.Number) || IsUntrustedCertificate(native))
        {
            return new DatabaseError(
                "Não foi possível confirmar a identidade deste servidor",
                "Isso é comum em servidores internos, que usam um certificado próprio. Mas também pode ser outro computador se "
                    + "passando por ele. Continue só se você confia nesta rede.",
                sql.Message,
                kind: DatabaseErrorKind.UntrustedCertificate);
        }

        // Classe 20 ou maior encerra a conexão, e a linha não se refere ao script.
        var isInScript = sql.LineNumber > 0 && sql.Class is > 10 and < 20;
        var (title, advice) = Explain(sql, native, database);
        return new DatabaseError(
            title,
            advice,
            FormatOriginal(sql),
            isInScript ? sql.LineNumber : null,
            sql.Errors.Cast<SqlError>().Any(e => IsTransactionRefused(e.Number)) ? DatabaseErrorKind.RefusesTransaction : DatabaseErrorKind.Other,
            string.IsNullOrEmpty(sql.Procedure) ? null : sql.Procedure);
    }

    /// <summary>O comando só roda fora de uma transação.</summary>
    private static bool IsTransactionRefused(int number) => number is 226 or 574 or 3021 or 12331 or 15002;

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

    private static string FormatOriginal(SqlException error) => string.Join(
        Environment.NewLine,
        error.Errors.Cast<SqlError>().Select(e => e.Class is > 10 and < 20
            ? $"Msg {e.Number}, nível {e.Class}, linha {e.LineNumber}{(string.IsNullOrEmpty(e.Procedure) ? "" : ", em " + e.Procedure)}{Environment.NewLine}{e.Message}"
            : e.Message));

    private static Explanation Explain(SqlException error, int native, string? database)
    {
        // Sem algoritmo de criptografia em comum: servidor antigo, só com TLS 1.0.
        if (unchecked((uint)error.Number) is 0x80090331 || unchecked((uint)native) is 0x80090331)
        {
            return new(
                "Este servidor só aceita uma criptografia antiga",
                "Este Windows não usa mais essa versão. Peça ao responsável pelo servidor para ativar o TLS 1.2.");
        }

        // O servidor fechou a conexão sem informar o motivo. É o que acontece quando ele exige o modo Strict (TDS 8.0).
        if (error.Number is 233 or 10053 or 10054 && error.Data.Contains(Opening))
        {
            return new(
                "O servidor encerrou a conexão antes do login",
                "Ele pode exigir a criptografia “Strict”, que o Querion ainda não tem, ou só aceitar uma antiga, que este Windows "
                    + "não usa mais. Se antes funcionava, tente de novo. Senão, fale com o responsável pelo servidor.");
        }

        var name = FindQuotedName(error.Message);
        return error.Number switch
        {
            -2 => new("O servidor demorou demais para responder", "Confira a rede e tente de novo."),
            -1 or 2 or 53 or 1225 or 10060 or 10061 or 11001 => new(
                "Não foi possível encontrar o servidor", "Confira o nome, a rede e se o SQL Server aceita conexões remotas."),
            20 => new("Este servidor não aceita conexão criptografada", "O Querion não conecta sem criptografia, para proteger a senha e os dados."),
            64 or 121 or 233 or 10053 or 10054 => new("A conexão com o servidor caiu", "Execute de novo para reconectar."),
            4060 => new("Não foi possível abrir o banco informado", "Confira o nome do banco e se este usuário tem acesso a ele."),
            18456 => new("Usuário ou senha incorretos", "Confira os dois. Maiúsculas e minúsculas fazem diferença na senha."),
            18452 => new("O servidor não reconheceu esta conta do Windows", "Tente entrar com um usuário do SQL Server."),
            18470 => new("Este usuário está desativado no servidor", "Fale com o responsável pelo banco."),
            18486 => new("Este usuário está bloqueado no servidor", "Fale com o responsável pelo banco."),
            18487 or 18488 => new("A senha deste usuário venceu", "Ela precisa ser trocada antes, em outra ferramenta."),
            102 or 105 or 156 or 170 or 319 => new(
                name is null ? "O comando tem um erro de escrita" : $"O comando tem um erro de escrita perto de “{name}”",
                "Confira vírgulas, parênteses e aspas nesta linha e na anterior."),
            207 => new(name is null ? "Uma das colunas não existe" : $"A coluna “{name}” não existe", "Confira se o nome está certo e se a tabela é a que você queria."),
            208 => new(
                $"A tabela {(name is null ? "" : $"“{name}” ")}não existe {(database is null ? "neste banco" : "no banco " + database)}",
                "Confira se o nome está certo e se o banco selecionado é o que você queria."),
            209 => new(name is null ? "Uma coluna existe em mais de uma tabela" : $"A coluna “{name}” existe em mais de uma tabela", "Escreva o nome da tabela antes dela, como em Pedidos.Id."),
            229 or 230 or 262 or 300 or 15247 => new("Este usuário não tem permissão para esta operação", "Fale com o responsável pelo banco ou entre com outro usuário."),
            245 or 8114 => new("Um valor não pôde ser convertido", "Confira se os tipos das colunas e dos valores combinam."),
            111 => new("Este comando precisa ser o primeiro do lote", "Escreva GO em uma linha antes dele e outro depois."),
            137 => new(name is null ? "Uma variável não foi declarada" : $"A variável “{name}” não foi declarada", "Confira o nome. Uma variável só vale até o próximo GO."),
            2812 => new(name is null ? "A procedure não existe" : $"A procedure “{name}” não existe", "Confira o nome, o esquema e o banco selecionado."),
            547 => new($"A alteração não passa em uma regra do banco{(name is null ? "" : $" ({name})")}", "O valor pode não ser aceito, ou outra tabela depende dessa linha."),
            515 => new(name is null ? "Uma coluna obrigatória ficou sem valor" : $"A coluna “{name}” é obrigatória", "Informe um valor para ela."),
            2601 or 2627 => new("Já existe uma linha com esse valor", "A regra do banco não aceita repetição. A mensagem abaixo diz qual é o valor."),
            1505 => new("Há valores repetidos nessas colunas", "A regra só pode ser criada depois que eles forem corrigidos."),
            2628 or 8152 => new("Um texto é maior do que a coluna aceita", "Diminua o texto."),
            _ when IsTransactionRefused(error.Number) => new(
                "O servidor não aceita desfazer este comando", "Ele precisa ser executado sozinho e passa a valer na hora."),
            1801 => new(name is null ? "Já existe um banco com esse nome" : $"Já existe um banco chamado “{name}”", "Escolha outro nome."),
            2714 => new(
                name is null ? "Já existe um item com esse nome" : $"Já existe um item chamado “{name}”",
                "Para mudar uma procedure, função, trigger ou view, troque CREATE por ALTER. Para uma tabela, use ALTER TABLE."),
            2705 => new(name is null ? "A coluna já existe" : $"A coluna “{name}” já existe", "Escolha outro nome ou use ALTER COLUMN."),
            3701 or 4902 or 1088 or 15151 => new(
                name is null ? "O item não existe, ou você não tem acesso a ele" : $"“{name}” não existe, ou você não tem acesso a ele",
                "Confira o nome, o esquema e o banco selecionado."),
            3702 or 3101 or 5030 or 5061 or 5064 or 5070 => new(
                "O banco está em uso",
                "Feche as outras abas e programas que usam esse banco e escolha outro nesta aba, como master. Para derrubar todos, "
                    + "execute antes ALTER DATABASE nome SET SINGLE_USER WITH ROLLBACK IMMEDIATE."),
            3726 or 4712 => new(
                name is null ? "Outra tabela depende desta" : $"Outra tabela depende de “{name}”", "Apague antes a ligação (FOREIGN KEY) que está na outra tabela."),
            5074 or 4922 => new(
                name is null ? "Outro item depende desta coluna" : $"“{name}” depende desta coluna", "Apague antes a regra ou o índice que usa a coluna."),
            4901 => new("A coluna nova precisa aceitar vazio ou ter um valor padrão", "A tabela já tem linhas. Escreva NULL ou DEFAULT depois do tipo."),
            3201 or 5123 or 5133 => new(
                "O servidor não conseguiu usar esse arquivo",
                "O caminho é do servidor, e não deste computador. Confira se a pasta existe e se o serviço do SQL Server tem permissão nela."),
            1205 => new("O servidor interrompeu o comando por causa de um bloqueio com outra sessão", "Execute de novo."),
            1222 => new("Os dados estão em uso por outra sessão", "Espere um pouco e tente de novo."),
            8134 => new("O comando tentou dividir por zero", "Use NULLIF no divisor, como em a / NULLIF(b, 0)."),
            _ => new("O SQL Server informou um erro", "Veja a mensagem original abaixo."),
        };
    }

    /// <summary>Primeiro nome entre aspas na mensagem, em qualquer idioma do servidor.</summary>
    private static string? FindQuotedName(string message)
    {
        var start = message.IndexOfAny(['\'', '"']);
        var end = start < 0 ? -1 : message.IndexOf(message[start], start + 1);
        return end > start + 1 && end - start <= 100 ? message.Substring(start + 1, end - start - 1) : null;
    }

    private readonly struct Explanation(string title, string advice)
    {
        public void Deconstruct(out string titleText, out string adviceText)
        {
            titleText = title;
            adviceText = advice;
        }
    }
}
