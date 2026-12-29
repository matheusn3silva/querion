# Telas do Querion

Referência visual. As imagens são da versão 1.0 e estão em `docs/telas/`, em 1120 × 700 pixels, com zoom de 100%.

Vale a intenção, não o pixel: use controles do Windows Forms, sem imitar sombra ou canto arredondado. Se algo aqui contrariar `docs/especificacao.md`, pare e pergunte ao dono.

## Telas

| Imagem | O que mostra | Fase |
|---|---|---|
| `01-primeiro-uso.png` | Sem conexão salva: só o formulário, com o cursor em Servidor | 2 |
| `02-conexoes-salvas.png` | Lista à esquerda, formulário à direita. Escolher uma preenche tudo e põe o cursor na senha | 2 |
| `03-servidor-nao-confirmado.png` | Certificado não confiável. O formulário fica travado até a escolha | 2 |
| `04-consulta.png` | Tela principal | 2 |
| `05-executando.png` | Linhas chegando, barra de progresso fina e só **Parar** ativo | 2 |
| `06-varios-resultados.png` | Escolha do resultado, aviso de limite e menu do botão direito | 2 |
| `07-erro.png` | Erro em português, texto original abaixo e linha marcada no editor | 2 |
| `08-confirmar-ou-desfazer.png` | Alteração feita e ainda não gravada, com contagem | 3 |
| `08b-conferir-com-select.png` | `SELECT` na mesma aba, para ver as linhas antes de confirmar | 3 |
| `09-update-sem-where.png` | Aviso antes de executar. `DELETE` e `EXEC` usam o mesmo formato | 3 |
| `10-comando-bloqueado.png` | Comando recusado. Desde os comandos de estrutura, só `SHUTDOWN` e semelhantes chegam aqui | 3 |
| `11-fechar-com-pendencia.png` | Fechar aba, ou o programa, com alteração pendente | 3 |

## Estrutura da janela

De cima para baixo, em pixels a 100%:

| Parte | Altura | Controle |
|---|---|---|
| Abas | 36 | Controle próprio, desenhado em `OnPaint`. O `TabControl` não aceita cor nem botão de fechar |
| Barra de comandos | 46 | `ToolStrip` ou painel com botões planos |
| Editor | 176, ajustável | Editor da fase 2, com número de linha |
| Faixa de confirmação | 70, só quando há pendência | Painel entre o editor e o resultado |
| Resultado e Mensagens | 34 | Duas abas simples |
| Grade ou mensagens | O resto | `ResultGrid` |
| Rodapé | 28 | `StatusStrip` |

- **A tela de conexão vive dentro de uma aba**, chamada "Nova conexão". Ao conectar, a mesma aba vira consulta. O botão "Trocar conexão" deixa de existir.
- O nome da aba é `conexão · usuário`. Da segunda em diante, com a mesma conexão, recebe `(2)`, `(3)`.
- O painel de tabelas e scripts fica à esquerda, entre as abas e o rodapé, com 280 de largura, ajustável. Ele só aparece em aba conectada, com o traço da cor da conexão em cima.
- Na barra de comandos, os botões Tabelas, Scripts e Atalhos ficam à direita. Em janela estreita, somem um a um; as teclas continuam funcionando.
- O botão **+** abre uma aba "Nova conexão". Quando as abas não couberem na largura, role a faixa; não quebre em duas linhas.

## Cor de cada conexão

A cor aparece em três lugares: na bolinha da aba, no traço acima da aba ativa e no **rodapé inteiro**. O rodapé é o sinal mais forte para não confundir um cliente com outro.

| Nome | Cor |
|---|---|
| Azul | `#3B6EA8` |
| Verde | `#2E7D5B` |
| Roxo | `#7A5BA6` |
| Ocre | `#946010` |
| Rosa | `#A84B7E` |
| Cinza (sem conexão ou não salva) | `#5F6875` |

Vermelho fica fora da lista de propósito: ele significa perigo. A cor nunca é o único sinal; o nome da conexão está sempre escrito.

## Cores e fontes

