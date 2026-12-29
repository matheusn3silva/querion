using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Querion.Core;
using Querion.Core.Catalog;
using Querion.Core.Execution;
using Querion.Core.Sql;

namespace Querion.UI;

/// <summary>Editor, resultado e mensagens de uma conexão.</summary>
internal sealed class QueryView : Panel
{
    private const int ResultPage = 0;
    private const int MessagePage = 1;

    private static readonly int[] RowLimits = [100, 1_000, 10_000, 100_000];

    private const string CheckNote = "Este resultado já inclui a alteração, que **ainda não foi gravada**.";

    private readonly DatabaseSession session;
    private readonly CatalogSession catalog;
    private readonly string connectionName;
    private readonly FlatButton execute = new("▶  Executar", ButtonKind.Primary) { AccessibleName = "Executar", TabStop = false };
    private readonly FlatButton stop = new("■  Parar", ButtonKind.Danger) { AccessibleName = "Parar", TabStop = false };
    private readonly ComboBox databases = CreateChoice("", 170);
    private readonly ComboBox limits = CreateChoice("Limite de linhas", 88);
    private readonly CodeEditor editor;
    private readonly ProgressLine progress = new() { Dock = DockStyle.Top };
    private readonly SwitchBar pages = new("Resultado", "Mensagens");
    private readonly FlatButton export = new("Exportar CSV") { Height = Dpi.Px(26), TabStop = false };
    private readonly Panel information = new() { BackColor = Theme.Information, Dock = DockStyle.Top, Height = Dpi.Px(43), Visible = false };
    private readonly Label resultLabel = new() { AutoSize = true, ForeColor = Theme.MutedText, Text = "Mostrar" };
    private readonly ComboBox resultChoice = CreateChoice("Resultado mostrado", 150);
    private readonly RichText informationText = new();
    private readonly ResultGrid grid = new() { AccessibleName = "Resultado", Dock = DockStyle.Fill };
    private readonly MessageView messages = new() { Dock = DockStyle.Fill, Visible = false };
    private readonly Footer footer = new();
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 100 };
    private readonly System.Windows.Forms.Timer countdown = new() { Interval = 250 };
    private readonly FlatButton tables = new("Tabelas") { TabStop = false };
    private readonly FlatButton scripts = new("Scripts") { TabStop = false };
    private readonly FlatButton shortcuts = new("Atalhos") { TabStop = false };
    private readonly ConfirmationBand band;
    private readonly Panel toolbar;

    private QueryRun? run;

    /// <summary>Script da última execução.</summary>
    private ScriptPlan? lastPlan;

    /// <summary>Aviso sobre o resultado de um SELECT feito com uma alteração pendente, ou vazio.</summary>
    private string resultNote = "";

    /// <summary>Alteração mostrada na faixa.</summary>
    private PendingChange? shownChange;

    /// <summary>Esperando algo que não é uma execução: o aviso, a troca de banco ou a decisão.</summary>
    private bool isBusy;

    /// <summary>Lista que está na caixa de bancos.</summary>
    private IReadOnlyList<string>? shownDatabases;

    /// <summary>Texto que o programa escreveu e que pode dar lugar a outro, ou nulo.</summary>
    private string? disposableText;

    public QueryView(OpenedConnection connection)
    {
        session = connection.Session;
        catalog = connection.Catalog;
        connectionName = connection.Name;
        databases.AccessibleName = char.ToUpperInvariant(session.Product.PlaceName[0]) + session.Product.PlaceName.Substring(1);
        editor = new CodeEditor(session.Product.Dialect) { AccessibleName = "Comando SQL", Dock = DockStyle.Fill };
        band = new ConfirmationBand(connection.Name) { Visible = false };
        toolbar = CreateToolbar();
        SuspendLayout();
        BackColor = Theme.Background;
        Dock = DockStyle.Fill;
        Font = Theme.Fonts.Interface;
        ForeColor = Theme.Text;
        footer.BackColor = Theme.Of(connection.Color);

        FillDatabases();
        foreach (var limit in RowLimits) limits.Items.Add(limit.ToString("N0", CultureInfo.CurrentCulture));
        limits.SelectedIndex = 1;

        execute.Click += async (_, _) => await ExecuteAsync();
        stop.Click += async (_, _) => await StopAsync();
        databases.SelectedIndexChanged += async (_, _) => await ChangeDatabaseAsync();
        resultChoice.SelectedIndexChanged += (_, _) => RenderResult();
        pages.SelectedChanged += ShowPage;
        export.Click += async (_, _) => await ExportAsync();
        grid.ExportRequested += async () => await ExportAsync();
        messages.LineRequested += editor.GoToLine;
        messages.RetryRequested += async () => await RetryAsync();
        refresh.Tick += (_, _) => RenderRun();
        countdown.Tick += (_, _) => RenderPending();
        tables.Click += (_, _) => ActionRequested?.Invoke(ShortcutMap.Tables);
        scripts.Click += (_, _) => ActionRequested?.Invoke(ShortcutMap.Scripts);
        shortcuts.Click += (_, _) => ActionRequested?.Invoke(ShortcutMap.Shortcuts);
        band.UndoRequested += async () => await DecideAsync(confirm: false);
        band.ConfirmRequested += async () => await DecideAsync(confirm: true);

        information.Controls.Add(resultLabel);
        information.Controls.Add(resultChoice);
        information.Controls.Add(informationText);
        pages.Controls.Add(export);
        pages.Resize += (_, _) => export.Location = new Point(pages.Width - export.Width - Dpi.Px(12), Dpi.Px(4));

        // O tamanho vem primeiro: o controle recusa mínimos que não cabem no tamanho atual.
        var split = new SplitContainer
        {
            BackColor = Theme.FieldBorder,
            FixedPanel = FixedPanel.Panel1,
            Orientation = Orientation.Horizontal,
            Size = new Size(Dpi.Px(1000), Dpi.Px(560)),
            TabStop = false,
        };
        split.SplitterWidth = Dpi.Px(3);
        split.SplitterDistance = Dpi.Px(176);
        split.Panel1MinSize = Dpi.Px(60);
        split.Panel2MinSize = Dpi.Px(120);
        split.Dock = DockStyle.Fill;
        split.Panel1.Controls.Add(editor);
        split.Panel2.BackColor = Theme.Background;

        // Quem usa Dock é posicionado do último para o primeiro.
        split.Panel2.Controls.AddRange([grid, messages, information, pages, band, progress]);
        Controls.Add(split);
        Controls.Add(toolbar);
        Controls.Add(footer);

        if (connection.Warning is { } warning)
        {
            messages.Render("A conexão não foi salva", "Você pode usar o programa normalmente.", warning);
            pages.Selected = MessagePage;
        }

        UpdateState();
        ResumeLayout(true);
    }

    /// <summary>Passou a ter, ou deixou de ter, alteração à espera de confirmação.</summary>
    public event Action? PendingChanged;

    /// <summary>Um script criou, mudou ou apagou algo que a árvore pode estar mostrando.</summary>
    public event Action? StructureChanged;

    /// <summary>Um botão pediu uma ação da janela.</summary>
    public event Action<string>? ActionRequested;

    public bool IsPending => shownChange is not null;

    /// <summary>Dá para trocar o texto do editor sem perder nada nem atrapalhar uma execução.</summary>
    public bool IsFree => !IsRunning && !isBusy && !IsPending && (editor.Text.Trim().Length == 0 || editor.Text == disposableText);

    /// <summary>Script salvo que está no editor, ou nulo.</summary>
    public string? ScriptName { get; private set; }

    public string ScriptText => editor.Text;

    public DatabaseSession Session => session;

    private bool IsRunning => refresh.Enabled;

    private string OriginalCaption => $"Mensagem original do {session.Product.Name}";

    public void FocusEditor() => editor.Focus();

    /// <summary>Faz o que um atalho pediu.</summary>
    /// <returns>Falso se não é uma ação da consulta, ou se agora ela não se aplica.</returns>
    public bool Perform(string action)
    {
        switch (action)
        {
            case ShortcutMap.Run or ShortcutMap.RunAgain:
                execute.PerformClick();
                return true;
            case ShortcutMap.Stop when IsRunning:
                stop.PerformClick();
                return true;
            case ShortcutMap.Export:
                export.PerformClick();
                return true;
            default:
                return false;
        }
    }

    /// <param name="scriptName">Nome do script salvo de onde o texto veio, ou nulo.</param>
    /// <param name="isDisposable">O programa escreveu este texto. Se o usuário não mexer, a próxima consulta usa a mesma aba.</param>
    public void ShowScript(string text, string? scriptName, bool isDisposable)
    {
        editor.Text = text;
        ScriptName = scriptName;
        disposableText = isDisposable ? editor.Text : null;
        if (scriptName is not null) footer.Status = $"Script aberto: {scriptName}";
        editor.Focus();
    }

    public void MarkSaved(string scriptName)
    {
        ScriptName = scriptName;
        footer.Status = $"Script salvo: {scriptName}";
    }

    public void WriteAtCursor(string text)
    {
        editor.Write(text);
        editor.Focus();
    }

    /// <summary>Mostra um problema que não veio de uma execução.</summary>
    public void ShowProblem(DatabaseError error)
    {
        messages.Render(error.Title, error.Advice, error.Original, isProblem: true, captionText: error.Original.Length > 0 ? "Detalhe" : "");
        pages.Selected = MessagePage;
    }

    /// <summary>Resolve a alteração pendente, se houver, antes de fechar a aba.</summary>
    /// <returns>Falso se a aba deve continuar aberta.</returns>
    public async Task<bool> PrepareToCloseAsync(string tabTitle)
    {
        if (session.Pending is not { } change) return true;
        if (isBusy) return false;

        var answer = Warnings.AskToClose(FindForm()!, change, tabTitle);
        if (answer is not (DialogResult.Yes or DialogResult.No)) return false;

        var confirm = answer == DialogResult.Yes;
        var ending = await DecideAsync(confirm);
        return !confirm || ending.Result == ChangeResult.Saved;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            refresh.Dispose();
            countdown.Dispose();
            session.Dispose();
        }

        base.Dispose(disposing);
    }

    private static ComboBox CreateChoice(string name, int width) => new()
    {
        AccessibleName = name,
        DropDownStyle = ComboBoxStyle.DropDownList,
        Font = Theme.Fonts.Interface,
        TabStop = false,
        Width = Dpi.Px(width),
    };

    private Panel CreateToolbar()
    {
        var bar = new Panel { Dock = DockStyle.Top, Font = Theme.Fonts.Interface, Height = Dpi.Px(46) };
        var separator = new Label { BackColor = Theme.FieldBorder, Size = new Size(1, Dpi.Px(20)) };
        var databaseLabel = new Label { AutoSize = true, ForeColor = Theme.MutedText, Text = databases.AccessibleName };
        var limitLabel = new Label { AutoSize = true, ForeColor = Theme.MutedText, Text = "Limite de linhas" };
        bar.Controls.AddRange([execute, stop, separator, databaseLabel, databases, limitLabel, limits, tables, scripts, shortcuts]);
        bar.Layout += (_, _) =>
        {
            var x = Dpi.Px(12);
            Place(execute, 8);
            Place(stop, 16);
            Place(separator, 12);
            Place(databaseLabel, 4);
            Place(databases, 20);
            Place(limitLabel, 4);
            Place(limits, 0);

            // Em janela estreita, quem cede espaço é o nome do banco. Mudar a largura refaz o layout.
            var excess = limits.Right + Dpi.Px(12) - bar.Width;
            databases.Width = Math.Max(Dpi.Px(80), Math.Min(Dpi.Px(170), databases.Width - excess));

            // Os da direita somem, do último para o primeiro, quando não cabem. As teclas continuam funcionando.
            FlatButton[] buttons = [tables, scripts, shortcuts];
            var room = bar.Width - limits.Right - Dpi.Px(20);
            var shown = 0;
            while (shown < buttons.Length && room >= buttons[shown].Width + Dpi.Px(8)) room -= buttons[shown++].Width + Dpi.Px(8);
            var right = bar.Width - Dpi.Px(12);
            for (var i = buttons.Length - 1; i >= 0; i--)
            {
                buttons[i].Visible = i < shown;
                if (i >= shown) continue;
                buttons[i].Location = new Point(right - buttons[i].Width, (bar.Height - buttons[i].Height) / 2);
                right = buttons[i].Left - Dpi.Px(8);
            }

            void Place(Control control, int gap)
            {
                var offset = control is Label { AutoSize: true } ? Dpi.Px(1) : 0;
                control.Location = new Point(x, ((bar.Height - control.Height) / 2) + offset);
                x = control.Right + Dpi.Px(gap);
            }
        };
        return bar;
    }

    private async Task ExecuteAsync()
    {
        if (IsRunning || isBusy) return;

        isBusy = true;
        UpdateState();
        var script = editor.HasSelection ? editor.SelectedText : editor.Text;
        var firstLine = editor.HasSelection ? editor.SelectionFirstLine : 1;
        var plan = await Task.Run(() => session.Product.Dialect.CreatePlan(script, firstLine));
        if (!IsDisposed) await AuthorizeAndStartAsync(plan);
    }

    /// <summary>Mostra os avisos que o script exige e, se o usuário aceitar, executa.</summary>
    private async Task AuthorizeAndStartAsync(ScriptPlan plan)
    {
        // Com alteração pendente, a sessão recusa tudo que não for SELECT. Não há o que autorizar.
        if (plan.Problem is null && !plan.IsAuthorized && session.Pending is null)
        {
            var status = footer.Status;
            footer.Status = "Aguardando você";
            if (Warnings.AskToRun(FindForm()!, plan, session.Database, connectionName, session.Product.PlaceName)) plan.Authorize();
            if (IsDisposed) return;
            footer.Status = status;
        }

        // Um banco com alguém conectado não pode ser apagado nem restaurado, e a árvore pode estar nele.
        if (plan is { Problem: null, IsAuthorized: true, Mode: ScriptMode.Immediate, ChangesServer: true } && session.Pending is null)
        {
            await catalog.CloseAsync();
            if (IsDisposed) return;
        }

        isBusy = false;
        if (plan.Problem is null && !plan.IsAuthorized && session.Pending is null)
        {
            UpdateState();
            editor.Focus();
            return;
        }

        Start(plan);
    }

    /// <summary>O servidor recusou a forma como o script rodou, e o usuário aceitou a outra que o programa ofereceu.</summary>
    private async Task RetryAsync()
    {
        if (IsRunning || isBusy || lastPlan is null || session.Pending is not null) return;
        switch (run?.Note?.Offer)
        {
            case RetryOffer.AsChange:
                lastPlan.TreatAsChange();
                Start(lastPlan);
                break;
            case RetryOffer.WithoutTransaction:
                lastPlan.TreatAsPermanent();
                isBusy = true;
                UpdateState();
                await AuthorizeAndStartAsync(lastPlan);
                break;
        }
    }

    private void Start(ScriptPlan plan)
    {
        lastPlan = plan;
        editor.ErrorLine = null;
        resultChoice.Items.Clear();
        information.Visible = false;
        grid.Render(null);
        messages.Render("", "", "");
        pages.Selected = ResultPage;

        resultNote = session.Pending is null ? "" : CheckNote;
        run = session.Start(plan, RowLimits[limits.SelectedIndex]);
        refresh.Start();
        progress.IsActive = true;
        UpdateState();
    }

    private async Task StopAsync()
    {
        stop.Enabled = false;
        await session.StopAsync();
        if (!IsDisposed) RenderRun();
    }

    /// <summary>Mostra o que chegou até agora. Roda a cada 100 ms durante a execução.</summary>
    private void RenderRun()
    {
        if (run is null || IsDisposed) return;

        // Lido antes do conteúdo: se já terminou aqui, tudo o que chegou aparece nesta passada.
        var outcome = run.Outcome;
        if (outcome != QueryOutcome.Running) refresh.Stop();

        var results = run.Results;
        for (var i = resultChoice.Items.Count; i < results.Count; i++) resultChoice.Items.Add("");
        if (resultChoice.SelectedIndex < 0 && results.Count > 0) resultChoice.SelectedIndex = 0;
        RenderResult();

        if (outcome == QueryOutcome.Running)
        {
            progress.Step();
            footer.Status = $"Executando… {FormatRows(results.Sum(r => r.RowCount))} · {FormatElapsed(run.Elapsed)}";
            return;
        }

        progress.IsActive = false;
        RenderOutcome(outcome, results.Count);
        RenderPending(isExplained: run.Note is { IsProblem: true });
        UpdateState();
        if (lastPlan?.Mode == ScriptMode.Immediate && outcome != QueryOutcome.Blocked) StructureChanged?.Invoke();
    }

    private void RenderOutcome(QueryOutcome outcome, int resultCount)
    {
        var log = string.Join(Environment.NewLine, run!.Messages);
        var elapsed = FormatElapsed(run.Elapsed);
        if (run.Note is { } note)
        {
            var before = log.Length > 0 && note.Original is not null ? log + Environment.NewLine + Environment.NewLine : log;
            messages.Render(
                note.Title,
                note.Advice,
                before + note.Original,
                note.IsProblem,
                note.Line,
                note.Original is null ? "" : OriginalCaption,
                session.Pending is not null ? "" : note.Offer switch
                {
                    RetryOffer.AsChange => "Executar com confirmação",
                    RetryOffer.WithoutTransaction => "Executar sem poder desfazer",
                    _ => "",
                });
            editor.ErrorLine = note.Line;
            if (note.IsProblem || resultCount == 0) pages.Selected = MessagePage;
        }
        else
        {
            var isCancelled = outcome == QueryOutcome.Cancelled;
            messages.Render(
                isCancelled ? "Consulta cancelada" : "Consulta concluída",
                isCancelled && resultCount > 0 ? "As linhas que já tinham chegado continuam na grade." : "",
                log);
            if (resultCount == 0) pages.Selected = MessagePage;
        }

        footer.Status = outcome switch
        {
            QueryOutcome.Blocked => "Não executado",
            QueryOutcome.Failed => $"Falhou · {elapsed}",
            QueryOutcome.Cancelled => $"Cancelada · {elapsed}",
            _ when resultCount > 0 => $"{FormatRows(run.Results[resultChoice.SelectedIndex].RowCount)} · {elapsed}",
            _ => elapsed,
        };
        if (session.Pending is not null) footer.Status = $"Transação aberta · {footer.Status}";
    }

    /// <summary>Mostra, atualiza ou tira a faixa de confirmação.</summary>
    /// <param name="isExplained">A mensagem na tela já diz que a alteração se perdeu.</param>
    private void RenderPending(bool isExplained = false)
    {
        var change = session.Pending;
        if (change is not null) band.Render(change, isBusy);
        if (ReferenceEquals(change, shownChange)) return;

        var isNew = change is not null;
        shownChange = change;
        band.Visible = isNew;
        countdown.Enabled = isNew;
        if (isNew)
        {
            // Só se o usuário está nesta aba: não rouba o foco de outra.
            if (ContainsFocus) band.FocusSafeButton();
        }
        else if (!isBusy && session.LastEnding is { } ending && !(isExplained && ending.Result == ChangeResult.Lost))
        {
            // Terminou sem o usuário pedir: acabou o prazo ou a conexão caiu.
            RenderEnding(ending);
        }

        UpdateState();
        PendingChanged?.Invoke();
    }

    private async Task<ChangeEnding> DecideAsync(bool confirm)
    {
        isBusy = true;
        var change = shownChange;
        if (shownChange is not null) band.Render(shownChange, isDeciding: true);
        UpdateState();
        var ending = await (confirm ? session.ConfirmAsync() : session.UndoAsync());
        if (IsDisposed) return ending;

        if (IsRunning) RenderRun();
        RenderPending();
        isBusy = false;
        RenderEnding(ending);
        UpdateState();
        if (ContainsFocus || band.ContainsFocus) editor.Focus();
        if (change?.Structure is not null && ending.Result == ChangeResult.Saved) StructureChanged?.Invoke();
        return ending;
    }

    private void RenderEnding(ChangeEnding ending)
    {
        messages.Render(ending.Title, ending.Advice, "", ending.IsProblem);

        // As linhas continuam na grade, então o aviso acima delas precisa dizer o que elas são agora.
        if (resultNote.Length > 0) resultNote = ending.Result == ChangeResult.Saved ? "" : "Este resultado inclui uma alteração que **não foi confirmada**.";
        RenderResult();
        pages.Selected = MessagePage;
        ShowPage();
        footer.Status = ending.Result switch
        {
            ChangeResult.Saved => "Gravado",
            ChangeResult.Unknown => "Confira no banco",
            _ => "Desfeito",
        };
    }

    private void RenderResult()
    {
        if (run is null || resultChoice.SelectedIndex < 0) return;

        // Vale o que já está na lista: outro resultado pode chegar no meio do desenho.
        var count = resultChoice.Items.Count;
        var result = run.Results[resultChoice.SelectedIndex];
        for (var i = 0; i < count; i++)
        {
            var text = $"Resultado {i + 1} de {count}";
            if (!Equals(resultChoice.Items[i], text)) resultChoice.Items[i] = text;
        }

        grid.Render(result);
        RenderInformation(result, count);
        export.Enabled = !IsRunning && result.RowCount > 0;
        if (!IsRunning && !IsPending) footer.Status = $"{FormatRows(result.RowCount)} · {FormatElapsed(run.Elapsed)}";
    }

    private void RenderInformation(ResultSet result, int resultCount)
    {
        var parts = new List<string>();
        if (resultNote.Length > 0) parts.Add(resultNote);
        if (result.IsPartial) parts.Add(string.Format(CultureInfo.CurrentCulture, "Mostrando as primeiras {0:N0} linhas. Há mais no servidor.", result.RowCount));
        if (result.HasCutValue) parts.Add("Valores com mais de 1 MB foram cortados.");

        informationText.Text = string.Join(" ", parts);
        resultLabel.Visible = resultChoice.Visible = resultCount > 1;
        information.Visible = resultCount > 1 || parts.Count > 0;
        var textTop = (information.Height - informationText.Height) / 2;
        resultLabel.Location = new Point(Dpi.Px(12), textTop);
        resultChoice.Location = new Point(resultLabel.Right + Dpi.Px(4), (information.Height - resultChoice.Height) / 2);
        informationText.Location = new Point(resultCount > 1 ? resultChoice.Right + Dpi.Px(12) : Dpi.Px(12), textTop);
    }

    private void ShowPage()
    {
        var showsMessages = pages.Selected == MessagePage;
        messages.Visible = showsMessages;
        grid.Visible = !showsMessages;
        information.Visible = !showsMessages && resultChoice.Items.Count > 0 && (informationText.Text.Length > 0 || resultChoice.Items.Count > 1);
        export.Visible = !showsMessages;
    }

    private async Task ExportAsync()
    {
        if (IsRunning || grid.Result is not { } result) return;

        using var dialog = new SaveFileDialog
        {
            DefaultExt = "csv",
            FileName = $"consulta-{DateTime.Now:yyyy-MM-dd-HHmm}.csv",
            Filter = "Planilha CSV (*.csv)|*.csv",
        };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;

        export.Enabled = false;
        var path = dialog.FileName;
        var culture = CultureInfo.CurrentCulture;
        try
        {
            await Task.Run(() =>
            {
                // Números e datas saem no formato do Windows do usuário, que é o que o Excel dele espera.
                CultureInfo.CurrentCulture = culture;
                using var output = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                ResultExport.WriteCsv(output, result, culture.TextInfo.ListSeparator);
            });
            if (IsDisposed) return;
            footer.Status = $"{FormatRows(result.RowCount)} em {Path.GetFileName(path)}";
        }
        catch (Exception reason) when (reason is IOException or UnauthorizedAccessException)
        {
            if (IsDisposed) return;
            messages.Render("Não foi possível gravar o arquivo", "Confira se ele não está aberto em outro programa e se você pode gravar nessa pasta.", reason.Message, isProblem: true);
            pages.Selected = MessagePage;
        }

        export.Enabled = true;
    }

    private async Task ChangeDatabaseAsync()
    {
        if (isBusy || databases.SelectedItem is not string name || name == session.Database) return;

        isBusy = true;
        UpdateState();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await session.ChangeDatabaseAsync(name, timeout.Token);
        }
        catch (Exception reason)
        {
            if (IsDisposed) return;
            var described = session.Describe(reason);
            messages.Render(described.Title, described.Advice, described.Original, isProblem: true, captionText: OriginalCaption);
            pages.Selected = MessagePage;
        }

        if (IsDisposed) return;
        FillDatabases();
        isBusy = false;
        UpdateState();
        editor.Focus();
    }

    private void FillDatabases()
    {
        // Um script pode ter criado ou apagado um banco.
        if (!ReferenceEquals(shownDatabases, session.Databases))
        {
            shownDatabases = session.Databases;
            databases.Items.Clear();
            foreach (var name in shownDatabases) databases.Items.Add(name);
        }

        if (!databases.Items.Contains(session.Database)) databases.Items.Insert(0, session.Database);
        databases.SelectedItem = session.Database;
    }

    private void UpdateState()
    {
        var idle = !IsRunning && !isBusy;
        execute.Enabled = limits.Enabled = idle;
        databases.Enabled = idle && !IsPending;
        execute.Text = IsPending ? "▶  Executar SELECT" : "▶  Executar";
        execute.Kind = IsPending ? ButtonKind.Normal : ButtonKind.Primary;
        toolbar.PerformLayout();
        if (!isBusy && (databases.SelectedItem as string != session.Database || !ReferenceEquals(shownDatabases, session.Databases))) FillDatabases();
        stop.Enabled = IsRunning;
        export.Enabled = idle && grid.Result?.RowCount > 0;
        footer.Text = $"{session.Settings.Server} · {session.Settings.User ?? $@"{Environment.UserDomainName}\{Environment.UserName}"} · {session.Database}";
    }

    private static string FormatRows(int rows) =>
        rows == 1 ? "1 linha" : string.Format(CultureInfo.CurrentCulture, "{0:N0} linhas", rows);

    private static string FormatElapsed(TimeSpan elapsed) =>
        string.Format(CultureInfo.CurrentCulture, "{0:N2} s", elapsed.TotalSeconds);
}
