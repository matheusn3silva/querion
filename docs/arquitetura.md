# Arquitetura e decisões

## Resumo

| Item | Escolha |
|---|---|
| Linguagem | C# |
| Plataforma | .NET Framework, alvo 4.6.2 |
| Interface | Windows Forms |
| Driver SQL Server | `System.Data.SqlClient`, que faz parte do Windows |
| Driver PostgreSQL | Próprio, sem dependência; ver "PostgreSQL" |
| Driver Oracle | Próprio, sem dependência; ver "Oracle" |
| Compilação e release | SDK 10 do .NET e GitHub Actions |
| Testes | MSTest (MIT). Não entra no `.exe` |
| Licença | MIT, código aberto |
| Assinatura | SignPath Foundation; ver "Assinatura" |

## Por que C# com .NET Framework

O .NET Framework já vem no Windows 10 (desde 1607), no 11 e no Server 2016 ou mais novo. O `.exe` leva só o nosso código, e o Windows fornece o resto, inclusive o driver oficial da Microsoft para SQL Server.

| Opção | Tamanho | Motivo |
|---|---|---|
| **C# + .NET Framework** | **7 KB** no protótipo com janela, abas e driver | Escolhida |
| Go | 7,3 MB no protótipo, só com o driver, sem janela | Antivírus marca programas Go como falso positivo com frequência; não tem interface nativa madura |
| Rust | Não medido | O driver original (`tiberius`) está sem manutenção; existe um fork recente |
| C# com .NET moderno | Não medido | Leva o runtime junto ou exige instalar |
| C++ | Não medido | Bem leve, mas erro de memória vira falha de segurança e o desenvolvimento é mais lento |
| Electron | Não medido | Carrega um navegador inteiro |

**O que aceitamos em troca:** o .NET Framework recebe correções de segurança, mas não novidades. O driver do Windows não tem o modo `Encrypt=Strict`, do SQL Server 2022 em diante; ver "Criptografia da conexão".

**Por que alvo 4.6.2 se o suporte dela termina em 12/01/2027:** o alvo é a versão mínima, não a que roda. As versões 4.x se substituem no lugar, então em um Windows 11 o programa roda sobre a 4.8.1. O fim de suporte atinge o Server 2016 como um todo, na mesma data.

**Por que Windows Forms e não WPF:** o uso principal é por Área de Trabalho Remota. Windows Forms desenha com GDI, que costuma ir melhor por RDP, e abre mais rápido.

## Estrutura

```
querion/
├── CLAUDE.md
├── Querion.sln
├── src/
│   ├── Querion.Core/          só código, sem projeto: lógica sem tela e sem banco específico
│   │   ├── Sql/               leitor de SQL, separador de GO, classificador
│   │   ├── Editing/           texto do editor, cursor e desfazer
│   │   ├── Execution/         execução, cancelamento, transação, limite de linhas, CSV
│   │   ├── Catalog/           árvore de tabelas
│   │   ├── Profiles/          conexões, scripts e atalhos salvos
│   │   ├── Drivers/           o que os drivers próprios têm em comum
│   │   └── IDatabaseProvider.cs
│   ├── Querion.UI/            só código, sem projeto: janelas, abas, editor, grade
│   ├── Querion.SqlServer/     gera Querion-SqlServer.exe
│   ├── Querion.Postgres/      gera Querion-PostgreSQL.exe
│   │   ├── Sql/               leitor e classificador do PostgreSQL
│   │   └── Protocol/          driver: rede, login, mensagens e valores
│   └── Querion.Oracle/        gera Querion-Oracle.exe, com as mesmas pastas
├── tests/
│   ├── Querion.Core.Tests/
│   ├── Querion.SqlServer.Tests/   usa LocalDB, só em Windows
│   ├── Querion.Postgres.Tests/    usa um PostgreSQL de verdade
│   └── Querion.Oracle.Tests/      usa um Oracle de verdade
├── assets/                    ícone
├── scripts/                   verificação e medição do .exe
├── docs/
│   └── releases/              texto de cada versão
└── .github/workflows/
```

