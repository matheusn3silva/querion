# 🗄️ Querion

> Cliente SQL portátil para Windows: um único `.exe`, sem instalação, para consultar e alterar dados e tabelas em SQL Server, PostgreSQL e Oracle, com confirmação antes de gravar.

![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011%20%7C%20Server%202016%2B-0078D4)
![.NET Framework](https://img.shields.io/badge/.NET%20Framework-4.6.2%2B-512BD4?logo=dotnet&logoColor=white)
![SQL Server](https://img.shields.io/badge/SQL%20Server-Compat%C3%ADvel-CC2927)
![PostgreSQL](https://img.shields.io/badge/PostgreSQL-9.6%2B-4169E1?logo=postgresql&logoColor=white)
![Oracle](https://img.shields.io/badge/Oracle-11.2%2B-C74634)
[![CI](https://github.com/matheusn3silva/querion/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/matheusn3silva/querion/actions/workflows/ci.yml)
[![License](https://img.shields.io/badge/license-MIT-green)](LICENSE)

---

## 📥 Download

Cada banco tem o próprio programa. Baixe o `.exe` do banco que você usa e abra: não precisa instalar nada.

| Banco | Versão | Baixar | Novidades |
| --- | --- | --- | --- |
| **SQL Server** | 1.2.0 | 👉 **[Querion-SqlServer.exe](https://github.com/matheusn3silva/querion/releases/latest/download/Querion-SqlServer.exe)** | [Ver a versão](https://github.com/matheusn3silva/querion/releases/latest) |
| **PostgreSQL** | 1.1.0 | 👉 **[Querion-PostgreSQL.exe](https://github.com/matheusn3silva/querion/releases/download/postgres-v1.1.0/Querion-PostgreSQL.exe)** | [Ver a versão](https://github.com/matheusn3silva/querion/releases/tag/postgres-v1.1.0) |
| **Oracle** | 1.2.0 | 👉 **[Querion-Oracle.exe](https://github.com/matheusn3silva/querion/releases/download/oracle-v1.2.0/Querion-Oracle.exe)** | [Ver a versão](https://github.com/matheusn3silva/querion/releases/tag/oracle-v1.2.0) |

As versões anteriores estão na [página de versões](https://github.com/matheusn3silva/querion/releases).

> ⚠️ **Aviso do Windows:** o arquivo ainda não tem assinatura digital, então o Windows pode dizer que o editor é desconhecido. Para conferir se o arquivo é o original, compare o SHA-256 com o da página da versão:
>
> ```powershell
> Get-FileHash .\Querion-SqlServer.exe
> ```

---

## 📌 Sobre o projeto

O **Querion** nasceu para quem precisa fazer uma consulta ou corrigir um dado em um servidor ou computador de cliente que não tem SSMS, SQL Developer nem outro programa de banco:

- ⚡ Abre rápido, sem instalar nada e sem pedir administrador
- 🔎 Consulta em várias abas, cada uma com a própria conexão
- ✅ Mostra o que mudou e só grava depois que você confirma
- 🌳 Mostra tabelas, colunas, procedures e triggers em uma árvore
- 🧱 Cria e altera tabelas, procedures, triggers e bancos por comando
- 🔒 Só se comunica com o banco que você indicar: não coleta dados e não se atualiza sozinho

Ele não tem janelas de administração, como as do SSMS para montar tabelas ou fazer backup: isso é feito por comando.

> ⚠️ **Atenção:** depois de confirmada, uma alteração não tem volta. Alguns comandos nem passam pela confirmação, porque o servidor não consegue desfazer: apagar ou restaurar um banco e, no Oracle, tudo que muda a estrutura. Nesses, o Querion avisa antes. Uma procedure no SQL Server, ou um bloco no Oracle que monta o `COMMIT` dentro de um texto, também pode gravar antes da sua confirmação; o Querion avisa antes de executar. Use um usuário com permissões controladas e confira o servidor antes de confirmar.

---

## ✨ Funcionalidades

| Categoria | Recurso |
| --- | --- |
| **Conexão** | SQL Server, com usuário do Windows ou do SQL Server; PostgreSQL e Oracle, com usuário e senha |
| **Consulta** | Várias abas, limite de linhas e cancelamento a qualquer momento, sem travar a tela |
| **Alteração** | Mostra quantas linhas mudaram antes de gravar; sem resposta em 2 minutos, desfaz sozinho |
| **Estrutura** | Criar, alterar e apagar tabelas, views, procedures, functions, triggers, índices e bancos |
| **Segurança** | Aviso antes de um `UPDATE` ou `DELETE` sem `WHERE` e antes de apagar uma tabela. No que não tem volta e apaga dados, é preciso escrever o nome |
| **Árvore de tabelas** | Tabelas, colunas, chaves, índices, views, procedures, functions e triggers, com o código pronto para alterar |
| **Scripts salvos** | Os comandos que você mais usa, em uma lista ou em uma tecla |
| **Erros** | Explicação em português, com a linha do erro e a mensagem original do banco |
| **Resultados** | Copiar células, com ou sem cabeçalho, e exportar para CSV |
| **Conexões salvas** | Uma cor para cada conexão, para não confundir um servidor com outro |

### Atalhos

| Atalho | Ação |
| --- | --- |
| `F5` ou `Ctrl+Enter` | Executa a seleção; sem seleção, executa tudo |
| `Esc` | Cancela a execução |
| `Ctrl+T` | Nova aba com a mesma conexão |
| `Ctrl+Shift+T` | Nova aba com outra conexão |
| `Ctrl+W` | Fecha a aba |
| `F8` | Mostra ou esconde as tabelas |
| `F9` | Mostra ou esconde os scripts salvos |
| `Ctrl+S` | Salva o script |
| `Ctrl+E` | Exporta o resultado para CSV |

O botão **Atalhos** troca essas teclas e liga uma tecla a um script salvo.

---

## 🧩 Bancos compatíveis

| Banco | Versão mínima | Testado em | Criptografia |
| --- | --- | --- | --- |
| **SQL Server** | Sem mínimo definido | 2022, 2025 e LocalDB | Sim, com aviso se o certificado não for confiável |
| **PostgreSQL** | 9.6 | 9.6, 10, 12, 15 e 18 | Sim, com aviso se o servidor não oferecer |
| **Oracle** | 11.2 | 11, 18, 21 e 23 | Sim, com aviso se ela for fraca ou se o servidor não oferecer |

No Oracle, o Querion não conecta com o usuário SYS nem em servidor que exige um certificado (wallet) em cada computador. Para usar TCPS, escreva `tcps://` antes do nome do servidor.

---

## 🏗️ Arquitetura

Um `.exe` por banco, com o mesmo código por baixo. A lógica e as telas são compartilhadas; cada banco tem só o que é dele: a leitura do SQL, a conexão e a explicação dos erros.

```text
querion/
├── src/
│   ├── Querion.Core/        # Lógica sem tela e sem banco específico
│   │   ├── Sql/             # Leitura e classificação dos comandos
│   │   ├── Editing/         # Texto do editor, cursor e desfazer
│   │   ├── Catalog/         # Árvore de tabelas
│   │   ├── Execution/       # Execução, cancelamento, transação e CSV
│   │   ├── Profiles/        # Conexões, scripts e atalhos salvos
│   │   └── Drivers/         # O que os drivers próprios têm em comum
│   ├── Querion.UI/          # Janelas, abas, editor e grade
│   ├── Querion.SqlServer/   # Gera Querion-SqlServer.exe
│   ├── Querion.Postgres/    # Gera Querion-PostgreSQL.exe
│   └── Querion.Oracle/      # Gera Querion-Oracle.exe
├── tests/                   # Um projeto de testes por banco, e um da lógica
├── scripts/                 # Verificação e medição do .exe
├── assets/                  # Ícone
└── docs/                    # Especificação, telas, arquitetura e fases
```

| Camada | Responsabilidade |
| --- | --- |
| **Core** | Entende o script, controla a transação e decide o que precisa de confirmação |
| **UI** | Telas em Windows Forms |
| **SqlServer, Postgres e Oracle** | Conexão, leitura do SQL e erros de cada banco |

---

## 🚀 Como compilar

### Pré-requisitos

- [SDK 10 do .NET](https://dotnet.microsoft.com/download/dotnet/10.0)
- Git (opcional)

### 1. Clonar o repositório

```bash
git clone https://github.com/matheusn3silva/querion.git
cd querion
```

### 2. Compilar

```bash
dotnet build -c Release
```

Cada `.exe` fica em `bin/Release/net462`, dentro da pasta do projeto em `src/`. A compilação funciona em Windows e Linux, mas os programas só abrem em Windows.

### 3. Testar

```bash
dotnet test
```

Sem um banco configurado, os testes que dependem dele são ignorados. No GitHub Actions, todos rodam contra bancos de verdade.

---

## 💾 Conexões salvas

Salvar é opcional e só acontece depois que a conexão funciona. O arquivo fica na pasta `%APPDATA%\Querion`, com:

- Nome e cor da conexão
- Servidor e banco
- Usuário

> 🔒 **Segurança:** a senha só é guardada se você marcar essa opção. Ela fica protegida pela sua conta do Windows e não abre em outro computador nem com outro usuário.

Os scripts salvos são arquivos `.sql` comuns, na mesma pasta ou em outra que você escolher.

---

## 🛠️ Tecnologias utilizadas

- **C#** e **.NET Framework 4.6.2**, que já vem no Windows
- **Windows Forms** — interface
- `System.Data.SqlClient` — driver do SQL Server que faz parte do Windows
- Drivers de PostgreSQL e Oracle escritos para este projeto, sem dependência externa
- **DPAPI** — proteção das senhas salvas
- **MSTest** — testes, que não entram no `.exe`
- **GitHub Actions** — compilação, testes e publicação das versões

---

## 📋 Roadmap

### ✅ Concluído

- [x] Querion para SQL Server
- [x] Querion para PostgreSQL
- [x] Querion para Oracle
- [x] Alteração de dados com confirmação
- [x] Várias abas e conexões salvas
- [x] Árvore de tabelas, scripts salvos e atalhos configuráveis
- [x] Criação e alteração de tabelas, procedures, triggers e bancos
- [x] Exportação para CSV

---

## 🎯 Prioridades do projeto

1. Segurança dos dados do cliente
2. Velocidade: abrir rápido e nunca travar a tela
3. Simplicidade: na dúvida, fica de fora

---

## 📚 Documentação

- [Especificação](docs/especificacao.md): o que o programa faz
- [Telas](docs/telas.md): aparência e comportamento
- [Arquitetura](docs/arquitetura.md): tecnologia e motivos de cada decisão
- [Fases](docs/fases.md): ordem de construção

---

## 📄 Licença

Distribuído sob a licença [MIT](LICENSE). Sinta-se à vontade para usar, estudar e adaptar. Os avisos de terceiros estão em [LICENCAS-DE-TERCEIROS.md](LICENCAS-DE-TERCEIROS.md).
