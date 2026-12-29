using System;
using System.Collections.Generic;
using System.Linq;
using Querion.Core.Execution;

namespace Querion.Core.Sql;

internal enum ScriptMode
{
    /// <summary>Só SELECT.</summary>
    ReadOnly,

    /// <summary>SELECT e tabelas temporárias. Não toca em dado do cliente.</summary>
    Direct,

    /// <summary>Pode alterar dados: roda em transação e espera a confirmação.</summary>
    Transaction,

    /// <summary>Vale na hora e não dá para desfazer: exige um aviso antes e roda sem transação.</summary>
    Immediate,
}

/// <summary>Um comando que exige aviso antes de executar.</summary>
internal sealed class RiskyStatement(string command, string? table, int line)
{
    public string Command { get; } = command;

    public string? Table { get; } = table;

    /// <summary>Linha do editor, contando de 1.</summary>
    public int Line { get; } = line;

    /// <summary>Como "DROP TABLE dbo.Pedidos".</summary>
    public string Text => Table is null ? Command : $"{Command} {Table}";
}

/// <summary>Código criado por um script, para conferir se o servidor achou erros nele.</summary>
internal sealed class CreatedCode(CodeReference code, int? line)
{
    public CodeReference Code { get; } = code;

    /// <summary>Linha do editor em que o servidor começa a contar, ou nulo se o código não está no script.</summary>
    public int? Line { get; } = line;
}

/// <summary>
/// Decide, antes de enviar qualquer coisa ao servidor, se o script é recusado, se exige aviso e se
/// precisa de confirmação.
/// </summary>
internal sealed class ScriptPlan
{
    /// <summary>
    /// Comandos de controle, que não alteram nada sozinhos. O que vem dentro deles é classificado à parte.
    /// </summary>
    private static readonly HashSet<string> ControlFlow =
        ["BEGIN", "BREAK", "CONTINUE", "ELSE", "END", "IF", "PRINT", "RAISERROR", "RETURN", "THROW", "WAITFOR"];

    private const int MaximumCommits = 10_000;

    private readonly HashSet<string> savePoints = new(StringComparer.Ordinal);
    private readonly HashSet<string> tables = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<RiskyStatement> withoutWhere = [];
    private readonly List<RiskyStatement> structure = [];
    private readonly List<RiskyStatement> permanent = [];
    private readonly List<RiskyStatement> destructive = [];
    private readonly List<CreatedCode> createdCode = [];
    private readonly List<string?> databases = [];
    private readonly HashSet<string> sessionSettings = new(StringComparer.Ordinal);
    private readonly SqlDialect dialect;
    private readonly int firstLine;
    private RiskyStatement? firstOther;
    private int changeCount;
    private bool wasAuthorized;
    private bool hidesRows;
    private long openTransactions;
    private long commits;
    private string? firstTable;
    private string? databaseInUse;
    private bool maySkipCommands;
    private bool mayUseOtherDatabase;

    /// <summary>Use <see cref="SqlDialect.CreatePlan"/>.</summary>
    public ScriptPlan(SqlDialect dialect, string script, int firstLine)
    {
        this.dialect = dialect;
        this.firstLine = firstLine;
        var batches = dialect.Split(script);
        Batches = batches;
        if (batches.Count == 0)
        {
            Problem = new QueryNote("Não há nada para executar", "Escreva um comando no editor e tente de novo.");
            return;
        }

        for (var i = 0; i < batches.Count; i++)
        {
            var batch = batches[i];
            var statements = dialect.Classify(batch.Text);
            Problem = FindRefused(batch, statements) ?? FindLoop(batch, statements) ?? FollowTransactions(batch, statements);
            if (Problem is not null) return;
            var hasSelect = false;
            foreach (var statement in statements)
            {
                Register(batch, statement, hasSelect);
                hasSelect |= statement.Kind == SqlStatementKind.Select;
            }

            batches[i] = ShowingRowCount(batch, statements);
        }

        if (permanent.Count == 0) return;
        Mode = ScriptMode.Immediate;
        Problem = FindMixture();
    }

    public IReadOnlyList<SqlBatch> Batches { get; }

