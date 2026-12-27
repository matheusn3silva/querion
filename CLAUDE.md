# Querion

Cliente SQL portátil para Windows: um único `.exe`, sem instalação, para abrir em servidores e máquinas de clientes que não têm SSMS nem SQL Developer. Conecta, consulta e altera dados. Não é um administrador de banco.

Leia antes de codificar:
- `docs/especificacao.md`: o que o programa faz, telas e critérios de aceite
- `docs/arquitetura.md`: tecnologia, estrutura do código e motivos de cada decisão
- `docs/fases.md`: ordem de construção. Trabalhe uma fase por vez

## Prioridades, nesta ordem

1. Segurança dos dados do cliente
2. Velocidade: abrir rápido e nunca travar a tela
3. Simplicidade: na dúvida, deixe de fora

## Regras que não mudam

- **Um `.exe` só.** Sem instalador, sem DLL ao lado, sem `.config`, sem extrair arquivos para disco.
- **Sem dependência nova** sem aprovação do dono do projeto. A versão SQL Server usa só o que vem no Windows.
- **Código aberto, licença MIT.** Só inclua código de terceiros com licença de código aberto compatível, e mantenha o aviso de licença dele. Um componente proprietário faz o projeto perder a assinatura gratuita.
- **Nada que pareça malware para o antivírus:** sem compactador (UPX), sem ofuscador, sem pedir administrador, sem baixar código, sem autoatualização.
- **Rede:** o programa só fala com o banco que o usuário indicou. Sem telemetria.
- **Senha:** nunca em texto puro, log, mensagem de erro ou linha de comando. Salvar é opcional e usa DPAPI do usuário do Windows.
- **Tela nunca congela:** toda operação de banco é assíncrona e pode ser cancelada.
- **Toda alteração de dados passa pelo fluxo de confirmação** de `docs/especificacao.md`. Não crie atalho que pule esse fluxo.
- **Na dúvida sobre um comando SQL, trate como perigoso** e peça confirmação.

## Este repositório é público

Nunca envie nome de cliente, servidor, IP, usuário, string de conexão, resultado de consulta real ou print com dados reais. Use `servidor-exemplo` e dados inventados, inclusive em testes, issues e mensagens de commit.

## Compilar e testar

```bash
dotnet build -c Release
dotnet test
```

- Compila em Linux e Windows. O programa só **abre** em Windows.
- Testes de lógica rodam em qualquer sistema. Testes com banco (LocalDB) e captura de tela rodam no GitHub Actions, em Windows.
- Se você está em Linux, diga que a interface não foi aberta. Não afirme que uma tela funciona sem ter visto a captura do Actions ou o retorno do dono.

## Git

| Branch | Uso |
|---|---|
| `main` | Só versão publicada. Nunca recebe commit direto |
| `develop` | Integração do que já está pronto |
| `feature/<nome>` | Funcionalidade nova, sai de `develop` |
| `fix/<nome>` | Correção, sai de `develop` |
| `hotfix/<nome>` | Correção urgente de versão publicada, sai de `main` e volta para `main` e `develop` |

- Commits em português, curtos, no formato `tipo: o que mudou` (`feat`, `fix`, `docs`, `test`, `refactor`, `build`).
- `feature` e `fix` entram em `develop` por pull request com o CI verde.
- `develop` só vai para `main` depois que o dono testar o `.exe` em um Windows real.
- Nunca use `push --force` em `main` ou `develop`.
- Commits, pull requests e releases não levam assinatura nem menção a IA.

## Releases

Tag por produto: `sqlserver-v1.0.0`, depois `oracle-v1.0.0` e `postgres-v1.0.0`. O GitHub Actions compila e anexa o `.exe`; nunca anexe um arquivo compilado à mão.

Texto para quem usa, não para quem programa. No máximo cinco itens por seção, e omita seção vazia:

```markdown
## Querion para SQL Server 1.1.0

**Novidades**
- Agora dá para exportar o resultado para CSV.

**Correções**
- A janela não trava mais quando a conexão cai.

SHA-256: <hash do .exe>
```
