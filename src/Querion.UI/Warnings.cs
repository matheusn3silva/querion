using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Querion.Core.Execution;
using Querion.Core.Sql;

namespace Querion.UI;

/// <summary>Textos dos avisos que aparecem antes de uma ação arriscada.</summary>
internal static class Warnings
{
    private const int MaximumListed = 5;

    /// <param name="database">Banco da aba. O script pode usar outro.</param>
    /// <param name="connection">Nome da conexão, para não confundir um cliente com outro.</param>
    /// <returns>Verdadeiro se o usuário quer executar mesmo assim.</returns>
    /// <param name="placeName">"banco" ou "esquema".</param>
    public static bool AskToRun(IWin32Window owner, ScriptPlan plan, string database, string connection, string placeName)
    {
        using var dialog = CreateForRun(plan, database, connection, placeName);
        return dialog.ShowDialog(owner) == DialogResult.Yes;
    }

    public static WarningDialog CreateForRun(ScriptPlan plan, string database, string connection, string placeName)
    {
        var place = $"{(plan.HasManyDatabases ? $"nos {placeName}s" : $"no {placeName}")} {plan.DescribeDatabases(database)} ({connection})";
        var titles = new List<string>();
        var body = new List<string>();
        if (plan.Mode == ScriptMode.Immediate) return CreateForPermanent(plan, plan.ChangesServer ? $"no servidor inteiro ({connection})" : place);
        if (plan.Destructive.Count > 0) DescribeDestructive(plan.Destructive, place, titles, body);
        if (plan.WithoutWhere.Count > 0) DescribeWithoutWhere(plan.WithoutWhere, place, titles, body);
        if (plan.Unpredictable is { } unknown) DescribeUnpredictable(unknown, place, plan.MayCommitAlone, titles, body);

        var note = plan.MayCommitAlone
            ? "Depois de executar, você poderá desfazer o que ainda não estiver gravado."
            : "Depois de executar, você ainda poderá desfazer.";
        var risky = plan.WithoutWhere.Count > 0
            ? new FlatButton("Executar em todas as linhas", ButtonKind.Danger)
            : new FlatButton("Executar mesmo assim", plan.Destructive.Count > 0 ? ButtonKind.Danger : ButtonKind.Normal);
        risky.DialogResult = DialogResult.Yes;
        var safe = new FlatButton("Voltar ao editor", ButtonKind.Primary) { DialogResult = DialogResult.Cancel };
        return new WarningDialog(titles[0], string.Join("\n\n", body), note, safe, risky);
    }

    /// <summary>Aqui não há faixa de confirmação depois, então o aviso precisa dizer tudo antes.</summary>
    private static WarningDialog CreateForPermanent(ScriptPlan plan, string place)
    {
        var commands = plan.Permanent;
        var destroys = plan.Destructive.Count > 0;
        var title = commands.Count == 1 ? $"{commands[0].Command} não pode ser desfeito" : $"{commands.Count} comandos deste script não podem ser desfeitos";
        var body = commands.Count == 1
            ? $"**{commands[0].Text}** vale assim que o servidor terminar, {place}."
            : $"Cada um vale assim que o servidor terminar, {place}:\n" + ListCommands(commands);
        if (destroys) body += "\n\nIsso **apaga dados**. Depois, só um backup traz de volta.";
        return new WarningDialog(
            title,
            body,
            "O botão Desfazer não aparece depois de executar.",
            new FlatButton("Voltar ao editor", ButtonKind.Primary) { DialogResult = DialogResult.Cancel },
            new FlatButton("Executar sem poder desfazer", destroys ? ButtonKind.Danger : ButtonKind.Normal) { DialogResult = DialogResult.Yes },
            wordToType: plan.WordToType);
    }