**Um `.exe` por banco, um código comum.** É como uma linha de carros com o mesmo chassi e motores diferentes. `Core` e `UI` são o chassi. Cada banco implementa três peças: `SqlDialect`, que lê o script e diz o que cada comando faz; `IDatabaseProvider`, que abre a conexão, cuida da transação e explica os erros; e `DatabaseCatalog`, que lista as tabelas. Sem isso, cada correção teria de ser feita uma vez por banco.

**Como sai um arquivo só:** `Core` e `UI` são compilados **dentro** de cada `.exe`, incluindo os fontes no projeto (`<Compile Include="..\Querion.Core\**\*.cs" />`), e não como DLL. Isso evita ferramentas de junção de DLL, que atrapalham com antivírus. Por isso, `Core` e `UI` não têm `.csproj`: a pasta `obj` de um projeto entraria junto e quebraria a compilação.

**Testes de lógica em Linux:** `Querion.Core.Tests` inclui os mesmos fontes e compila também para .NET moderno. O que depende do Windows (DPAPI) fica atrás de interface.

**Testes em Windows:** `Querion.SqlServer.Tests` abre as telas de verdade e guarda capturas no GitHub Actions. O aviso de certificado é testado com um servidor falso, que confere se a senha foi enviada. Os testes com LocalDB são ignorados onde ele não existe, menos no GitHub, onde a falta dele é erro.

**Testes com PostgreSQL:** `Querion.Postgres.Tests` usa o servidor indicado em `QUERION_POSTGRES` (`servidor:porta`) e `QUERION_POSTGRES_SENHA`, com o usuário `postgres`. No Windows, testa também as telas. O GitHub Actions roda as versões 9.6, 10, 12, 15 e 18 em Linux, e as que já vêm nas máquinas Windows. Use um servidor descartável: os testes criam e apagam tabelas, usuários e um banco.

**Testes com Oracle:** `Querion.Oracle.Tests` usa `QUERION_ORACLE` (`servidor:porta/serviço`) e `QUERION_ORACLE_SENHA`, com o usuário `system`, em um servidor descartável. O fluxo "Oracle" roda separado do CI, porque cada servidor tem mais de 1 GB: quatro versões em Linux, e as telas em um Windows com o Oracle dentro do WSL. Lá, `scripts/rede-oracle.sh` muda a criptografia do servidor, e `QUERION_ORACLE_REDE` diz ao teste o que esperar.

## Decisões técnicas