| Uso | Valor |
|---|---|
| Fundo, superfície, texto, borda, destaque, perigo | As de `Theme.cs`, sem mudança |
| Texto secundário | `#5F6875`. O `#7A828E` atual tem contraste 3,7 e fica difícil de ler; o mínimo recomendado é 4,5 |
| Borda de campo e botão | `#C9CFD8` |
| Faixa das abas | `#E9ECF1` |
| Cabeçalho da grade | `#F1F3F6` |
| Aviso: fundo e borda | `#FFF3D9` e `#E2BE74` |
| Linha com erro | `#FBE9E7` |
| Linha atual do editor | `#F3F6FA` |
| SQL: comando, texto, número, comentário | `#2C5C93` seminegrito, `#8F5B13`, `#2A7354`, `#66707D` |
| Interface | Segoe UI, 9,75 pontos |
| Editor | Cascadia Mono ou Consolas, 10,5 pontos |

## Regras de comportamento

- **Em aviso, o botão azul é sempre o caminho seguro.** Ele já vem com o foco. Nas janelas de aviso, Enter e Esc levam a ele. Na faixa de confirmação, só Enter com o foco no botão: Esc continua sendo parar a execução. O caminho arriscado tem só contorno, vermelho quando atinge a tabela inteira.
- **No aviso de algo sem volta que apaga dados,** há um campo para escrever o nome. O foco começa nele, o botão vermelho fica desligado até o nome conferir, e Enter volta ao editor enquanto isso.
- O botão diz o que faz, com o número: "Confirmar 12 linhas", e não "OK".
- Com alteração pendente, o botão vira **Executar SELECT**, **Banco** fica travado, e a aba mostra "pendente", mesmo quando não é a ativa.
- A contagem continua se o usuário trocar de aba. Ao zerar, desfaz e avisa em Mensagens.
- `NULL` em itálico e cor secundária. Texto vazio fica vazio. Números à direita.
- **Exportar CSV** grava as linhas que estão na grade. Se o resultado parou no limite, o menu diz a quantidade: "Exportar 1.000 linhas para CSV…".
- "Copiar com cabeçalho" usa Ctrl+Shift+C.
- Mensagem de erro sempre tem três partes: o que houve, o que fazer e o texto original do servidor.
- "Ir para a linha" põe o cursor na linha do editor. Some quando o erro não informa a linha.
- Os dados das imagens são inventados.

## Conferir com SELECT antes de confirmar

Decisão do dono: com alteração pendente, a aba aceita `SELECT`, para ver as linhas antes de gravar.

- Só roda script em que **todos** os comandos são `Select` no `SqlClassifier`. Qualquer outro é recusado sem executar nada: "Confirme ou desfaça a alteração antes. Para conferir, selecione só o SELECT."
- Roda na mesma conexão e na mesma transação, então já mostra os valores novos. A tela avisa: "Este resultado já inclui a alteração, que ainda não foi gravada."
- A contagem de 2 minutos não para nem recomeça. Ao zerar com um `SELECT` em andamento, cancele o `SELECT` primeiro e depois desfaça.
- **Desfazer** e **Confirmar** durante um `SELECT` também o cancelam antes.

### Cuidado: o SELECT pode desfazer a alteração

Com `SET XACT_ABORT ON`, um erro ou cancelamento no `SELECT` derruba a transação inteira. Como atingir o limite de linhas cancela a leitura, um `SELECT` com mais de 1.000 linhas desfaria a alteração sem o usuário perceber. Medido no SQL Server 2022, com um `UPDATE` pendente:

| O que acontece no `SELECT` | `XACT_ABORT ON` | `XACT_ABORT OFF` |
|---|---|---|
| Termina normal | Alteração preservada | Preservada |
| Para no limite de linhas, ou o usuário cancela | **Desfeita** | Preservada |
| Tabela ou coluna inexistente | **Desfeita** | Preservada |
| Divisão por zero | **Desfeita** | Preservada |
| Erro de sintaxe | Preservada | Preservada |
| Conversão inválida, como texto para número | **Desfeita** | **Desfeita** |

Por isso:

1. Execute `SET XACT_ABORT OFF` antes do `SELECT` de conferência. A alteração em si continua usando `ON`.
2. Depois de **todo** `SELECT` de conferência, com sucesso ou erro, leia `@@TRANCOUNT` e `XACT_STATE()`.
3. Se a transação não existe mais, tire a faixa e avise: "A consulta falhou e o servidor desfez a alteração. Nada foi gravado."
4. Se `XACT_STATE()` for `-1`, só resta desfazer: desabilite **Confirmar** e explique.

Cada linha dessa tabela deve virar um teste em LocalDB. A medição usou outro driver; o teste confirma o mesmo com `System.Data.SqlClient`.

Outra aba que leia as mesmas linhas pode ficar esperando até a decisão. É o comportamento normal do banco, não um travamento do Querion.
