# Querion

Cliente SQL portátil para Windows. É um único `.exe`, sem instalação, para consultar e corrigir dados em computadores que não têm SSMS nem SQL Developer.

> **Em construção.** O programa já conecta ao SQL Server e consulta em várias abas, mas ainda não altera dados: só executa `SELECT`.

## O que a versão 1.0 vai fazer

- Conectar ao SQL Server com usuário do Windows ou do SQL Server.
- Executar consultas em várias abas, cada uma com a própria conexão.
- Alterar dados com confirmação: você vê quantas linhas mudaram antes de gravar.
- Copiar resultados e exportar para CSV.

O programa só se comunica com o banco que você indicar. Ele não coleta dados, não se atualiza sozinho e não pede administrador.

**Requisitos:** Windows 10 (1607), Windows 11 ou Windows Server 2016, ou mais novos.

## Compilar

Você precisa do [SDK 10 do .NET](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
dotnet build -c Release
dotnet test
```

O programa fica em `src/Querion.SqlServer/bin/Release/net462/Querion-SqlServer.exe`. Ele compila em Windows e Linux, mas só abre em Windows.

## Documentação

- [Especificação](docs/especificacao.md): o que o programa faz
- [Telas](docs/telas.md): aparência e comportamento
- [Arquitetura](docs/arquitetura.md): tecnologia e motivos de cada decisão
- [Fases](docs/fases.md): ordem de construção

## Licença

[MIT](LICENSE)
