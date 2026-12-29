using System;
using System.IO;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.RegularExpressions;
using Querion.Core;
using Querion.Oracle.Protocol;

namespace Querion.Oracle;

/// <summary>Explica em português os erros mais comuns do Oracle.</summary>
internal static class OracleErrors
{
    private const string RetryLater = "Espere um pouco e tente de novo.";

    public static DatabaseError Describe(Exception error, string? schema) => error switch
    {
        OraException server => Describe(server, schema),
        OraConnectionException own => Describe(own),
        TimeoutException => new("O servidor demorou demais para responder", "Confira o nome, a porta e a rede.", error.Message),
        SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain } => new(
            "Não foi possível encontrar o servidor", "Confira o nome e a rede.", error.Message),
        SocketException { SocketErrorCode: SocketError.ConnectionRefused } => new(
            "O servidor não aceitou a conexão", "Confira a porta e se o ouvinte (listener) do Oracle está ligado.", error.Message),
        SocketException => new("Não foi possível chegar ao servidor", "Confira o nome, a porta e a rede.", error.Message),
        AuthenticationException => new(
            "Não foi possível criar uma conexão segura",
            "O servidor pode exigir um certificado (wallet) em cada computador ou só aceitar uma criptografia antiga. Fale com o responsável pelo banco.",
            error.Message),
        IOException or ObjectDisposedException => new("A conexão com o servidor caiu", "Execute de novo para reconectar.", error.Message),
        _ => new("Não foi possível concluir a operação", "Tente de novo.", error.Message),
    };

    /// <summary>
    /// Quem percebeu o problema foi o programa. A mensagem original só aparece quando traz algo que veio do servidor.
    /// </summary>
    private static DatabaseError Describe(OraConnectionException error) => error.Problem switch
    {
        OraProblem.Unencrypted => new(
            "Esta conexão não usa criptografia",
            "Quem estiver na mesma rede pode ler os comandos e os resultados. A senha não é enviada aberta. Continue só se você "
                + "confia nesta rede.",
            "",
            kind: DatabaseErrorKind.Unencrypted),
        OraProblem.WeakEncryption => new(
            "A criptografia deste servidor é fraca",
            "Ele é antigo e usa uma chave curta. Alguém na mesma rede, com bastante recurso, poderia ler os comandos e os resultados. "
                + "Continue só se você confia nesta rede.",
            "",
            kind: DatabaseErrorKind.Unencrypted),
        OraProblem.UntrustedCertificate => new(
            "Não foi possível confirmar a identidade deste servidor",
            "Isso é comum em servidores internos, que usam um certificado próprio. Mas também pode ser outro computador se "
                + "passando por ele. Continue só se você confia nesta rede.",
            error.Message,
            kind: DatabaseErrorKind.UntrustedCertificate),
        OraProblem.IncompatibleEncryption => new(
            "Este servidor exige uma criptografia que o Querion não tem",
            "O Querion usa AES, com SHA-1 ou mais novo. Peça ao responsável para aceitar isso no sqlnet.ora do servidor.",
            error.Message),
        OraProblem.UnsupportedLogin => new(
            "A senha deste usuário está em um formato antigo", "Peça ao responsável para definir a senha de novo. Isso atualiza o formato.", error.Message),
        OraProblem.WrongProof => new(
            "Este servidor não provou que é o verdadeiro",
            "Ele não demonstrou conhecer a senha deste usuário. Confira o endereço antes de tentar de novo.",
            ""),
        OraProblem.OldServer => new("Esta versão do Oracle é antiga demais", "O Querion funciona do Oracle 11.2 em diante.", ""),
        OraProblem.MissingService => new(
            "Falta o nome do serviço", "Ele costuma ser algo como ORCL ou XEPDB1. O responsável pelo banco sabe qual é.", ""),
        OraProblem.InvalidService => new(
            "O servidor ou o serviço tem um caractere que não é aceito", "Confira se não veio um espaço, parêntese ou aspas ao colar.", ""),
        OraProblem.Refused => DescribeRefusal(error),
        OraProblem.NoAnswer => new(
            "O servidor fechou a conexão sem responder",
            "Se ele usa TCPS, escreva tcps:// antes do nome. Se não usa, ele pode só aceitar alguns computadores: fale com o "
                + "responsável pelo banco.",
            error.Message),
        _ => new("A resposta não parece ser de um Oracle", "Confira o servidor e a porta. A porta mais comum é a 1521. Se o servidor usa TCPS, escreva tcps:// antes do nome.", error.Message),
    };

    /// <summary>Quem responde aqui é o ouvinte, antes do banco.</summary>
    private static DatabaseError DescribeRefusal(OraConnectionException error) => error.Number switch
    {
        12514 or 12505 or 12504 => new(
            "O servidor não conhece esse serviço",
            "Confira o nome do serviço. Se o banco acabou de ligar, espere um minuto. Um SID antigo pode ter outro nome como serviço.",
            error.Message),
        12516 or 12518 or 12519 or 12520 => new("O servidor está com todas as conexões ocupadas", RetryLater, error.Message),
        12526 or 12527 or 12528 => new("O banco está ligando ou em manutenção", RetryLater, error.Message),
        _ => new("O servidor recusou a conexão", "Confira o nome do serviço e a porta.", error.Message),
    };

    private static DatabaseError Describe(OraException error, string? schema)
    {
        var explained = Explain(error, schema);

        // Estes falam do login, do servidor ou da conexão, e não do script.
        var isInScript = !error.EndsSession && error.Number is not (1005 or 1017 or 1033 or 1034 or 1035 or 1045 or 28000 or 28001 or 28002 or 28009);
        return new DatabaseError(
            explained.Title, explained.Advice, error.Message, isInScript ? error.Line : null, error.Number == 1456 ? DatabaseErrorKind.NeedsWriting : DatabaseErrorKind.Other);
    }

    private static Explanation Explain(OraException error, string? schema)
    {
        var name = FindName(error.Message);
        var column = name is null ? "" : $" “{name}”";
        var rule = FindRule(error.Message);
        return error.Number switch
        {
            1017 or 1005 => new("Usuário ou senha incorretos", "Confira os dois. Na senha, maiúsculas e minúsculas fazem diferença."),
            28000 => new("Este usuário está bloqueado", "Ele pode ter errado a senha vezes demais. Peça ao responsável para desbloquear."),
            28001 => new("A senha deste usuário venceu", "Troque a senha em outra ferramenta ou peça ao responsável pelo banco."),
            28009 => new("O usuário SYS não pode entrar por aqui", "O Querion não entra como administrador do banco. Use outro usuário."),
            1045 => new("Este usuário não tem permissão para conectar", "Peça ao responsável a permissão CREATE SESSION."),
            1033 or 1034 or 1035 => new("O banco está ligando, desligando ou em manutenção", RetryLater),
            _ when error.EndsSession => new("O servidor encerrou a conexão", "Execute de novo para reconectar."),
            1031 => new("Este usuário não tem permissão para esta operação", "Fale com o responsável pelo banco ou entre com outro usuário."),
            1435 => new("O esquema não existe", "Confira o nome."),
            16000 => new("Este servidor só permite leitura", "Ele pode ser uma cópia só para consulta. Nesse caso, a alteração precisa ser feita no servidor principal."),
            34 or 14552 => new(
                "Esse código tenta gravar por conta própria",
                "Ele tem um COMMIT ou ROLLBACK dentro, e isso não funciona junto com a sua confirmação. Execute em outra ferramenta."),
            14551 => new(
                "Esta consulta chama uma função que altera dados", "O Oracle não aceita isso dentro de um SELECT. Chame a função em um bloco BEGIN ... END;"),
            1456 => new("A consulta tentou alterar dados", "Ela roda somente para leitura."),
            942 => new(
                $"A tabela{column} não existe ou você não tem acesso a ela",
                $"Confira o nome e o esquema, como em VENDAS.PEDIDOS.{(string.IsNullOrEmpty(schema) ? "" : $" Sem o esquema, o servidor procura em {schema}.")}"),
            904 => new(name is null ? "Uma das colunas não existe" : $"A coluna{column} não existe", "Confira o nome. Textos usam aspas simples, e não duplas."),
            918 => new("Uma coluna existe em mais de uma tabela", "Escreva o nome da tabela antes dela, como em PEDIDOS.ID."),
            979 or 937 => new("Uma coluna precisa estar no GROUP BY", "Inclua a coluna no GROUP BY ou use uma função como MAX nela."),
            1008 => new("O comando tem um parâmetro sem valor", "Troque o nome com dois-pontos, como :codigo, pelo valor."),
            911 => new("O comando tem um caractere que o Oracle não aceita", "Ele pode ter vindo junto ao colar de outro programa. Entre dois comandos, use ponto e vírgula."),
            923 => new(
                "Falta o FROM, ou há um erro antes dele",
                "No Oracle, um SELECT sem tabela precisa de FROM dual, como em SELECT SYSDATE FROM dual. Se o FROM já está lá, confira as vírgulas antes dele."),
            900 or 903 or 905 or 906 or 907 or 917 or 920 or 921 or 922 or 925 or 926 or 927 or 928 or 933 or 936 or 969 or 1747 or 1756 or 3048 or 3049 => new(
                "O comando tem um erro de escrita", "Confira vírgulas, parênteses e aspas nesta linha e na anterior. Entre dois comandos precisa haver ponto e vírgula."),
            6550 => new("O bloco tem um erro de escrita", "Confira esta linha. Cada comando do bloco termina com ponto e vírgula."),
            1722 or 6502 or 932 => new("Um valor não pôde ser convertido", "Confira se os tipos das colunas e dos valores combinam."),
            1830 or 1839 or 1840 or 1841 or 1843 or 1847 or 1858 or 1861 => new(
                "Uma data está em um formato que o servidor não reconhece", "Escreva como DATE '2026-12-31' ou use TO_DATE com o formato."),
            12899 or 1401 => new("Um texto é maior do que a coluna aceita", "Diminua o texto."),
            1438 or 1426 => new("Um número é maior do que a coluna aceita", "Confira o valor."),
            1476 => new("O comando tentou dividir por zero", "Use NULLIF no divisor, como em a / NULLIF(b, 0)."),
            1 => new($"Já existe uma linha com esse valor{rule}", "A regra do banco não aceita repetição."),
            2291 => new($"Falta a linha ligada a essa em outra tabela{rule}", "Confira se o código informado existe na outra tabela."),
            2292 => new($"Outra tabela depende dessa linha{rule}", "Confira a linha ligada a ela antes de alterar ou apagar."),
            2290 => new($"O valor não passa em uma regra do banco{rule}", "Confira os valores aceitos."),
            1400 or 1407 => new(name is null ? "Uma coluna obrigatória ficou sem valor" : $"A coluna{column} é obrigatória", "Informe um valor para ela."),
            955 or 1920 or 1921 => new(
                "Já existe um item com esse nome",
                "Para trocar uma procedure, função, trigger ou view, use CREATE OR REPLACE. Para uma tabela, use ALTER TABLE."),
            1408 => new("Já existe um índice para essas colunas", "O Oracle não aceita dois iguais. Uma chave primária ou única já cria o dela."),
            1430 => new("A coluna já existe", "Escolha outro nome ou use ALTER TABLE ... MODIFY."),
            1418 or 1432 or 1434 or 1918 or 1919 or 2289 or 2443 or 4043 or 4080 => new("Não existe um item com esse nome", "Confira o nome e o esquema."),
            959 => new("Esse espaço (tablespace) não existe", "Confira o nome."),
            972 => new("O nome é longo demais", "O limite é de 30 letras até o Oracle 12.1 e de 128 nos mais novos."),
            1758 => new("A coluna nova precisa aceitar vazio ou ter um valor padrão", "A tabela já tem linhas. Tire o NOT NULL ou escreva DEFAULT depois do tipo."),
            1452 or 2437 or 2299 => new($"Há valores repetidos nessas colunas{rule}", "A regra só pode ser criada depois que eles forem corrigidos."),
            2298 or 2293 or 2296 => new($"Há linhas que não passam na regra nova{rule}", "A regra só pode ser criada depois que elas forem corrigidas."),
            2449 or 2266 => new(
                "Outra tabela depende desta",
                "Apague antes a ligação (FOREIGN KEY) da outra tabela. No DROP TABLE, CASCADE CONSTRAINTS no fim apaga as ligações junto."),
            1922 => new("Este usuário ainda tem tabelas ou códigos", "Escreva CASCADE no fim para apagar tudo o que é dele junto."),
            1940 => new("Este usuário está conectado agora", "Ele só pode ser apagado depois que as conexões dele fecharem."),
            1950 => new("O dono da tabela não tem espaço para gravar", "O responsável pelo banco libera com ALTER USER nome QUOTA UNLIMITED ON USERS."),
            4063 or 4098 or 6575 => new("Um código do banco está com erro", "A mensagem abaixo diz qual. Abra o código dele na árvore, corrija e execute."),
            65096 => new(
                "Este é o banco principal, que só aceita usuários do servidor inteiro", "Conecte no serviço do seu banco, como XEPDB1, e execute de novo."),
            60 => new("O servidor interrompeu o comando por causa de um bloqueio com outra sessão", "Execute de novo."),
            54 or 30006 => new("Os dados estão em uso por outra sessão", RetryLater),
            1466 => new("Uma tabela da consulta acabou de ser criada ou alterada", "Espere alguns segundos e execute de novo."),
            1555 => new("A consulta demorou, e o servidor já não tem os dados do momento em que ela começou", "Execute de novo, com menos linhas se der."),
            1536 or 1652 or 1653 or 1654 or 30036 => new("O banco está sem espaço", "Fale com o responsável pelo banco."),
            1013 => new("O servidor cancelou o comando", "Ele pode ter um limite de tempo por comando."),
            >= 20000 and <= 20999 => new("Uma regra do sistema recusou a operação", "A mensagem abaixo foi escrita por quem fez o sistema."),
            _ => new("O Oracle informou um erro", "Veja a mensagem original abaixo."),
        };
    }

    /// <summary>A última parte do nome entre aspas na primeira linha, como a coluna em "VENDAS"."PEDIDOS"."VALOR".</summary>
    private static string? FindName(string message)
    {
        var match = Regex.Match(message, @"\A[^\n]*?""([^""\n]{1,130})""(?:\.""([^""\n]{1,130})"")*");
        if (!match.Success) return null;
        var last = match.Groups[2].Captures;
        return last.Count > 0 ? last[last.Count - 1].Value : match.Groups[1].Value;
    }

    /// <summary>A regra entre parênteses, como em "(VENDAS.PK_PEDIDOS)".</summary>
    private static string FindRule(string message)
    {
        var match = Regex.Match(message, @"\A[^\n]*?\(([^()\s""]{1,261})\)");
        return match.Success ? $" ({match.Groups[1].Value})" : "";
    }

    private sealed class Explanation(string title, string advice)
    {
        public string Title { get; } = title;

        public string Advice { get; } = advice;
    }
}
