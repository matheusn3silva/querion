using System;
using System.Collections.Generic;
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
}

/// <summary>Um comando que exige aviso antes de executar.</summary>
internal sealed class RiskyStatement(string command, string? table, int line)
{
    public string Command { get; } = command;

    public string? Table { get; } = table;

    /// <summary>Linha do editor, contando de 1.</summary>
    public int Line { get; } = line;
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
        ["BEGIN", "BREAK", "CONTINUE", "DECLARE", "ELSE", "END", "IF", "PRINT", "RAISERROR", "RETURN", "THROW", "WAITFOR"];

    private const int MaximumCommits = 10_000;

    private readonly HashSet<string> savePoints = new(StringComparer.Ordinal);
    private readonly HashSet<string> tables = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<RiskyStatement> withoutWhere = [];
    private readonly int firstLine;
    private bool wasAuthorized;
    private long openTransactions;
    private long commits;
    private string? firstTable;

    private ScriptPlan(string script, int firstLine)
    {
        this.firstLine = firstLine;
        Batches = BatchSplitter.Split(script);
        if (Batches.Count == 0)
        {
            Problem = new QueryNote("Não há nada para executar", "Escreva um comando no editor e tente de novo.");
            return;
        }

        foreach (var batch in Batches)
        {
            var statements = SqlClassifier.Classify(batch.Text);
            Problem = FindStructure(batch, statements) ?? FindLoop(batch, statements) ?? FollowTransactions(batch, statements);
            if (Problem is not null) return;
            foreach (var statement in statements) Register(batch, statement);
        }
    }

    public IReadOnlyList<SqlBatch> Batches { get; }

    public ScriptMode Mode { get; private set; }

    /// <summary>Por que o script foi recusado, ou nulo.</summary>
    public QueryNote? Problem { get; }

    /// <summary>Cada UPDATE e DELETE que pode atingir a tabela inteira.</summary>
    public IReadOnlyList<RiskyStatement> WithoutWhere => withoutWhere;

    /// <summary>Primeiro comando cujo efeito não dá para prever, ou nulo.</summary>
    public RiskyStatement? Unpredictable { get; private set; }

    /// <summary>Todos os comandos são conhecidos. Só assim dá para afirmar que nada foi gravado.</summary>
    public bool IsPredictable => Unpredictable is null;

    /// <summary>Tem ROLLBACK da transação inteira.</summary>
    public bool RollsBack { get; private set; }

    /// <summary>Quantos COMMIT o script pode executar, contando as repetições do GO.</summary>
    public int Commits => (int)commits;

    /// <summary>Cria ou usa tabela temporária, que some quando a conexão fecha.</summary>
    public bool UsesTemporary { get; private set; }

    /// <summary>Tabela alterada, quando é uma só.</summary>
    public string? Table => tables.Count == 1 ? firstTable : null;

    /// <summary>Falso enquanto houver um aviso que o usuário ainda não aceitou.</summary>
    public bool IsAuthorized => wasAuthorized || (withoutWhere.Count == 0 && IsPredictable);

    public static ScriptPlan Create(string script, int firstLine) => new(script, firstLine);

    /// <summary>O usuário leu o aviso e quer executar mesmo assim.</summary>
    public void Authorize() => wasAuthorized = true;

    /// <summary>Linha do editor em que o lote começa.</summary>
    public int LineOf(SqlBatch batch) => firstLine + batch.FirstLine - 1;

    private int LineOf(SqlBatch batch, SqlStatement statement) =>
        LineOf(batch) + BatchSplitter.LineAt(batch.Text, statement.Position) - 1;

    private QueryNote? FindStructure(SqlBatch batch, IReadOnlyList<SqlStatement> statements)
    {
        foreach (var statement in statements)
        {
            if (statement.Kind != SqlStatementKind.Structure) continue;
            return new QueryNote(
                $"{statement.Command} está bloqueado no Querion",
                "O Querion consulta e altera dados, mas não muda a estrutura do banco. Nada deste script foi executado."
                    + Environment.NewLine + Environment.NewLine + "Tabelas temporárias, como #teste, são permitidas.",
                line: LineOf(batch, statement));
        }

        return null;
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
            case { Kind: SqlStatementKind.Select or SqlStatementKind.Temporary }:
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

    private void Register(SqlBatch batch, SqlStatement statement)
    {
        switch (statement.Kind)
        {
            case SqlStatementKind.Select:
                return;
            case SqlStatementKind.Temporary:
                UsesTemporary = true;
                if (Mode == ScriptMode.ReadOnly) Mode = ScriptMode.Direct;
                return;
            case SqlStatementKind.DataChange:
                var table = statement.Name ?? "?";
                firstTable ??= table;
                tables.Add(table);
                if (statement.MissingWhere) withoutWhere.Add(new RiskyStatement(statement.Command, statement.Name, LineOf(batch, statement)));
                break;
            case SqlStatementKind.Execute:
            case SqlStatementKind.Unknown:
                Unpredictable ??= new RiskyStatement(statement.Command, null, LineOf(batch, statement));
                break;
        }

        Mode = ScriptMode.Transaction;
    }
}
