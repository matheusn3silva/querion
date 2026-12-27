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
using Querion.Core.Execution;

namespace Querion.UI;

/// <summary>Editor, resultado e mensagens de uma conexão.</summary>
internal sealed class QueryView : Panel
{
    private const int ResultPage = 0;
    private const int MessagePage = 1;

    private static readonly int[] RowLimits = [100, 1_000, 10_000, 100_000];

    private readonly DatabaseSession session;
    private readonly FlatButton execute = new("▶  Executar", ButtonKind.Primary) { AccessibleName = "Executar", TabStop = false };
    private readonly FlatButton stop = new("■  Parar", ButtonKind.Danger) { AccessibleName = "Parar", TabStop = false };
    private readonly ComboBox databases = CreateChoice("Banco", 170);
    private readonly ComboBox limits = CreateChoice("Limite de linhas", 88);
    private readonly CodeEditor editor = new() { AccessibleName = "Comando SQL", Dock = DockStyle.Fill };
    private readonly ProgressLine progress = new() { Dock = DockStyle.Top };
    private readonly SwitchBar pages = new("Resultado", "Mensagens");
    private readonly FlatButton export = new("Exportar CSV") { Height = Dpi.Px(26), TabStop = false };
    private readonly Panel information = new() { BackColor = Theme.Information, Dock = DockStyle.Top, Height = Dpi.Px(43), Visible = false };
    private readonly Label resultLabel = new() { AutoSize = true, ForeColor = Theme.MutedText, Text = "Mostrar" };
    private readonly ComboBox resultChoice = CreateChoice("Resultado mostrado", 150);
    private readonly Label informationText = new() { AutoSize = true };
    private readonly ResultGrid grid = new() { AccessibleName = "Resultado", Dock = DockStyle.Fill };
    private readonly MessageView messages = new() { Dock = DockStyle.Fill, Visible = false };
    private readonly Footer footer = new();
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 100 };

    private QueryRun? run;
    private bool isChangingDatabase;

    public QueryView(OpenedConnection connection)
    {
        session = connection.Session;
        SuspendLayout();
        BackColor = Theme.Background;
        Dock = DockStyle.Fill;
        Font = Theme.Fonts.Interface;
        ForeColor = Theme.Text;
        footer.BackColor = Theme.Of(connection.Color);

        FillDatabases();
        foreach (var limit in RowLimits) limits.Items.Add(limit.ToString("N0", CultureInfo.CurrentCulture));
        limits.SelectedIndex = 1;

        execute.Click += (_, _) => Execute();
        stop.Click += async (_, _) => await StopAsync();
        databases.SelectedIndexChanged += async (_, _) => await ChangeDatabaseAsync();
        resultChoice.SelectedIndexChanged += (_, _) => RenderResult();
        pages.SelectedChanged += ShowPage;
        export.Click += async (_, _) => await ExportAsync();
        grid.ExportRequested += async () => await ExportAsync();
        messages.LineRequested += editor.GoToLine;
        refresh.Tick += (_, _) => RenderRun();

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
        split.Panel2.Controls.AddRange([grid, messages, information, pages, progress]);
        Controls.Add(split);
        Controls.Add(CreateToolbar());
        Controls.Add(footer);

        if (connection.Warning is { } warning)
        {
            messages.Render("A conexão não foi salva", "Você pode usar o programa normalmente.", warning);
            pages.Selected = MessagePage;
        }

        UpdateState();
        ResumeLayout(true);
    }

    public string EditorText
    {
        get => editor.Text;
        set => editor.Text = value;
    }

    private bool IsRunning => refresh.Enabled;

    public void FocusEditor() => editor.Focus();

    /// <summary>Outra sessão com a mesma conexão, para uma aba nova.</summary>
    public DatabaseSession CloneSession() => session.Clone();

    public void CloseIfIdle(TimeSpan limit) => session.CloseIfIdle(limit);

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.F5:
            case Keys.Control | Keys.Enter:
                Execute();
                return true;
            case Keys.Escape when IsRunning:
                _ = StopAsync();
                return true;
            default:
                return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            refresh.Dispose();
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
        var databaseLabel = new Label { AutoSize = true, ForeColor = Theme.MutedText, Text = "Banco" };
        var limitLabel = new Label { AutoSize = true, ForeColor = Theme.MutedText, Text = "Limite de linhas" };
        bar.Controls.AddRange([execute, stop, separator, databaseLabel, databases, limitLabel, limits]);

        var x = Dpi.Px(12);
        Place(execute, 8);
        Place(stop, 16);
        Place(separator, 12);
        Place(databaseLabel, 4);
        Place(databases, 20);
        Place(limitLabel, 4);
        Place(limits, 0);
        return bar;

        void Place(Control control, int gap)
        {
            var width = control is Label { AutoSize: true } ? control.PreferredSize.Width : control.Width;
            var height = control is Label { AutoSize: true } ? control.PreferredSize.Height : control.Height;
            control.Location = new Point(x, ((bar.Height - height) / 2) + (control is Label { AutoSize: true } ? Dpi.Px(1) : 0));
            x += width + Dpi.Px(gap);
        }
    }

    private void Execute()
    {
        if (IsRunning || isChangingDatabase) return;

        var script = editor.HasSelection ? editor.SelectedText : editor.Text;
        var firstLine = editor.HasSelection ? editor.SelectionFirstLine : 1;
        editor.ErrorLine = null;
        resultChoice.Items.Clear();
        information.Visible = false;
        grid.Render(null);
        messages.Render("", "", "");
        pages.Selected = ResultPage;

        run = session.Start(script, firstLine, RowLimits[limits.SelectedIndex]);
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
        UpdateState();
    }

    private void RenderOutcome(QueryOutcome outcome, int resultCount)
    {
        var log = string.Join(Environment.NewLine, run!.Messages);
        var elapsed = FormatElapsed(run.Elapsed);
        if (run.Problem is { } problem)
        {
            var before = log.Length > 0 ? log + Environment.NewLine + Environment.NewLine : "";
            messages.Render(
                problem.Title,
                problem.Advice,
                before + problem.Original,
                isProblem: true,
                problem.Line,
                problem.Original is null ? "" : "Mensagem original do SQL Server");
            editor.ErrorLine = problem.Line;
            pages.Selected = MessagePage;
            footer.Status = outcome == QueryOutcome.Blocked ? "Não executado" : $"Falhou · {elapsed}";
            return;
        }

        var isCancelled = outcome == QueryOutcome.Cancelled;
        messages.Render(isCancelled ? "Consulta cancelada" : "Consulta concluída", isCancelled ? "As linhas que já tinham chegado continuam na grade." : "", log);
        if (resultCount == 0) pages.Selected = MessagePage;
        if (isCancelled) footer.Status = $"Cancelada · {elapsed}";
        else if (resultCount == 0) footer.Status = elapsed;
    }

    private void RenderResult()
    {
        if (run is null || resultChoice.SelectedIndex < 0) return;

        var results = run.Results;
        var result = results[resultChoice.SelectedIndex];
        for (var i = 0; i < results.Count; i++)
        {
            var text = $"Resultado {i + 1} de {results.Count}";
            if (!Equals(resultChoice.Items[i], text)) resultChoice.Items[i] = text;
        }

        grid.Render(result);
        RenderInformation(result, results.Count);
        export.Enabled = !IsRunning && result.RowCount > 0;
        if (!IsRunning) footer.Status = $"{FormatRows(result.RowCount)} · {FormatElapsed(run.Elapsed)}";
    }

    private void RenderInformation(ResultSet result, int resultCount)
    {
        var parts = new List<string>();
        if (result.IsPartial) parts.Add(string.Format(CultureInfo.CurrentCulture, "Mostrando as primeiras {0:N0} linhas. Há mais no servidor.", result.RowCount));
        if (result.HasCutValue) parts.Add("Valores com mais de 1 MB foram cortados.");

        informationText.Text = string.Join(" ", parts);
        resultLabel.Visible = resultChoice.Visible = resultCount > 1;
        information.Visible = resultCount > 1 || parts.Count > 0;
        var textTop = (information.Height - informationText.PreferredHeight) / 2;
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
        if (isChangingDatabase || databases.SelectedItem is not string name || name == session.Database) return;

        isChangingDatabase = true;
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
            messages.Render(described.Title, described.Advice, described.Original, isProblem: true, captionText: "Mensagem original do SQL Server");
            pages.Selected = MessagePage;
        }

        if (IsDisposed) return;
        FillDatabases();
        isChangingDatabase = false;
        UpdateState();
        editor.Focus();
    }

    private void FillDatabases()
    {
        if (databases.Items.Count == 0)
        {
            foreach (var name in session.Databases) databases.Items.Add(name);
            if (!databases.Items.Contains(session.Database)) databases.Items.Insert(0, session.Database);
        }

        databases.SelectedItem = session.Database;
    }

    private void UpdateState()
    {
        var idle = !IsRunning && !isChangingDatabase;
        execute.Enabled = databases.Enabled = limits.Enabled = idle;
        stop.Enabled = IsRunning;
        export.Enabled = idle && grid.Result?.RowCount > 0;
        footer.Text = $"{session.Settings.Server} · {session.Settings.User ?? $@"{Environment.UserDomainName}\{Environment.UserName}"} · {session.Database}";
    }

    private static string FormatRows(int rows) =>
        rows == 1 ? "1 linha" : string.Format(CultureInfo.CurrentCulture, "{0:N0} linhas", rows);

    private static string FormatElapsed(TimeSpan elapsed) =>
        string.Format(CultureInfo.CurrentCulture, "{0:N2} s", elapsed.TotalSeconds);
}