- **Um leitor de SQL, três usos.** Um único analisador léxico próprio entende comentários, textos e identificadores entre colchetes. Ele alimenta o colorido do editor, a separação por `GO` e o classificador de comandos. Não use expressão regular para achar `WHERE`: `-- WHERE` em comentário enganaria a proteção.
- **Como o classificador decide:** palavras como `DELETE` são reservadas, então, fora de colchetes, texto e comentário, só podem ser comando. O que ele não reconhece, ou o que o servidor poderia ler de outra forma, vira "não reconhecido".
- **Casos obrigatórios do classificador:** comentário antes do comando, comentário aninhado, `WHERE` dentro de texto ou subconsulta, `WITH ... DELETE`, `SELECT ... INTO`, vários comandos no mesmo lote, `EXEC('...')`.
- **Conexão:** `Pooling=false`, para que fechar a aba encerre a sessão no servidor. Defina `Application Name=Querion`, para o DBA identificar. Use `SqlCredential` para a senha. `Encrypt=true` sempre, com uma exceção: o LocalDB, que roda dentro do próprio computador e não aceita criptografia. "Conectar mesmo assim" vale só para a sessão, não fica salvo.
- **Cancelamento:** se o servidor não confirmar em 0,8 s, o programa abandona a conexão para liberar a tela, e a próxima execução abre outra.
- **Limites de memória:** cada valor para em 1 MB (`SET TEXTSIZE`), com aviso, e cada execução para em 100 MB ou 100 resultados.
- **Limite de linhas:** ao atingir o limite, a leitura é cancelada, e isso interrompe também o resto do lote. Por isso, só acontece quando o script inteiro é `SELECT`. Nos outros, a leitura vai até o fim, sem guardar as linhas.
- **Leitura:** `SqlDataReader` assíncrono, com `DataGridView` em modo virtual e buffer duplo. Nunca use `DataTable.Load` no resultado inteiro.
- **Escrita:** o `ScriptPlan` decide, antes de enviar qualquer coisa, se o script é recusado, se exige aviso e se precisa de confirmação. A `DatabaseSession` recusa script com aviso não aceito, então a tela não consegue pular o fluxo.
- **Transação do programa:** `SET XACT_ABORT ON` e vários `BEGIN TRAN` por fora do script: um para cada `COMMIT` que ele pode executar, mais cinco de reserva para os que estão dentro de uma procedure. Cada `COMMIT` fecha um nível, e só o último grava. `SET IMPLICIT_TRANSACTIONS ON` faz com que uma alteração depois de um `ROLLBACK` caia em outra transação, em vez de ser gravada direto.
- **Conferência da transação:** o programa guarda o número da transação (`sys.dm_exec_requests`, que todo usuário pode ler para a própria sessão). Se ele mudar, uma procedure encerrou a transação, e a tela avisa que parte pode já estar gravada. O número é conferido de novo antes de gravar.
- **Contagem de linhas:** é a que o servidor informa, e pode incluir linhas alteradas por gatilhos. Com procedure, aparece como "pelo menos".
- **Banco alterado:** quem descobre é o `ScriptPlan`, pela leitura do script. Um `USE` dentro de um `IF` pode não rodar, e nesse caso a tela diz "ou outro que o script escolher". Sinônimos e visões que apontam para outro banco não são percebidos.
- **Estrutura em transação:** o SQL Server desfaz quase todo comando de estrutura, então ele usa a mesma transação do programa. O que o servidor só aceita fora de uma transação (bancos, `BACKUP`, `KILL` e semelhantes) está em uma lista no `SqlClassifier`. O que faltar nela dá um erro conhecido (226, 574, 3021, 15002), nada é gravado, e a tela oferece executar sem volta.
- **Comando sem volta:** o `ScriptPlan` entra no modo `Immediate`. A `DatabaseSession` só o executa se o usuário autorizou e se não há alteração pendente, e no fim devolve a conexão ao estado protegido. Se qualquer parte do script não for reconhecida, ele não entra nesse modo.
- **Código dentro de um lote:** `CREATE PROCEDURE`, `FUNCTION`, `TRIGGER` e `VIEW` precisam ser o único comando do lote no SQL Server. Por isso o classificador trata o resto do lote como texto do código, e não como comandos. Se houver algo a mais, o servidor recusa o lote inteiro.
- **Linha do erro em uma procedure:** o servidor informa o nome dela junto. Se o lote é o que a cria ou altera, a linha é do editor. Se ela já existia, a linha é de um texto que está só no servidor, e a tela não aponta nenhuma.
- **Editor próprio** (`CodeEditor`), que desenha só as linhas visíveis, direto no GDI. Num texto de 890 mil caracteres, cada letra digitada leva cerca de 12 ms. O texto, o cursor e o desfazer ficam em `Core/Editing`, sem depender da tela, e por isso são testados em qualquer sistema. Descartados: `FastColoredTextBox` (licença LGPLv3, mais exigente que a MIT, e a SignPath pede que a equipe mantenha todo o código que assina), `ScintillaNET` (precisa de DLL nativa) e `RichTextBox` (estraga o desfazer quando colore o texto).
- **Zoom do Windows:** as medidas passam por `Dpi.Px`, em vez do ajuste automático do Windows Forms, que erra em telas criadas depois da abertura. Os testes de tela rodam em 100% e em 150%.
- **Árvore de tabelas:** o `CatalogSession` tem uma conexão só dele, aberta na primeira pasta. Na conexão da consulta, a árvore esperaria a execução terminar e entraria na transação do usuário. No SQL Server, uma alteração de estrutura pendente trava as visões `sys`, então a árvore desiste em 5 segundos e explica. Ela mostra até 2.000 itens por pasta; o filtro procura em todos.
- **Preferências:** `%APPDATA%\Querion\preferencias.json`, com as teclas trocadas e a pasta de scripts de cada programa. O arquivo é lido de novo antes de cada gravação, para um programa aberto não apagar o que o outro gravou.
- **Teclas:** o `ShortcutMap` é o único lugar que liga uma tecla a uma ação. Uma tecla nova de fábrica nunca toma o lugar da que o usuário escolheu.
- **Conexão parada:** fecha depois de 10 minutos. A próxima execução reconecta sozinha.
- **Início:** se o .NET Framework instalado for menor que 4.6.2, mostrar mensagem clara em vez de quebrar.
- **Projeto:** formato SDK (`Microsoft.NET.Sdk`, `net462`), com `GenerateSupportedRuntime` e `AutoGenerateBindingRedirects` em `false`, para não gerar `.config` ao lado do `.exe`. Referencie `System.Windows.Forms` com `<Reference>`, em vez de `UseWindowsForms`. Essa combinação foi testada e compila em Linux com o SDK 8; o projeto usa o SDK 10, porque o suporte do 8 acabou em 10/11/2026. Manifesto com `asInvoker` e suporte a DPI.
- **Conexões salvas:** `%APPDATA%\Querion\conexoes.json`, com a senha protegida por DPAPI (`CurrentUser`) e amarrada ao servidor e ao usuário: trocar um deles no arquivo ou na tela invalida a senha. O leitor de JSON é próprio e pequeno, porque os do .NET Framework demoram a carregar na abertura.