    public ScriptMode Mode { get; private set; }

    /// <summary>Por que o script foi recusado, ou nulo.</summary>
    public QueryNote? Problem { get; }

    /// <summary>Cada UPDATE e DELETE que pode atingir a tabela inteira.</summary>
    public IReadOnlyList<RiskyStatement> WithoutWhere => withoutWhere;

    /// <summary>Cada comando que vale na hora e não pode ser desfeito.</summary>
    public IReadOnlyList<RiskyStatement> Permanent => permanent;

    /// <summary>Cada comando que apaga uma tabela, uma coluna, um banco ou todas as linhas.</summary>
    public IReadOnlyList<RiskyStatement> Destructive => destructive;

    /// <summary>Código cujos erros o servidor só conta se alguém perguntar.</summary>
    public IReadOnlyList<CreatedCode> CreatedCode => createdCode;

    /// <summary>Cria, muda ou apaga tabelas, código, permissões ou bancos.</summary>
    public bool ChangesStructure => structure.Count + permanent.Count > 0;

    /// <summary>Cria, muda ou apaga um banco, um usuário ou algo do servidor, fora do banco da aba.</summary>
    public bool ChangesServer { get; private set; }

    /// <summary>
    /// O que o usuário precisa escrever antes de apagar algo sem volta, ou nulo: o nome do que será apagado ou, se forem
    /// vários, uma palavra.
    /// </summary>
    public string? WordToType =>
        Mode != ScriptMode.Immediate || destructive.Count == 0 ? null
        : destructive.Count == 1 && destructive[0].Table is { } name && !name.Contains(", ") ? name
        : "apagar";

    /// <summary>O servidor pode ter recusado este script só por causa da transação do programa.</summary>
    public bool CanRunWithoutTransaction => Mode == ScriptMode.Transaction && structure.Count > 0 && firstOther is null;

    /// <summary>Primeiro comando cujo efeito não dá para prever, ou nulo.</summary>
    public RiskyStatement? Unpredictable { get; private set; }

    /// <summary>Todos os comandos são conhecidos. Só assim dá para afirmar que nada foi gravado.</summary>
    public bool IsPredictable => Unpredictable is null;

    /// <summary>Um código do servidor, como uma procedure, pode gravar antes da confirmação.</summary>
    public bool MayCommitAlone => !IsPredictable && dialect.CodeCanCommit;

    /// <summary>A contagem do servidor inclui todas as linhas que o script altera.</summary>
    public bool CountsEveryRow => IsPredictable && !hidesRows && !ChangesStructure;

    /// <summary>Tem ROLLBACK da transação inteira.</summary>
    public bool RollsBack { get; private set; }

    /// <summary>Quantos COMMIT o script pode executar, contando as repetições do GO.</summary>
    public int Commits => (int)commits;

    /// <summary>Cria ou usa tabela temporária, que some quando a conexão fecha.</summary>
    public bool UsesTemporary { get; private set; }

    /// <summary>
    /// Muda onde os próximos comandos procuram as tabelas ou como leem os valores: USE, SET search_path ou ALTER SESSION.
    /// </summary>
    public bool ChangesDatabase { get; private set; }

    /// <summary>
    /// Ajustes da conexão, como "SET search_path". Como a tabela temporária, só valem enquanto ela durar.
    /// </summary>
    public IReadOnlyCollection<string> SessionSettings => sessionSettings;

    /// <summary>Pode alterar dados em mais de um banco.</summary>
    public bool HasManyDatabases => databases.Count > 1;

    /// <summary>Tabela alterada, quando é uma só.</summary>
    public string? Table => tables.Count == 1 ? firstTable : null;

    /// <summary>Falso enquanto houver um aviso que o usuário ainda não aceitou.</summary>
    public bool IsAuthorized =>
        wasAuthorized || (withoutWhere.Count == 0 && destructive.Count == 0 && permanent.Count == 0 && IsPredictable);

    /// <summary>O usuário leu o aviso e quer executar mesmo assim.</summary>
    public void Authorize() => wasAuthorized = true;

