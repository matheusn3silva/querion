# Querion

Cliente SQL portátil para Windows. É um único `.exe`, sem instalação, para consultar e corrigir dados em computadores que não têm SSMS nem outro programa de banco.

| Banco | Baixar |
|---|---|
| SQL Server | **[Versão mais recente](https://github.com/matheusn3silva/querion/releases/latest)** |
| PostgreSQL | **[Versões para PostgreSQL](https://github.com/matheusn3silva/querion/releases?q=postgres)** |
| Oracle | **[Versões para Oracle](https://github.com/matheusn3silva/querion/releases?q=oracle)** |

O arquivo ainda não tem assinatura digital, então o Windows pode avisar que o editor é desconhecido. Para conferir se ele é o original, compare o SHA-256 com o da página da versão:

```powershell
Get-FileHash .\Querion-SqlServer.exe
```

## O que ele faz

- Conectar ao SQL Server, com usuário do Windows ou do SQL Server, ou ao PostgreSQL e ao Oracle, com usuário e senha.
- Executar consultas em várias abas, cada uma com a própria conexão.
- Alterar dados com confirmação: você vê quantas linhas mudaram antes de gravar, e em 2 minutos sem resposta ele desfaz sozinho.
- Avisar antes de um `UPDATE` ou `DELETE` sem `WHERE`, e bloquear `DROP`, `ALTER` e semelhantes.
- Copiar resultados e exportar para CSV.

O programa só se comunica com o banco que você indicar. Ele não coleta dados, não se atualiza sozinho e não pede administrador.

**Requisitos:** Windows 10 (1607), Windows 11 ou Windows Server 2016, ou mais novos. No PostgreSQL, servidor 9.6 ou mais novo. No Oracle, 11.2 ou mais novo.

## Compilar

Você precisa do [SDK 10 do .NET](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
dotnet build -c Release
dotnet test
```

Cada programa fica na pasta `bin/Release/net462` do seu projeto, em `src/Querion.SqlServer`, `src/Querion.Postgres` e `src/Querion.Oracle`. Eles compilam em Windows e Linux, mas só abrem em Windows.

## Documentação

- [Especificação](docs/especificacao.md): o que o programa faz
- [Telas](docs/telas.md): aparência e comportamento
- [Arquitetura](docs/arquitetura.md): tecnologia e motivos de cada decisão
- [Fases](docs/fases.md): ordem de construção

## Licença

[MIT](LICENSE)