## Criptografia da conexão

O fluxo "Servidores recentes" do GitHub Actions instala o SQL Server 2022 e o 2025 e testa cada situação. Quem confirma a criptografia é o servidor (`sys.dm_exec_connections`).

| Servidor | O que o Querion faz |
|---|---|
| Certificado criado pelo próprio servidor (padrão) | Avisa que não confirmou a identidade. Com "Conectar mesmo assim", conecta criptografado. É o "Confiar no certificado do servidor" do SSMS |
| Criptografia obrigatória (`Force Encryption`) | Igual |
| Certificado de autoridade em que o Windows confia | Conecta criptografado, sem pergunta |
| Só aceita Strict (`Force Strict Encryption`) | **Não conecta.** Explica o motivo |

O modo Strict só existe no `Microsoft.Data.SqlClient`, uma dependência nova com DLL nativa, que não cabe em um `.exe` só sem extrair arquivo para o disco. Reavalie se um cliente exigir.

## Assinatura

A linguagem não evita o aviso do Windows. São três camadas:

| Camada | O que resolve | Como obter |
|---|---|---|
| Programa limpo | Falso positivo de antivírus | Regras do `CLAUDE.md` |
| Assinatura digital | "Editor desconhecido" | Certificado de autoridade reconhecida |
| Reputação | Tela azul do SmartScreen | Tempo e downloads, mantendo a mesma assinatura |

**Ninguém consegue garantir zero avisos no primeiro dia.** A Microsoft informa que um arquivo novo pode gerar aviso mesmo assinado, e que a reputação pode levar semanas e centenas de instalações. Sem assinatura, cada versão recomeça do zero. O antivírus ou a política da empresa do cliente também pode bloquear por conta própria.

| Caminho | Custo | Situação |
|---|---|---|
| SignPath Foundation | Grátis | **Primeira tentativa, sem contar com ela.** Exige código aberto com licença OSI e sem componente proprietário. Para executáveis, exige também "reputação verificável", que um projeto novo não tem. O editor exibido é "SignPath Foundation" |
| Certum Open Source, na nuvem | € 49 por ano, mais impostos | **Plano B.** Sai como "Open Source Developer" e o seu nome. Confirmar emissão para o Brasil e automação no GitHub Actions |
| Certificado OV | US$ 150 a 300 por ano | Se quiser o nome da empresa como editor |
| Azure Artifact Signing | US$ 10 por mês | Não atende o Brasil hoje |
| Certificado EV | US$ 400 ou mais por ano | Não compensa: desde 2024 não pula mais o SmartScreen |
| Certificado autoassinado | Grátis | Não serve: para o Windows equivale a não assinar |

**Para pedir à SignPath**, só o dono pode fazer, porque o pedido é em nome dele. Ela exige:

