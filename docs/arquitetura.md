# Arquitetura e decisões

## Resumo

| Item | Escolha |
|---|---|
| Linguagem | C# |
| Plataforma | .NET Framework, alvo 4.6.2 |
| Interface | Windows Forms |
| Driver SQL Server | `System.Data.SqlClient`, que faz parte do Windows |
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

**O que aceitamos em troca:** o .NET Framework recebe correções de segurança, mas não novidades. O driver do Windows não tem o modo `Encrypt=Strict` do SQL Server 2022 (confirmado na fase 1). Se um cliente exigir, avalie `Microsoft.Data.SqlClient`.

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
│   │   ├── Profiles/          conexões salvas
│   │   └── IDatabaseProvider.cs
│   ├── Querion.UI/            só código, sem projeto: janelas, abas, editor, grade
│   ├── Querion.SqlServer/     gera Querion-SqlServer.exe
│   ├── Querion.Oracle/        fase 5
│   └── Querion.Postgres/      fase 5
├── tests/
│   ├── Querion.Core.Tests/
│   └── Querion.SqlServer.Tests/   usa LocalDB, só em Windows
├── assets/                    ícone
├── scripts/                   verificação e medição do .exe
├── docs/
│   └── releases/              texto de cada versão
└── .github/workflows/
```

**Um `.exe` por banco, um código comum.** É como uma linha de carros com o mesmo chassi e motores diferentes. `Core` e `UI` são o chassi; cada banco só implementa `IDatabaseProvider`: abrir conexão, regras do dialeto e tradução de erros. Sem isso, cada correção teria de ser feita três vezes.

**Como sai um arquivo só:** `Core` e `UI` são compilados **dentro** de cada `.exe`, incluindo os fontes no projeto (`<Compile Include="..\Querion.Core\**\*.cs" />`), e não como DLL. Isso evita ferramentas de junção de DLL, que atrapalham com antivírus. Por isso, `Core` e `UI` não têm `.csproj`: a pasta `obj` de um projeto entraria junto e quebraria a compilação.

**Testes de lógica em Linux:** `Querion.Core.Tests` inclui os mesmos fontes e compila também para .NET moderno. O que depende do Windows (DPAPI) fica atrás de interface.

**Testes em Windows:** `Querion.SqlServer.Tests` abre as telas de verdade e guarda capturas no GitHub Actions. O aviso de certificado é testado com um servidor falso, que confere se a senha foi enviada. Os testes com LocalDB são ignorados onde ele não existe, menos no GitHub, onde a falta dele é erro.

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
- **Editor próprio** (`CodeEditor`), que desenha só as linhas visíveis, direto no GDI. Num texto de 890 mil caracteres, cada letra digitada leva cerca de 12 ms. O texto, o cursor e o desfazer ficam em `Core/Editing`, sem depender da tela, e por isso são testados em qualquer sistema. Descartados: `FastColoredTextBox` (licença LGPLv3, mais exigente que a MIT, e a SignPath pede que a equipe mantenha todo o código que assina), `ScintillaNET` (precisa de DLL nativa) e `RichTextBox` (estraga o desfazer quando colore o texto).
- **Zoom do Windows:** as medidas passam por `Dpi.Px`, em vez do ajuste automático do Windows Forms, que erra em telas criadas depois da abertura. Os testes de tela rodam em 100% e em 150%.
- **Conexão parada:** fecha depois de 10 minutos. A próxima execução reconecta sozinha.
- **Início:** se o .NET Framework instalado for menor que 4.6.2, mostrar mensagem clara em vez de quebrar.
- **Projeto:** formato SDK (`Microsoft.NET.Sdk`, `net462`), com `GenerateSupportedRuntime` e `AutoGenerateBindingRedirects` em `false`, para não gerar `.config` ao lado do `.exe`. Referencie `System.Windows.Forms` com `<Reference>`, em vez de `UseWindowsForms`. Essa combinação foi testada e compila em Linux com o SDK 8; o projeto usa o SDK 10, porque o suporte do 8 acabou em 10/11/2026. Manifesto com `asInvoker` e suporte a DPI.
- **Conexões salvas:** `%APPDATA%\Querion\conexoes.json`, com a senha protegida por DPAPI (`CurrentUser`) e amarrada ao servidor e ao usuário: trocar um deles no arquivo ou na tela invalida a senha. O leitor de JSON é próprio e pequeno, porque os do .NET Framework demoram a carregar na abertura.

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

Assine toda versão com a mesma identidade e não altere o arquivo depois. Lance versões estáveis e espaçadas: arquivo novo precisa reconquistar confiança.

Fontes: [reputação no SmartScreen](https://learn.microsoft.com/windows/apps/package-and-deploy/smartscreen-reputation), [opções de assinatura](https://learn.microsoft.com/windows/apps/package-and-deploy/code-signing-options), [países do Artifact Signing](https://learn.microsoft.com/azure/artifact-signing/quickstart), [termos da SignPath Foundation](https://signpath.org/terms), [Certum](https://shop.certum.eu/open-source-code-signing-on-simplysign.html).

## Como publicar uma versão

1. Escreva o texto em `docs/releases/<tag>.md`, no modelo do `CLAUDE.md`, sem a linha do SHA-256. O fluxo acrescenta essa linha.
2. Depois do teste do dono, leve a `develop` para a `main` por pull request.
3. Crie a tag no commit da `main` e envie. O GitHub Actions compila, verifica e publica. Versões 0.x saem como pré-lançamento.

Mudar o fluxo de release em um pull request roda um ensaio, que faz tudo menos publicar.

## Revisão de segurança

O que foi conferido antes da versão 1.0, e os limites que ficam:

- **Leitura do script:** um teste compara o programa com um SQL Server de verdade, caractere por caractere, para garantir que o servidor não enxergue um comando que o programa não viu.
- **Senha:** fica em `SecureString` e fora da string de conexão. O campo de senha do Windows Forms ainda cria um texto comum na memória por um instante; não há como evitar.
- **CSV:** os valores saem como estão no banco. Um texto que começa com `=` pode ser lido como fórmula pelo Excel, como acontece com o CSV de qualquer ferramenta. Trocar o valor evitaria isso, mas estragaria o dado para quem vai importá-lo.
- **Procedure:** o que ela grava por conta própria não dá para impedir, só avisar antes e perceber depois.

## Riscos já conhecidos para Oracle e PostgreSQL

- **Oracle:** o driver oficial dispensa instalar cliente Oracle, mas a versão atual exige .NET Framework 4.7.2, que não vem no Server 2016. A licença dele é da Oracle, não é código aberto, então a assinatura gratuita da SignPath provavelmente não vale para esse `.exe`.
- **PostgreSQL:** o driver Npgsql só funciona com .NET Framework até a versão 8; a atual é a 11. Será preciso escolher entre ficar na 8 ou usar outra base nesse `.exe`.
- Nos dois, o driver é uma DLL que precisa ser embutida, então o arquivo será maior que o do SQL Server.
