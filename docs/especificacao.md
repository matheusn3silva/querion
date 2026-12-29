# Especificação do Querion

Descreve a versão para SQL Server. O que muda está em seções próprias: [PostgreSQL](#o-que-muda-no-postgresql) e [Oracle](#o-que-muda-no-oracle).

## Para que serve

Você está no servidor de um cliente sem SSMS e precisa consultar ou corrigir um dado agora. Copia um `.exe`, abre, conecta e resolve.

**Fora:** janelas de criação de tabela, de backup e de outras tarefas de administração (tudo isso é feito por comando), plano de execução, edição direto na grade, autocompletar, tema escuro.

## Tela

```
┌──────────────────────────────────────────────────────────────────┐
│ ● Cliente A · sa │ ● Cliente A · sa (2) │ ● Cliente B · leitura │+│
├──────────────────────────────────────────────────────────────────┤
│ ▶ Executar  ■ Parar    Banco: [Vendas ▾]                         │
├──────────────────────────────────────────────────────────────────┤
│ 1  SELECT TOP 50 *                                               │
│ 2  FROM Pedidos                                                  │
│ 3  WHERE Status = 'ABERTO'                                       │
├──────────────────────────────────────────────────────────────────┤
│ Resultado │ Mensagens                                            │
│ Id    │ Cliente      │ Status │ Valor                            │
│ 1041  │ Exemplo Ltda │ ABERTO │ 350,00                           │
├──────────────────────────────────────────────────────────────────┤
│ servidor-exemplo · sa · Vendas          50 linhas · 0,12 s       │
└──────────────────────────────────────────────────────────────────┘
```

O desenho de cada tela está em [telas.md](telas.md).

- Fonte da interface: Segoe UI. Editor: Cascadia Mono quando o Windows tiver (vem no 11); senão, Consolas. Nenhuma fonte é embutida.
- Tema claro e suave: fundo `#F7F8FA`, superfície `#FFFFFF`, texto `#2B2F36`, borda `#E3E6EB`, destaque `#3B6EA8`, perigo `#B4483F`.
- Poucos botões. Tudo o que é frequente tem atalho.

| Atalho | Ação |
|---|---|
| F5 ou Ctrl+Enter | Executa a seleção; sem seleção, executa tudo |
| Esc | Cancela a execução |
| Ctrl+T | Nova aba com a mesma conexão |
| Ctrl+Shift+T | Nova aba com outra conexão |
| Ctrl+W | Fecha a aba |
| Ctrl+Tab e Ctrl+Shift+Tab | Próxima aba e aba anterior |
| F8 | Mostra ou esconde as tabelas |
| F9 | Mostra ou esconde os scripts salvos |
| Ctrl+S | Salva o script |
| Ctrl+E | Exporta o resultado para CSV |
| Ctrl+C e Ctrl+Shift+C, na grade | Copia as células, sem e com cabeçalho |

O botão **Atalhos** troca essas teclas, menos as da grade, e liga uma tecla a um script salvo. Teclas que o editor ou o Windows já usam são recusadas, e uma tecla nunca fica com duas ações. As trocas valem para os três programas; as teclas de scripts, só para o programa em que foram criadas.

## Conexão

- Campos: servidor, banco (opcional), autenticação (Windows ou SQL), usuário e senha.
- O campo Servidor vazio mostra como informar a porta: `servidor,porta`. O Querion também aceita `servidor:porta`.
- **Salvar a conexão** guarda servidor, usuário e cor. **Salvar a senha** é uma opção separada, desmarcada por padrão. As duas só acontecem depois que a conexão funciona.
- A conexão usa criptografia e valida o certificado. Muitos servidores internos usam certificado próprio e vão falhar nessa validação. Nesse caso, mostre: "Não foi possível confirmar a identidade deste servidor", com **Cancelar** (padrão) e **Conectar mesmo assim**. Nunca aceite em silêncio.
- Erros em português claro, com o texto original do SQL Server disponível logo abaixo.

## Abas e vários usuários

- Cada aba tem a **própria conexão**. Transação ou tabela temporária de uma aba não aparece em outra.
- É possível ter abas com o mesmo usuário ou com usuários e servidores diferentes ao mesmo tempo.
- Cada conexão salva tem uma cor, exibida na aba e na barra inferior, para não confundir cliente A com cliente B.
- A conexão só abre quando a aba executa algo. Depois de 10 minutos parada, sem transação e sem tabela temporária, ela fecha; reabre sozinha no próximo comando.
- Fechar aba com transação aberta exige escolher entre confirmar e desfazer.

## Consultas

- Mostra as primeiras linhas assim que chegam, sem esperar o fim.
- Para em 1.000 linhas por padrão e avisa: "Mostrando as primeiras 1.000 linhas". O limite pode mudar por aba. Ao parar, cancela a leitura no servidor.
- Aceita vários resultados e scripts com `GO`.
- `NULL` aparece diferente de texto vazio.
- Copia células com ou sem cabeçalho e exporta para CSV em UTF-8. A cópia e o arquivo levam o valor inteiro, mesmo quando a grade o mostra encurtado.

## Tabelas

Um painel à esquerda, fechado ao abrir o programa, mostra o que há no servidor.

- Bancos, tabelas, views, procedures, functions, triggers e, onde existem, packages e sequences. Em cada tabela, as colunas, as chaves, os índices e as triggers.
- Cada pasta só é lida quando o usuário a abre. F5 lê de novo. O filtro procura em tudo que já foi lido.
- Enter ou dois cliques em uma tabela ou view mostram as primeiras 1.000 linhas. Em uma procedure, function, package ou trigger, abrem o código, sem executar.
- O código abre pronto para mudar: com `ALTER` no SQL Server e com `CREATE OR REPLACE` nos outros.
- O menu do botão direito escreve no editor um modelo de tabela, coluna, índice, view, procedure, function, trigger ou banco. Ele não executa nada.
- Depois de um comando que muda a estrutura, a árvore e a lista de bancos são lidas de novo.
- O texto do usuário nunca é trocado. Se a aba já tem algo escrito, abre outra com a mesma conexão.
- A árvore usa uma conexão própria, que só lê e nunca entra na transação do usuário. Todas as abas da mesma conexão usam a mesma árvore.
- O servidor mostra a cada usuário só o que ele pode ver.

## Scripts salvos

- Ctrl+S salva o texto da aba com um nome. O painel Scripts lista, abre, renomeia e exclui.
- **Abrir um script só o escreve no editor.** Quem executa é o usuário, com as mesmas regras de confirmação.
- São arquivos `.sql` comuns, em UTF-8, em uma pasta que o usuário pode trocar, inclusive por uma no pen drive. Cada programa tem a sua pasta.
- Salvar por cima de outro script pergunta antes.

## Alterações de dados

| Tipo de comando | Comportamento |
|---|---|
| `SELECT` | Executa direto |
| `DECLARE`, `USE` e `SET NOCOUNT` | Executa direto, sem aviso: não alteram dados |
| `INSERT`, `UPDATE`, `DELETE`, `MERGE` | Executa dentro de transação e pede confirmação |
| `UPDATE` ou `DELETE` sem `WHERE` | Aviso forte **antes** de executar; depois, o fluxo normal |
| `EXEC` de procedure | Avisa que não dá para prever o efeito; depois, o fluxo normal |
| `CREATE`, `ALTER`, `DROP`, `TRUNCATE`, `GRANT` e semelhantes | Veja [Estrutura](#estrutura) |
| Qualquer comando que só atinge tabela temporária | Executa direto: não é dado do cliente |
| Não reconhecido | Tratado como `EXEC` |

Fluxo de confirmação:

1. O programa abre a transação e executa.
2. Mostra uma faixa: "**12 linhas** serão alteradas em **Vendas** (Cliente A)", com **Desfazer** (padrão) e **Confirmar**.
3. A faixa tem contagem de 2 minutos. No fim do tempo, desfaz sozinha.

O tempo limite existe porque a transação aberta segura as linhas alteradas: o sistema do cliente pode ficar esperando por elas.

Script que já controla transação passa pelo mesmo fluxo:

- O programa abre a transação dele **por fora**, antes do script. Assim, o `COMMIT` do script não grava de verdade: quem grava é o botão **Confirmar**.
- `BEGIN TRAN` sem `COMMIT` deixa a transação aberta. O programa mostra "Transação aberta" enquanto ela existir, com **Desfazer** e **Confirmar**.
- `COMMIT` sem um `BEGIN TRAN` antes dele no mesmo script é bloqueado, porque gravaria sem confirmação.
- Alteração de dados depois de um `ROLLBACK` no mesmo script é bloqueada: o `ROLLBACK` encerra também a transação do programa, e o que vem depois seria gravado direto.
- Se um lote separado por `GO` falhar, os seguintes não rodam, pelo mesmo motivo.
- `BEGIN TRAN`, `COMMIT` ou `ROLLBACK` no mesmo lote que `WHILE` ou `GOTO` é bloqueado, porque não dá para contar quantas vezes ele vai rodar.
- Se nenhuma linha mudou, o programa desfaz e avisa, sem pedir confirmação.

Para a confirmação dizer a verdade:

- O aviso e a faixa citam o banco **alterado**, e não o da aba. Vale para `USE Financeiro` e para `UPDATE Financeiro.dbo.Contas`. Se forem vários, cita todos.
- `SET NOCOUNT ON` é enviado como `OFF`. Ligado, ele esconderia quantas linhas mudaram, e não tem outro efeito.
- Com alteração pendente, `USE` é recusado.
- Os outros comandos `SET` continuam com aviso.

Uma procedure com `COMMIT` próprio pode gravar antes da confirmação. O aviso de `EXEC` precisa dizer isso. Se a transação do programa não existir mais no fim da execução, mostre que os dados podem já ter sido gravados, em vez da faixa de confirmação.

### Estrutura

Criar, mudar ou apagar tabelas, índices, views, procedures, functions, triggers, permissões e bancos. O que decide o caminho é se o servidor consegue desfazer.

| Tipo de comando | Comportamento |
|---|---|
| O servidor consegue desfazer | O fluxo de confirmação normal. A faixa diz o que foi feito: "**CREATE TABLE dbo.Pedidos** em **Vendas** (Cliente A)" |
| Consegue desfazer, mas apaga dados: `DROP TABLE`, `TRUNCATE`, apagar coluna | Aviso forte **antes**; depois, o fluxo normal |
| Não consegue desfazer: `CREATE`, `ALTER` e `DROP DATABASE`, `BACKUP`, `RESTORE`, `KILL`, `DBCC`, `sp_configure` | Aviso **antes**, dizendo que não há volta. Depois de autorizado, vale na hora, sem faixa |
| Não consegue desfazer e apaga dados: `DROP DATABASE`, `RESTORE DATABASE` | O mesmo aviso, e o botão só libera quando o usuário escreve o nome do que vai apagar |
| `SHUTDOWN` | Bloqueado |

- **O que não tem volta não se mistura.** Um script com `BACKUP` e `DELETE`, por exemplo, é recusado inteiro: um vale na hora, e o outro espera a confirmação.
- Com alteração pendente, nenhum comando de estrutura roda.
- Se o servidor recusar um comando por causa da transação, nada é gravado, e a tela oferece **Executar sem poder desfazer**. Esse botão mostra o aviso, como os outros.
- Uma procedure, function, view ou trigger ocupa o lote inteiro. O que está escrito dentro dela não roda na criação e não gera aviso.
- Se o código novo tiver um erro, a mensagem aponta a linha do editor.
- Antes de um comando em um banco inteiro, a árvore fecha a conexão dela: um banco com alguém conectado não pode ser apagado.
- Cancelar um comando sem volta não garante que nada mudou, e a mensagem diz isso.

> Esse filtro evita **acidentes**. Ele não é barreira contra quem quer burlar: uma procedure pode apagar qualquer coisa. A proteção de verdade é a permissão do usuário no banco.

## O que muda no PostgreSQL

As telas, os atalhos, as abas e o fluxo de confirmação são os mesmos.

| Assunto | No PostgreSQL |
|---|---|
| Login | Só usuário e senha do PostgreSQL |
| Servidor | Aceita porta, como `servidor-exemplo:5433`. Sem ela, usa 5432. Sem banco, abre o `postgres` |
| Servidor sem criptografia | Avisa, com **Cancelar** (padrão) e **Conectar mesmo assim**. Se ele pedir a senha aberta, não conecta |
| Separação dos comandos | Ponto e vírgula, em vez de `GO`. Cada comando é enviado sozinho, e se um falhar os seguintes não rodam |
| `SELECT` que altera dados | O servidor recusa. A tela explica e oferece **Executar com confirmação** |
| `BEGIN`, `COMMIT`, `ROLLBACK`, `SAVEPOINT` | Sempre bloqueados: quem abre e grava é o programa |
| `CALL`, `DO` e `EXECUTE` | Avisa que não dá para prever o efeito; depois, o fluxo normal. Uma procedure com `COMMIT` dá erro e nada é gravado |
| Estrutura | Dá para desfazer, com a faixa. Sem volta: banco inteiro, `VACUUM`, `ALTER SYSTEM`, `TABLESPACE` e índice com `CONCURRENTLY` |
| Tabela temporária | Fluxo normal. Se a conexão cair, o próximo script é recusado, porque a tabela sumiu |
| `COPY` e `LOAD` | Bloqueados |
| `SET search_path` | Executa direto. Se a conexão cair, o próximo script é recusado, porque o esquema escolhido se perdeu |
| Outros `SET` | Aviso e fluxo normal |
| Comandos do `psql`, como `\d` | Recusados, com explicação |
| Conexões salvas | Arquivo separado do SQL Server |

## O que muda no Oracle

Vale o que está acima para o PostgreSQL sobre `SELECT` que altera dados, comandos de transação e conexões salvas. O resto:

| Assunto | No Oracle |
|---|---|
| Versão | 11.2 em diante |
| Login | Só usuário e senha do Oracle. O usuário `SYS` não entra |
| Servidor | Aceita porta, como `servidor-exemplo:1521`. Sem ela, usa 1521. Com `tcps://` antes do nome, usa TCPS, na porta 2484 |
| Serviço | Obrigatório, no campo próprio ou depois da barra, como `servidor-exemplo:1521/ORCL` |
| Criptografia | Pedida sempre. Se o servidor recusar ou se ela for fraca, avisa, com **Cancelar** (padrão) e **Conectar mesmo assim**. No TCPS, valida o certificado. A senha nunca vai aberta |
| Lista de bancos e árvore de tabelas | Mostram os esquemas. Escolher um muda onde o servidor procura as tabelas |
| Separação dos comandos | Ponto e vírgula. Um bloco de PL/SQL só termina em uma linha com `/` ou no fim do script |
| Bloco `BEGIN ... END` e `CALL` | Avisa que não dá para prever o efeito; depois, o fluxo normal. Um `COMMIT` ou comando de estrutura escrito no bloco é bloqueado |
| Estrutura | **Nada tem volta:** o Oracle grava cada comando na hora. O aviso vem sempre antes. `DROP TABLE`, `DROP USER`, `TRUNCATE`, `PURGE` e apagar coluna pedem o nome por escrito |
| Procedure, function, package e trigger | O código vai até uma linha com `/`. O servidor o guarda mesmo com erro, então o programa pergunta a ele e mostra o erro e a linha |
| Procedure com `COMMIT` | O servidor recusa e nada é gravado |
| `ALTER SESSION` | Só `CURRENT_SCHEMA` e as opções `NLS_*`, uma por comando. As outras são bloqueadas |
| Faixa de confirmação | Diz o esquema da tabela alterada. Se ela for de outro banco, diz o nome do link |
| Comandos do SQL*Plus, como `EXEC` e `SET SERVEROUTPUT` | Recusados, com explicação |

## Critérios de aceite

| Item | Meta |
|---|---|
| Tamanho do `.exe` | Sem limite fixo. O que importa é abrir rápido e gastar pouca memória em computador fraco |
| Abrir a janela (segunda abertura, PC comum) | Até 1 segundo |
| Memória parado, uma aba | Até 60 MB |
| Cancelar consulta longa | Tela livre em até 1 segundo |
| 5 abas com 3 usuários diferentes | Sem mistura de conexão |
| Rodar sem administrador | Sim |
| Arquivos deixados no computador | Só o que o usuário mandou salvar: conexões, scripts e atalhos |

As metas de tempo e memória são ponto de partida. Meça na fase 1 e ajuste com o dono se alguma não for realista.
