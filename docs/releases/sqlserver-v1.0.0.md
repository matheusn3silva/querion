## Querion para SQL Server 1.0.0

Primeira versão completa: consulta e corrige dados sem instalar nada.

O arquivo ainda não tem assinatura digital, então o Windows pode avisar que o editor é desconhecido.

**Novidades**
- Altera dados com confirmação: mostra quantas linhas mudaram antes de gravar e, sem resposta em 2 minutos, desfaz sozinho.
- Avisa antes de um `UPDATE` ou `DELETE` sem `WHERE` e bloqueia comandos que mudam a estrutura do banco.
- Trabalha com várias abas, cada uma com a própria conexão, e salva as conexões que você mais usa.
- Tem um editor com cores, que executa só o trecho selecionado.
- Copia os resultados e exporta para CSV.
