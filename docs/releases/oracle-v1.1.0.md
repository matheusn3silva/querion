## Querion para Oracle 1.1.0

O arquivo ainda não tem assinatura digital, então o Windows pode avisar que o editor é desconhecido.

**Novidades**
- A conexão usa criptografia sempre que o servidor aceita, sem configurar nada.
- Conecta em servidores que exigem criptografia.
- Conecta por TCPS: escreva `tcps://` antes do nome, como `tcps://servidor-exemplo`.
- Avisa antes de conectar se o servidor não aceita criptografia ou se a dele é fraca, como a do Oracle 11.

**Correções**
- Quando o servidor fecha a conexão sem responder, o programa explica o que conferir.

**Limites desta versão**
- Não conecta com o usuário SYS nem em servidor que exige um certificado (wallet) em cada computador.
- Não conecta em servidor configurado para aceitar só o formato mais novo da criptografia da Oracle.
- Um bloco `BEGIN ... END` que monta um `COMMIT` dentro de um texto pode gravar antes da sua confirmação. O programa avisa antes de executar um bloco.
