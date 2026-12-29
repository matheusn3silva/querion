## Querion para Oracle 1.2.0

O arquivo ainda não tem assinatura digital, então o Windows pode avisar que o editor é desconhecido.

**Novidades**
- Cria, altera e apaga tabelas, views, procedures, functions, packages, triggers e índices. No Oracle isso não tem volta, então o aviso vem sempre antes; para apagar dados, o programa pede o nome por escrito.
- Quando uma procedure, function, package ou trigger é criada com erro, mostra o erro e a linha.
- A árvore de tabelas (F8) mostra esquemas, tabelas, colunas, chaves, índices, packages e sequences. Enter abre as primeiras linhas de uma tabela ou o código de uma procedure.
- Scripts salvos (F9) guardam os comandos que você mais usa, e cada um pode ter a própria tecla.
- O botão Atalhos troca as teclas do programa.

**Limites desta versão**
- Não conecta com o usuário SYS nem em servidor que exige um certificado (wallet) em cada computador.
- Não conecta em servidor configurado para aceitar só o formato mais novo da criptografia da Oracle.
- Um bloco `BEGIN ... END` que monta um `COMMIT` dentro de um texto pode gravar antes da sua confirmação. O programa avisa antes de executar um bloco.
