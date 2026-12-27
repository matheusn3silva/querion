## Querion para PostgreSQL 1.0.0

Primeira versão para PostgreSQL: consulta e corrige dados sem instalar nada. Funciona com servidores a partir da versão 9.6.

O arquivo ainda não tem assinatura digital, então o Windows pode avisar que o editor é desconhecido.

**Novidades**
- Altera dados com confirmação: mostra quantas linhas mudaram antes de gravar e, sem resposta em 2 minutos, desfaz sozinho.
- Um `SELECT` que altera dados por meio de uma função não passa despercebido: o programa avisa e oferece executar com confirmação.
- Avisa antes de um `UPDATE` ou `DELETE` sem `WHERE` e bloqueia comandos que mudam a estrutura do banco.
- Trabalha com várias abas, cada uma com a própria conexão, e salva as conexões que você mais usa.
- Copia os resultados e exporta para CSV.