    /// <summary>
    /// O servidor recusou um SELECT porque ele altera dados, por meio de uma função. O usuário quer executar com
    /// confirmação, como qualquer outra alteração.
    /// </summary>
    public void TreatAsChange()
    {
        Mode = ScriptMode.Transaction;
        Unpredictable ??= new RiskyStatement("SELECT", null, LineOf(Batches[0]));
        Authorize();
    }

    /// <summary>
    /// O servidor não aceita estes comandos em uma transação. Eles passam a valer na hora, e o usuário precisa autorizar de novo.
    /// </summary>
    public void TreatAsPermanent()
    {
        if (!CanRunWithoutTransaction) throw new InvalidOperationException("Este script precisa da transação.");
        permanent.AddRange(structure);
        structure.Clear();
        Mode = ScriptMode.Immediate;
        wasAuthorized = false;
    }

    /// <summary>"CREATE TABLE dbo.Pedidos e mais 2 comandos", ou nulo quando o script não muda a estrutura.</summary>
    public string? DescribeStructure()
    {
        if (!ChangesStructure) return null;
        var text = (permanent.Count > 0 ? permanent : structure)[0].Text;
        var others = changeCount - 1;
        return others switch
        {
            0 => text,
            1 => text + " e mais 1 comando",
            _ => $"{text} e mais {others} comandos",
        };
    }

    /// <summary>Onde o script altera dados, como em "Vendas" ou "Vendas e Financeiro".</summary>
    /// <param name="current">Banco da aba antes da execução.</param>
    public string DescribeDatabases(string current)
    {
        var names = databases.Count == 0 ? [databaseInUse ?? current] : databases.ConvertAll(name => name ?? current);
        var text = names[0];
        for (var i = 1; i < names.Count; i++) text += (i == names.Count - 1 ? " e " : ", ") + names[i];
        return mayUseOtherDatabase ? text + " ou outro que o script escolher" : text;
    }

