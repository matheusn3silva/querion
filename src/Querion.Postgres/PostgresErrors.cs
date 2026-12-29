using System;
using System.IO;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using Querion.Core;
using Querion.Postgres.Protocol;

namespace Querion.Postgres;

/// <summary>Explica em português os erros mais comuns do PostgreSQL.</summary>
internal static class PostgresErrors
{
    public static DatabaseError Describe(Exception error, string? database) => error switch
    {
        PgException server => Describe(server, database),
        PgConnectionException own => Describe(own),
        TimeoutException => new("O servidor demorou demais para responder", "Confira o nome, a porta e a rede.", error.Message),
        SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain } => new(
            "Não foi possível encontrar o servidor", "Confira o nome e a rede.", error.Message),
        SocketException { SocketErrorCode: SocketError.ConnectionRefused } => new(
            "O servidor não aceitou a conexão", "Confira a porta, se o PostgreSQL está ligado e se ele aceita conexões de outros computadores.", error.Message),
        SocketException => new("Não foi possível chegar ao servidor", "Confira o nome, a porta e a rede.", error.Message),
        AuthenticationException => new(
            "Não foi possível criar uma conexão segura", "O servidor pode só aceitar uma criptografia antiga. Peça ao responsável para ativar o TLS 1.2.", error.Message),
        IOException or ObjectDisposedException => new("A conexão com o servidor caiu", "Execute de novo para reconectar.", error.Message),
        _ => new("Não foi possível concluir a operação", "Tente de novo.", error.Message),
    };

    private static DatabaseError Describe(PgConnectionException error) => error.Problem switch
    {
        PgProblem.UntrustedCertificate => new(
            "Não foi possível confirmar a identidade deste servidor",
            "Isso é comum em servidores internos, que usam um certificado próprio. Mas também pode ser outro computador se "
                + "passando por ele. Continue só se você confia nesta rede.",
            error.Message,
            kind: DatabaseErrorKind.UntrustedCertificate),
        PgProblem.Unencrypted => new(
            "Este servidor não usa criptografia",
            "Quem estiver na mesma rede pode ler os comandos e os resultados. A senha não é enviada aberta. Continue só se você "
                + "confia nesta rede.",
            error.Message,
            kind: DatabaseErrorKind.Unencrypted),
        PgProblem.ExposedPassword => new(
            "Este servidor pede a senha sem nenhuma proteção",
            "O Querion não envia a senha assim. Peça ao responsável para ativar o SSL ou o login SCRAM.",
            error.Message),
        PgProblem.UnsupportedLogin => new(
            "Este servidor não aceita login por senha para este usuário", "Peça ao responsável um usuário que entre com senha.", error.Message),
        PgProblem.WrongProof => new(
            "Este servidor não provou que é o verdadeiro",
            "Ele não demonstrou conhecer a senha deste usuário. Confira o endereço antes de tentar de novo.",
            error.Message),
        PgProblem.NullCharacter => new(
            "O texto tem um caractere inválido", "Ele costuma vir junto ao colar de outro programa. Apague e escreva essa parte de novo.", error.Message),
        _ => new("A resposta não parece ser de um PostgreSQL", "Confira o servidor e a porta. A porta mais comum é a 5432.", error.Message),
    };

    private static DatabaseError Describe(PgException error, string? database)
    {
        // Classes 08, 53, 57 e 58 falam do servidor ou da conexão, e não do script.
        var isInScript = !error.IsFatal && error.Code.Length == 5 && error.Code.Substring(0, 2) is not ("08" or "53" or "57" or "58" or "28");
        var explained = Explain(error, database);
        return new DatabaseError(
            explained.Title,
            explained.Advice,
            FormatOriginal(error),
            isInScript ? error.Line : null,
            error.Code switch
            {
                "25006" => DatabaseErrorKind.NeedsWriting,
                "25001" => DatabaseErrorKind.RefusesTransaction,
                _ => DatabaseErrorKind.Other,
            });
    }

    private static string FormatOriginal(PgException error)
    {
        var text = new StringBuilder($"{error.Severity} {error.Code}{Environment.NewLine}{error.Message}");
        if (error.Detail is { Length: > 0 } detail) text.Append(Environment.NewLine).Append(detail);
        if (error.Hint is { Length: > 0 } hint) text.Append(Environment.NewLine).Append(hint);
        if (error.Where is { Length: > 0 } place) text.Append(Environment.NewLine).Append(place);
        return text.ToString();
    }

    private static Explanation Explain(PgException error, string? database)
    {
        var name = FindQuotedName(error.Message);
        return error.Code switch
        {
            "28P01" => new("Usuário ou senha incorretos", "Confira os dois. Maiúsculas e minúsculas fazem diferença."),
            "28000" => new(
                "O servidor recusou este usuário",
                "Pode ser que o usuário não exista, ou que o servidor não aceite conexões dele a partir deste computador. O responsável "
                    + "libera isso no arquivo pg_hba.conf."),
            "3D000" => new(
                name is null ? "O banco não existe" : $"O banco “{name}” não existe", "Informe o nome do banco. Maiúsculas e minúsculas fazem diferença."),
            "42501" => new("Este usuário não tem permissão para esta operação", "Fale com o responsável pelo banco ou entre com outro usuário."),
            "53300" => new("O servidor está com todas as conexões ocupadas", "Espere um pouco e tente de novo."),
            "57P03" => new("O servidor ainda está ligando ou desligando", "Espere um pouco e tente de novo."),
            "57P01" or "57P02" or "57P05" => new("O servidor encerrou a conexão", "Execute de novo para reconectar."),
            "57014" => new("O servidor cancelou o comando", "Ele pode ter um limite de tempo por comando (statement_timeout)."),
            "25006" => new(
                "Este servidor só permite leitura", "Ele pode ser uma cópia só para consulta. Nesse caso, a alteração precisa ser feita no servidor principal."),
            "2D000" => new(
                "Esse código tenta gravar por conta própria",
                "Ele tem um COMMIT ou ROLLBACK dentro, e o servidor não aceita isso junto com a sua confirmação. Execute em outra ferramenta."),
            "42601" => new(
                name is null ? "O comando tem um erro de escrita" : $"O comando tem um erro de escrita perto de “{name}”",
                "Confira vírgulas, parênteses e aspas nesta linha e na anterior. Entre dois comandos precisa haver ponto e vírgula."),
            "42P01" => new(
                $"A tabela {(name is null ? "" : $"“{name}” ")}não existe {(database is null ? "neste banco" : "no banco " + database)}",
                "Confira o nome e o esquema, como em vendas.pedidos. Se o nome tiver letra maiúscula, escreva entre aspas duplas."),
            "42703" => new(
                name is null ? "Uma das colunas não existe" : $"A coluna “{name}” não existe",
                "Confira o nome. Se ele tiver letra maiúscula, escreva entre aspas duplas. Textos usam aspas simples."),
            "42702" => new(
                name is null ? "Uma coluna existe em mais de uma tabela" : $"A coluna “{name}” existe em mais de uma tabela",
                "Escreva o nome da tabela antes dela, como em pedidos.id."),
            "42883" => new(
                "Não existe função ou operador para esses tipos", "Confira o nome e os tipos. Pode faltar uma conversão, como em valor::integer."),
            "42803" => new("Uma coluna precisa estar no GROUP BY", "Inclua a coluna no GROUP BY ou use uma função como MAX nela."),
            "22P02" or "22007" or "22008" or "42804" or "42846" => new(
                "Um valor não pôde ser convertido", "Confira se os tipos das colunas e dos valores combinam."),
            "22001" => new("Um texto é maior do que a coluna aceita", "Diminua o texto."),
            "22003" => new("Um número é maior do que a coluna aceita", "Confira o valor."),
            "22012" => new("O comando tentou dividir por zero", "Use NULLIF no divisor, como em a / NULLIF(b, 0)."),
            "23505" => new($"Já existe uma linha com esse valor{Of(error.Constraint)}", "A regra do banco não aceita repetição."),
            "23503" => new($"Outra tabela depende dessa linha{Of(error.Constraint)}", "Confira a linha ligada a ela antes de alterar ou apagar."),
            "23502" => new(
                error.Column is null ? "Uma coluna obrigatória ficou sem valor" : $"A coluna “{error.Column}” é obrigatória", "Informe um valor para ela."),
            "23514" => new($"O valor não passa em uma regra do banco{Of(error.Constraint)}", "Confira os valores aceitos."),
            "25001" => new("O servidor não aceita desfazer este comando", "Ele precisa ser executado sozinho e passa a valer na hora."),
            "42P04" => new(name is null ? "Já existe um banco com esse nome" : $"Já existe um banco chamado “{name}”", "Escolha outro nome."),
            "42P07" or "42710" or "42723" or "42P06" => new(
                name is null ? "Já existe um item com esse nome" : $"Já existe um item chamado “{name}”",
                "Para trocar uma função, procedure ou view, use CREATE OR REPLACE. Para uma tabela, use ALTER TABLE. Um trigger precisa ser apagado antes."),
            "42701" => new(name is null ? "A coluna já existe" : $"A coluna “{name}” já existe", "Escolha outro nome ou use ALTER COLUMN."),
            "42704" => new(name is null ? "O item não existe" : $"“{name}” não existe", "Confira o nome e o esquema."),
            "3F000" => new(name is null ? "O esquema não existe" : $"O esquema “{name}” não existe", "Confira o nome."),
            "42P13" => new(
                "O servidor não aceita a função desse jeito",
                "Se ela já existe com outro retorno ou com outros nomes de parâmetro, apague antes com DROP FUNCTION."),
            "2BP01" => new(
                "Outros itens dependem deste",
                "A mensagem abaixo diz quais. Apague-os antes ou, se for isso mesmo que você quer, escreva CASCADE no fim, que apaga todos."),
            "55006" => new(
                name is null ? "Esse item está em uso" : $"“{name}” está em uso",
                "Se for um banco, feche as outras abas e programas que usam ele e escolha outro banco nesta aba, como postgres."),
            "40P01" => new("O servidor interrompeu o comando por causa de um bloqueio com outra sessão", "Execute de novo."),
            "40001" => new("Outra sessão alterou os mesmos dados ao mesmo tempo", "Execute de novo."),
            "55P03" => new("Os dados estão em uso por outra sessão", "Espere um pouco e tente de novo."),
            _ => new("O PostgreSQL informou um erro", "Veja a mensagem original abaixo."),
        };
    }

    private static string Of(string? rule) => rule is null ? "" : $" ({rule})";

    /// <summary>Primeiro nome entre aspas na mensagem, em qualquer idioma do servidor.</summary>
    private static string? FindQuotedName(string message)
    {
        var start = message.IndexOfAny(['"', '«', '“', '„']);
        var end = start < 0 ? -1 : message.IndexOfAny(['"', '»', '”', '“'], start + 1);
        return end > start + 1 && end - start <= 100 ? message.Substring(start + 1, end - start - 1).Trim() : null;
    }

    private sealed class Explanation(string title, string advice)
    {
        public string Title { get; } = title;

        public string Advice { get; } = advice;
    }
}
