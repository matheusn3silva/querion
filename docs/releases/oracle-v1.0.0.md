## Querion para Oracle 1.0.0

Primeira versão para Oracle: consulta e corrige dados sem instalar nada, nem o cliente da Oracle. Funciona com servidores a partir da versão 11.2.

O arquivo ainda não tem assinatura digital, então o Windows pode avisar que o editor é desconhecido.

**Novidades**
- Altera dados com confirmação: mostra quantas linhas mudaram antes de gravar e, sem resposta em 2 minutos, desfaz sozinho.
- Avisa antes de um `UPDATE` ou `DELETE` sem `WHERE` e bloqueia comandos que mudam a estrutura do banco.
- Explica em português os erros mais comuns e mostra a linha de cada um.
- Trabalha com várias abas, cada uma com a própria conexão, e salva as conexões que você mais usa.
- Copia os resultados e exporta para CSV.

**Limites desta versão**
- A conexão ainda não usa criptografia. Fora do seu computador, o programa avisa antes de conectar; a senha nunca é enviada aberta.
- Não conecta em servidor que exige criptografia nem com o usuário SYS.
- Um bloco `BEGIN ... END` que monta um `COMMIT` dentro de um texto pode gravar antes da sua confirmação. O programa avisa antes de executar um bloco.
