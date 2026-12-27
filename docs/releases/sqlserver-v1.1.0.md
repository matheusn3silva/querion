## Querion para SQL Server 1.1.0

O arquivo ainda não tem assinatura digital, então o Windows pode avisar que o editor é desconhecido.

**Novidades**
- `DECLARE`, `USE` e `SET NOCOUNT` executam sem aviso.
- A confirmação cita o banco que será alterado, mesmo quando o script usa outro com `USE` ou no nome da tabela.

**Correções**
- Quando o servidor encerra a conexão antes do login, o programa explica os motivos possíveis, em vez de só pedir para tentar de novo.
