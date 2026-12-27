# Fases de construção

Uma fase por sessão do Claude Code. Cada uma termina com algo que dá para testar. Só avance depois de validar a anterior.

Para iniciar, copie o texto do quadro da fase.

## Fase 0: Fundação

```
Leia o CLAUDE.md e a pasta docs. Execute a fase 0 de docs/fases.md.
```

- Branch `develop`, solução, projetos, `.gitignore` e `README.md` (a `LICENSE` já existe)
- GitHub Actions em Windows: compila, testa e guarda o `.exe` como artefato
- Fluxo de release acionado por tag, com SHA-256
- Verificação no CI: a saída tem um único `.exe`, sem DLL nem `.config`

**Pronto quando:** o `.exe` baixado do Actions abre uma janela vazia em um Windows real.

## Fase 1: Conectar e consultar

```
Leia o CLAUDE.md e a pasta docs. Execute a fase 1 de docs/fases.md. Não implemente abas nem escrita ainda: bloqueie tudo que não for SELECT.
```

- Leitor de SQL e classificador, com os casos obrigatórios da arquitetura
- Tela de conexão (Windows e SQL), criptografia e aviso de certificado
- Uma tela de consulta: executar, cancelar, limite de linhas, grade virtual
- Medição de tempo de abertura, memória e tamanho

**Pronto quando:** você consulta um banco de teste, cancela uma consulta longa sem travar e as metas foram medidas.

**Em seguida:** publique `sqlserver-v0.1.0` como pré-lançamento e peça a assinatura gratuita, porque a aprovação pode demorar. Se for negada por falta de reputação, siga com o plano B de `docs/arquitetura.md`.

## Fase 2: Abas, várias conexões e visual

```
Leia o CLAUDE.md e a pasta docs. Execute a fase 2 de docs/fases.md. Traga capturas de tela do GitHub Actions.
```

- Abas com conexão própria, cores e atalhos
- Conexões salvas e senha opcional com DPAPI
- Editor com colorido de SQL, visual definitivo e aparência em telas com zoom de 100% e 150%
- Copiar e exportar CSV

**Pronto quando:** cinco abas com três usuários funcionam juntas, sem misturar.

## Fase 3: Alterações com segurança

```
Leia o CLAUDE.md e a pasta docs. Execute a fase 3 de docs/fases.md. Escreva os testes do fluxo de confirmação antes do código.
```

- `INSERT`, `UPDATE`, `DELETE` e `MERGE` com confirmar e desfazer
- Aviso de `UPDATE` e `DELETE` sem `WHERE`, `EXEC` e bloqueio de estrutura
- Scripts com `BEGIN TRAN`, `COMMIT`, `ROLLBACK` e `GO` sem furar a confirmação
- Desfazer automático em 2 minutos, ao fechar a aba e ao cair a conexão

**Pronto quando:** os testes em LocalDB provam que nada é gravado sem confirmação.

## Fase 4: Versão 1.0

```
Leia o CLAUDE.md e a pasta docs. Execute a fase 4 de docs/fases.md. Faça uma revisão de segurança antes de preparar a release.
```

- Revisão de segurança e teste em Windows 10, 11, Server 2016, 2019 e 2022
- Assinatura no fluxo de release, por SignPath ou pelo plano B. Se nenhuma sair a tempo, o dono decide entre esperar e publicar sem assinatura
- Release `sqlserver-v1.0.0`

**Pronto quando:** o `.exe` roda em um servidor sem SSMS e, se assinado, as propriedades do arquivo mostram o editor.

## Fase 5: PostgreSQL

- Driver próprio, sem dependência nova; os motivos estão em "PostgreSQL", em `docs/arquitetura.md`
- Mesmo fluxo de confirmação, com as garantias do próprio servidor
- Release `postgres-v1.0.0`

**Pronto quando:** os testes provam que nada é gravado sem confirmação e o dono usa o `.exe` em um Windows real.

## Fase 6: Oracle

- Driver próprio, sem dependência nova; os motivos estão em "Oracle", em `docs/arquitetura.md`
- Oracle 11.2 em diante, com o mesmo fluxo de confirmação
- Release `oracle-v1.0.0`

**Pronto quando:** os testes provam que nada é gravado sem confirmação e o dono usa o `.exe` em um Windows real.