- Verificação em duas etapas na conta do GitHub.
- Uma versão já publicada na mesma forma que será assinada (a 0.1.0 serve).
- Uma seção "Code signing policy" no `README.md`, com quem aprova cada assinatura e a frase sobre privacidade. O texto exato está nos [termos](https://signpath.org/terms). Só inclua depois da aprovação: ele afirma que a assinatura já vem da SignPath.
- Aprovação manual do dono a cada versão.

Assine toda versão com a mesma identidade e não altere o arquivo depois. Lance versões estáveis e espaçadas: arquivo novo precisa reconquistar confiança.

Fontes: [reputação no SmartScreen](https://learn.microsoft.com/windows/apps/package-and-deploy/smartscreen-reputation), [opções de assinatura](https://learn.microsoft.com/windows/apps/package-and-deploy/code-signing-options), [países do Artifact Signing](https://learn.microsoft.com/azure/artifact-signing/quickstart), [termos da SignPath Foundation](https://signpath.org/terms), [Certum](https://shop.certum.eu/open-source-code-signing-on-simplysign.html).

## Como publicar uma versão

1. Escreva o texto em `docs/releases/<tag>.md`, no modelo do `CLAUDE.md`, sem a linha do SHA-256. O fluxo acrescenta essa linha.
2. Depois do teste do dono, leve a `develop` para a `main` por pull request.
3. Crie a tag no commit da `main` e envie. O GitHub Actions compila, verifica e publica. Versões 0.x saem como pré-lançamento.
4. Troque o número da versão na tabela de download do `README.md`. No PostgreSQL e no Oracle, troque também nos dois links da linha; os do SQL Server já apontam sempre para a mais recente.

Mudar o fluxo de release em um pull request roda um ensaio, que faz tudo menos publicar.

## Revisão de segurança

O que foi conferido antes da versão 1.0, e os limites que ficam:

- **Leitura do script:** um teste compara o programa com um SQL Server de verdade, caractere por caractere, para garantir que o servidor não enxergue um comando que o programa não viu.
- **Senha:** fica em `SecureString` e fora da string de conexão. O campo de senha do Windows Forms ainda cria um texto comum na memória por um instante; não há como evitar.
- **CSV:** os valores saem como estão no banco. Um texto que começa com `=` pode ser lido como fórmula pelo Excel, como acontece com o CSV de qualquer ferramenta. Trocar o valor evitaria isso, mas estragaria o dado para quem vai importá-lo.
- **Procedure, no SQL Server:** o que ela grava por conta própria não dá para impedir, só avisar antes e perceber depois.
- **PostgreSQL:** a transação somente leitura impede alterar o banco atual. Uma função que age fora dele, como `dblink` ou `pg_terminate_backend`, continua funcionando em um `SELECT`. O número que uma sequência já entregou também não volta ao desfazer. Quem impede é a permissão do usuário no banco.

## PostgreSQL

### Por que um driver próprio

O protocolo é aberto e documentado, e o servidor manda os valores já em texto, que é o que a grade mostra. O driver oficial (Npgsql) parou na versão 8 para o .NET Framework, a atual é a 11, e exige 31 DLLs embutidas. A outra saída seria levar o .NET moderno inteiro dentro do `.exe`.

Dois protótipos com o mesmo programa mínimo, em um Windows 11, contra um PostgreSQL 17 no mesmo computador. A consulta traz 1.000 linhas:

| Medida | Driver próprio | Npgsql 8 |
|---|---|---|
| Tamanho do `.exe` | 23 KB | 4,1 MB |
| Abrir a janela | 0,16 a 0,23 s | 0,14 a 0,20 s |
| Primeira conexão e consulta, com TLS | 0,11 a 0,16 s | 0,67 a 0,90 s |
| Memória, com TLS | 13 MB | 17 MB |
| Antivírus do Windows | Nada encontrado | Nada encontrado |

**O que aceitamos em troca:** o login e a leitura das mensagens são responsabilidade nossa. A criptografia não é: a da conexão é a do Windows (`SslStream`), e os cálculos do login usam as funções do .NET. Entrar com a conta do Windows (Kerberos) fica de fora.

### Como a confirmação funciona

O fluxo é o mesmo do SQL Server, mas as garantias são outras:

- **O driver nasce só para leitura.** Cada consulta vai cercada por `BEGIN READ ONLY` e `COMMIT`, na mesma ida à rede. Se o classificador errar, quem recusa a alteração é o servidor. A escrita só é liberada entre a abertura da transação do programa e o Confirmar ou Desfazer.
- **`SELECT` que altera dados,** por meio de uma função, é recusado pelo servidor (erro 25006). A tela oferece executar com confirmação.
- **Não há níveis de transação,** e um `COMMIT` no script gravaria na hora. Por isso, `BEGIN`, `COMMIT`, `ROLLBACK`, `SAVEPOINT` e semelhantes são sempre bloqueados. Dentro de uma procedure, o servidor recusa o `COMMIT`.
- **Um comando por envio.** O protocolo estendido recusa dois comandos na mesma mensagem. Se a separação por ponto e vírgula errar, dá erro, em vez de executar algo que o programa não viu.
- **`SELECT` de conferência:** um erro invalidaria a transação. Um `SAVEPOINT` antes dele preserva a alteração, e o que ele fizer é desfeito.
- **Regra adiada** (`DEFERRABLE`): o servidor só conferiria ao gravar, depois do clique em Confirmar. O programa pede a conferência antes de mostrar a faixa.
- **Alteração dentro de `WITH`:** o servidor não conta essas linhas. A tela não inventa um número.
- **Estrutura:** o PostgreSQL desfaz quase tudo, então a confirmação é a mesma. Banco inteiro, `VACUUM` e índice com `CONCURRENTLY` exigem rodar fora da transação. Nesse modo, a escrita só é liberada para o comando de estrutura: um `SELECT` no mesmo script continua cercado por `BEGIN READ ONLY`.
- **Ponto e vírgula dentro do código:** o leitor pula textos com `$$`, parênteses e, só em um `CREATE`, os blocos `BEGIN ATOMIC ... END`. É a mesma conta do `psql`.
- **Aspas:** o leitor conta com `standard_conforming_strings`. Se estiver desligado, o programa liga em cada comando.

### Conexão

- Sempre pede TLS 1.2. Os certificados seguem as regras do SQL Server. Se o servidor não tiver criptografia, a tela avisa, e continuar vale só para aquela sessão. Um servidor no próprio computador dispensa os dois avisos.
- Login por SCRAM-SHA-256, conferido com o exemplo oficial da RFC 7677, ou MD5. Se o servidor pedir a senha aberta, ela só vai com criptografia. No SCRAM, o servidor também precisa provar que conhece a senha.
- O cancelamento usa uma segunda conexão, como o protocolo manda. O comando seguinte espera o pedido chegar, para não ser cancelado no lugar do outro.
- Trocar de banco abre outra sessão, porque o PostgreSQL não muda de banco na mesma.
- `SET search_path` impede que a conexão parada feche. Se ela cair, o próximo script não roda até o usuário escolher o esquema de novo: o mesmo nome poderia ser de outra tabela.
- Números aparecem com todos os dígitos. Cada valor para em 1 MB, cortado pelo programa.

**Não testado:** Windows Server 2016, outros antivírus, servidores na nuvem e PgBouncer.

## Oracle

### Por que um driver próprio

| Opção | Por que não |
|---|---|
| Driver oficial, linha 19 | A licença é da Oracle e não é de código aberto: contraria a regra do `CLAUDE.md` e impede a assinatura da SignPath |
| Driver oficial, linha 23 | O mesmo problema, e exige .NET Framework 4.7.2, que não vem no Server 2016 |
| `System.Data.OracleClient`, do Windows | Está obsoleto e exige o cliente Oracle instalado |

O protocolo não é documentado, mas há dois drivers de código aberto que o implementam por inteiro: o python-oracledb, da própria Oracle, e o go-ora. O nosso foi escrito a partir da leitura deles, com os avisos em `LICENCAS-DE-TERCEIROS.md`. Nenhum código deles vai no `.exe`.

**O que aceitamos em troca:** uma versão futura do Oracle pode mudar algo que só um teste mostra. Por isso o GitHub Actions roda os testes em Oracle 11, 18, 21 e 23. O mínimo é o 11.2. O formato da criptografia nativa também fica por nossa conta; o AES e o SHA são os do .NET.

### Como a confirmação funciona

O fluxo é o mesmo. O que muda por baixo:

- **O driver nasce só para leitura.** Cada consulta roda em `SET TRANSACTION READ ONLY`, e o servidor recusa qualquer alteração.
- **A despedida grava.** No Oracle, encerrar a sessão do jeito normal grava o que estiver pendente. O driver desfaz antes, e só se despede se o servidor confirmar. Se a conexão cair, o servidor desfaz.
- **Comando de estrutura também grava** o que estiver pendente. Por isso ele é sempre sem volta, é recusado com alteração pendente e não roda no mesmo script que uma alteração de dados. Um `SELECT` no mesmo script continua em `SET TRANSACTION READ ONLY`.
- **Código com erro:** o servidor guarda e não avisa. Depois de criar, o programa lê `all_errors`.
- **`COMMIT` dentro de procedure:** o programa pede ao servidor que recuse (`ALTER SESSION DISABLE COMMIT IN PROCEDURE`). Nos testes, isso barrou também transação autônoma e estrutura dentro de procedure.
- **Bloco solto (`BEGIN ... END`):** o servidor não recusa. O programa bloqueia o `COMMIT` e a estrutura que consegue ler, mesmo dentro de `EXECUTE IMMEDIATE '...'`. Se o comando for montado em uma variável, só dá para avisar antes e perceber depois, pelo número da transação.
- **Um comando por envio,** separado por ponto e vírgula. Um bloco só termina em uma linha com `/` ou no fim do script.
- **`SELECT` de conferência:** fica entre um `SAVEPOINT` e um `ROLLBACK TO`, como no PostgreSQL.
- **Esquema no lugar do banco:** uma conexão do Oracle não troca de banco. A faixa de confirmação mostra o esquema da tabela ou, se ela for de outro banco, o nome do link.

### Conexão

- Login por senha, com as provas do Oracle 11 e do 12 em diante. A senha nunca vai aberta, e o servidor também precisa provar que a conhece. `SYS` não entra.
- A criptografia é pedida sempre. Veja abaixo.
- `ALTER SESSION` só aceita `CURRENT_SCHEMA` e as opções `NLS_*`. Um formato de data que se perde com a conexão impede o próximo script, como o `search_path` no PostgreSQL.
- `CLOB` e `BLOB` chegam junto da linha, até 1 MB por valor. `BFILE`, objetos e cursores aparecem só com o nome do tipo. A saída do `DBMS_OUTPUT` não aparece.

### Criptografia

O Oracle tem duas, e as duas vêm em todas as edições:

- **Nativa da Oracle:** o programa pede sempre, sem o usuário configurar nada. Aceita só AES. Ela protege de quem escuta a rede, mas não usa certificado: a única prova de que o servidor é o verdadeiro é ele conhecer a senha, no login.
- **TCPS:** o TLS 1.2 do Windows, com as mesmas regras de certificado do SQL Server. É escolhida com `tcps://` antes do nome ou pela porta 2484.

Quem confirma a criptografia nos testes é o servidor (`v$session_connect_info`). Cada situação foi testada em Oracle de verdade:

| Servidor | O que acontece |
|---|---|
| Como vem de fábrica, do 18 em diante | Conecta em AES-256, sem pergunta |
| Oracle 11 | Usa AES-256, mas combina a chave com só 512 bits, o que hoje pode ser quebrado. Avisa que a criptografia é fraca |
| Criptografia obrigatória (`REQUIRED`) | Igual aos dois primeiros |
| Criptografia recusada (`REJECTED`) | Avisa antes do login que a conexão não é criptografada |
| TCPS com certificado próprio | Avisa que não confirmou a identidade |
| TCPS que exige um certificado (wallet) em cada computador | Não conecta, com explicação |
| Só aceita o formato novo da nativa (`SQLNET.ALLOW_WEAK_CRYPTO_CLIENTS = FALSE`) | Não conecta, com explicação |

Nos avisos, "Conectar mesmo assim" vale só para aquela sessão. Um servidor no próprio computador dispensa os avisos.

**Não testado:** RAC, servidores na nuvem, Oracle 12 e 19, e bancos que não usam UTF-8.

Fontes: [Npgsql 8](https://www.npgsql.org/doc/release-notes/8.0.html), [Npgsql 9](https://www.npgsql.org/doc/release-notes/9.0.html), [pacote Npgsql](https://www.nuget.org/packages/Npgsql/8.0.9), [driver Oracle 19](https://www.nuget.org/packages/Oracle.ManagedDataAccess/19.33.0), [driver Oracle 23](https://www.nuget.org/packages/Oracle.ManagedDataAccess), [licença da Oracle](https://www.oracle.com/downloads/licenses/distribution-license.html), [python-oracledb](https://github.com/oracle/python-oracledb), [go-ora](https://github.com/sijms/go-ora).