    /// <returns>Yes para confirmar e fechar, No para desfazer e fechar, Cancel para voltar.</returns>
    public static DialogResult AskToClose(IWin32Window owner, PendingChange change, string tab)
    {
        var rows = change.DescribeRows();
        using var dialog = new WarningDialog(
            rows is null ? "Há uma alteração sem confirmar" : $"Há {rows} sem confirmar",
            $"A aba **{tab}** tem uma alteração em {change.Database} que ainda não foi gravada. O que fazer com ela?",
            "",
            new FlatButton("Desfazer e fechar", ButtonKind.Primary) { DialogResult = DialogResult.No },
            new FlatButton("Confirmar e fechar") { DialogResult = DialogResult.Yes, Enabled = change.CanConfirm },
            new FlatButton("Voltar"));
        return dialog.ShowDialog(owner);
    }

    private static string ListCommands(IReadOnlyList<RiskyStatement> statements)
    {
        var lines = statements.Take(MaximumListed).Select(s => $"**{s.Text}**, na linha {s.Line}").ToList();
        if (statements.Count > MaximumListed) lines.Add($"e mais {statements.Count - MaximumListed}");
        return string.Join("\n", lines);
    }

    private static void DescribeDestructive(IReadOnlyList<RiskyStatement> statements, string place, List<string> titles, List<string> body)
    {
        titles.Add(statements.Count == 1 ? $"{statements[0].Command} apaga dados" : $"{statements.Count} comandos deste script apagam dados");
        body.Add(statements.Count == 1
            ? $"**{statements[0].Text}** apaga {(statements[0].Command.StartsWith("ALTER", StringComparison.Ordinal) ? "uma coluna com tudo o que há nela" : "tudo o que há ali")}, {place}."
            : $"Eles apagam dados, {place}:\n" + ListCommands(statements));
    }

    private static void DescribeWithoutWhere(IReadOnlyList<RiskyStatement> statements, string place, List<string> titles, List<string> body)
    {
        if (statements.Count > 1)
        {
            titles.Add($"{statements.Count} comandos deste script não têm WHERE");
            var lines = statements.Take(MaximumListed).Select(s => $"{s.Command} em **{s.Table ?? "?"}**, na linha {s.Line}").ToList();
            if (statements.Count > MaximumListed) lines.Add($"e mais {statements.Count - MaximumListed}");
            body.Add($"Eles podem atingir **todas as linhas** das tabelas, {place}:\n" + string.Join("\n", lines));
            return;
        }

        var statement = statements[0];
        var action = statement.Command.ToUpperInvariant() switch
        {
            "UPDATE" => "alterar",
            "DELETE" => "apagar",
            _ => "",
        };
        if (action.Length == 0)
        {
            titles.Add($"Este {statement.Command} pode atingir a tabela inteira");
            body.Add($"Ele tem outra alteração de dados dentro dele, e não dá para saber quais linhas serão atingidas, {place}.");
            return;
        }

        titles.Add($"Este {statement.Command} não tem WHERE");
        var table = statement.Table is null ? "" : $" da tabela **{statement.Table}**";
        body.Add($"Ele pode {action} **todas as linhas**{table}, {place}.");
    }

    private static void DescribeUnpredictable(
        RiskyStatement statement, string place, bool mayCommitAlone, List<string> titles, List<string> body)
    {
        var command = statement.Command.ToUpperInvariant();
        if (command is "CALL" or "DO" || command.StartsWith("EXEC", StringComparison.Ordinal))
        {
            titles.Add($"Não dá para prever o efeito deste {statement.Command}");
            body.Add($"{(command == "DO" ? "Esse código" : "Uma procedure")} pode alterar qualquer dado que o seu usuário alcança, {place}.");
        }
        else
        {
            titles.Add($"O Querion não sabe o que “{statement.Command}” faz");
            body.Add($"Por segurança, o script da linha {statement.Line} em diante é tratado como se pudesse alterar dados, {place}.");
        }

        if (mayCommitAlone) body.Add("Se houver um COMMIT nesse código, parte pode ser gravada **antes** da sua confirmação.");
    }
}