    /// <summary>
    /// O lote que começa nesta linha do editor cria ou muda o código com esse nome. Se não, a linha de um erro nele é de um
    /// texto que está só no servidor.
    /// </summary>
    public bool Defines(string codeName, int firstLineOfBatch)
    {
        var next = Batches.Select(LineOf).Where(line => line > firstLineOfBatch).DefaultIfEmpty(int.MaxValue).Min();
        return structure.Any(s => s.Line >= firstLineOfBatch && s.Line < next && s.Table is { } name && (EndsWith(name, codeName) || EndsWith(codeName, name)));

        static bool EndsWith(string text, string name) =>
            text.Equals(name, StringComparison.OrdinalIgnoreCase) || text.EndsWith("." + name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Linha do editor em que o lote começa.</summary>
    public int LineOf(SqlBatch batch) => firstLine + batch.FirstLine - 1;

    private int LineOf(SqlBatch batch, SqlStatement statement) =>
        LineOf(batch) + BatchSplitter.LineAt(batch.Text, statement.Position) - 1;

    private QueryNote? FindRefused(SqlBatch batch, IReadOnlyList<SqlStatement> statements)
    {
        foreach (var statement in statements)
        {
            if (dialect.Refuse(statement) is { } reason) return reason.At(LineOf(batch, statement));
        }

        return null;
    }

    /// <summary>
    /// Um comando sem volta não pode rodar junto com os que esperam a confirmação: um dos dois perderia a proteção que tem.
    /// </summary>
    private QueryNote? FindMixture()
    {
        var other = firstOther;
        if (structure.Count > 0 && (other is null || structure[0].Line < other.Line)) other = structure[0];
        if (other is null) return null;
        var command = permanent[0];
        return new QueryNote(
            $"{command.Command} não pode ir junto com {other.Command}",
            $"O servidor não consegue desfazer {command.Command}, e o outro comando espera a sua confirmação. Selecione e execute uma parte "
                + "de cada vez. Nada deste script foi executado.",
            line: Math.Max(command.Line, other.Line));
    }

    /// <summary>Em uma repetição, não dá para contar quantas vezes um COMMIT vai rodar.</summary>
    private QueryNote? FindLoop(SqlBatch batch, IReadOnlyList<SqlStatement> statements)
    {
        SqlStatement? transaction = null;
        var hasLoop = false;
        foreach (var statement in statements)
        {
            if (statement.Kind == SqlStatementKind.Transaction) transaction ??= statement;
            if (statement.Command.ToUpperInvariant() is "WHILE" or "GOTO") hasLoop = true;
        }

        return !hasLoop || transaction is null
            ? null
            : new QueryNote(
                $"{transaction.Command} junto com repetição está bloqueado",
                "Com WHILE ou GOTO, não dá para garantir que a alteração espere a sua confirmação. Tire o BEGIN TRAN, o COMMIT "
                    + "e o ROLLBACK: o Querion já abre a transação por você. Nada deste script foi executado.",
                line: LineOf(batch, transaction));
    }

    /// <summary>
    /// Percorre o script como se todo comando fosse executado, em ordem. O que gravaria sem passar pela
    /// confirmação é recusado.
    /// </summary>
    private QueryNote? FollowTransactions(SqlBatch batch, IReadOnlyList<SqlStatement> statements)
    {
        for (var i = 0; i < batch.Repeat; i++)
        {
            var openBefore = openTransactions;
            var commitsBefore = commits;
            var rolledBackBefore = RollsBack;
            foreach (var statement in statements)
            {
                if (Follow(statement) is { } problem) return problem.At(LineOf(batch, statement));
            }

            // Se nada piorou nesta volta, as próximas serão iguais.
            var opened = openTransactions - openBefore;
            var isStable = opened >= 0 && RollsBack == rolledBackBefore;
            if (isStable)
            {
                openTransactions += opened * (batch.Repeat - i - 1);
                commits += (commits - commitsBefore) * (batch.Repeat - i - 1);
            }

            if (commits > MaximumCommits)
            {
                return new QueryNote(
                    "O script repete o COMMIT vezes demais",
                    $"O máximo é {MaximumCommits:N0}. Diminua o número depois do GO. Nada deste script foi executado.",
                    line: LineOf(batch));
            }

            if (isStable) break;
        }

        return null;
    }

    private QueryNote? Follow(SqlStatement statement)
    {
        switch (statement)
        {
            case { Kind: SqlStatementKind.Select or SqlStatementKind.Temporary or SqlStatementKind.Setup }:
            case { Kind: SqlStatementKind.Unknown } when ControlFlow.Contains(statement.Command.ToUpperInvariant()):
                return null;

            // O COMMIT depois de um ROLLBACK costuma ser o outro lado de um IF. Continua contado.
            case { Command: "COMMIT" } when openTransactions == 0:
                return new QueryNote(
                    "COMMIT sem um BEGIN TRAN antes dele",
                    "Esse COMMIT gravaria a alteração sem passar pela sua confirmação. Tire o COMMIT: quem grava é o botão "
                        + "Confirmar. Nada deste script foi executado.");
            case { Command: "COMMIT" }:
                openTransactions--;
                commits++;
                return null;
            case { Command: "ROLLBACK" }:
                if (statement.Name is null || !savePoints.Contains(statement.Name)) RollsBack = true;
                return null;
        }

        if (RollsBack)
        {
            return new QueryNote(
                $"{statement.Command} depois de um ROLLBACK",
                "O ROLLBACK encerra a transação, e o que vem depois seria gravado direto, sem a sua confirmação. Execute essa "
                    + "parte separada. Nada deste script foi executado.");
        }

        if (statement.Command == "BEGIN TRAN") openTransactions++;
        if (statement is { Command: "SAVE TRAN", Name: { } savePoint }) savePoints.Add(savePoint);
        return null;
    }

    /// <summary>
    /// Troca SET NOCOUNT ON por OFF. Ligado, ele esconderia quantas linhas mudaram, e não tem outro efeito.
    /// </summary>
    private static SqlBatch ShowingRowCount(SqlBatch batch, IReadOnlyList<SqlStatement> statements)
    {
        var text = batch.Text;
        for (var i = statements.Count - 1; i >= 0; i--)
        {
            if (statements[i] is not { Kind: SqlStatementKind.Setup, Command: "SET NOCOUNT", Name: "ON" } statement) continue;
            text = text.Substring(0, statement.NamePosition) + "OFF" + text.Substring(statement.NamePosition + 2);
        }

        return new SqlBatch(text, batch.FirstLine, batch.Repeat);
    }

    private void Register(SqlBatch batch, SqlStatement statement, bool hasSelectBefore)
    {
        var isControlFlow = statement.Kind == SqlStatementKind.Unknown && ControlFlow.Contains(statement.Command.ToUpperInvariant());
        switch (statement.Kind)
        {
            case SqlStatementKind.Select:
                return;
            case SqlStatementKind.Setup:
                if (statement.Command is "USE" or "ALTER SESSION SET CURRENT_SCHEMA") RegisterUse(batch, statement.Name, hasSelectBefore);
                else if (statement.Command == "SET search_path" || statement.Command.StartsWith("ALTER SESSION", StringComparison.Ordinal))
                {
                    ChangesDatabase = true;
                    sessionSettings.Add(statement.Command);
                }

                return;
            case SqlStatementKind.Temporary:
                UsesTemporary = true;
                if (Mode == ScriptMode.ReadOnly) Mode = ScriptMode.Direct;
                return;
            case SqlStatementKind.DataChange:
                firstTable ??= statement.Name;
                tables.Add(statement.Name ?? "?");
                hidesRows |= statement.HidesRows;
                AddDatabase(statement.Database ?? databaseInUse);
                if (statement.MissingWhere) withoutWhere.Add(new RiskyStatement(statement.Command, statement.Name, LineOf(batch, statement)));
                break;
            case SqlStatementKind.Execute:
            case SqlStatementKind.Unknown:
                Unpredictable ??= new RiskyStatement(statement.Command, null, LineOf(batch, statement));
                if (statement.Kind == SqlStatementKind.Unknown) maySkipCommands = true;
                if (!isControlFlow) AddDatabase(databaseInUse);
                break;
            case SqlStatementKind.Structure:
            case SqlStatementKind.Permanent:
                RegisterStructure(batch, statement);
                break;
        }

        Mode = ScriptMode.Transaction;
        if (isControlFlow) return;
        if (statement.Kind != SqlStatementKind.Transaction) changeCount++;
        if (statement.Kind is not (SqlStatementKind.Structure or SqlStatementKind.Permanent))
        {
            firstOther ??= new RiskyStatement(statement.Command, null, LineOf(batch, statement));
        }
    }

    private void RegisterStructure(SqlBatch batch, SqlStatement statement)
    {
        var described = new RiskyStatement(statement.Command, statement.Name, LineOf(batch, statement));
        (statement.Kind == SqlStatementKind.Permanent ? permanent : structure).Add(described);
        if (statement.Destroys) destructive.Add(described);
        if (statement.IsTemporary)
        {
            // Se a conexão cair, o mesmo nome pode passar a ser o de uma tabela de verdade.
            UsesTemporary = true;
            sessionSettings.Add(statement.Command);
        }

        if (statement.IsServerWide) ChangesServer = true;
        else AddDatabase(statement.Database ?? databaseInUse);
        if (statement.Code is not { } code) return;
        createdCode.Add(new CreatedCode(code, code.Position < 0 ? null : LineOf(batch) + BatchSplitter.LineAt(batch.Text, code.Position) - 1));
    }

    private void RegisterUse(SqlBatch batch, string? name, bool hasSelectBefore)
    {
        // Um IF pode pular o USE, e na segunda volta do GO o banco do começo já é outro.
        if (maySkipCommands || (batch.Repeat > 1 && databases.Count > 0)) mayUseOtherDatabase = true;

        // Parar no limite de linhas de um SELECT pularia o USE.
        if (hasSelectBefore && Mode == ScriptMode.ReadOnly) Mode = ScriptMode.Direct;
        ChangesDatabase = true;
        databaseInUse = name;
    }

    private void AddDatabase(string? name)
    {
        if (!databases.Exists(known => string.Equals(known, name, StringComparison.OrdinalIgnoreCase))) databases.Add(name);
    }
}
