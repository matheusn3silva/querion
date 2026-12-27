using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Querion.Core.Execution;
using Querion.Core.Sql;

namespace Querion.UI;

/// <summary>Editor, resultado e mensagens de uma conexão.</summary>
internal sealed class QueryView : UserControl
{
    private static readonly int[] RowLimits = [100, 1_000, 10_000, 100_000];

    private readonly DatabaseSession session;
    private readonly SqlEditor editor = new() { AccessibleName = "Comando SQL", Dock = DockStyle.Fill };
    private readonly ResultGrid grid = new() { AccessibleName = "Resultado", Dock = DockStyle.Fill };
    private readonly TextBox messages = new()
    {
        AccessibleName = "Mensagens",
        BackColor = Theme.Surface,
        BorderStyle = BorderStyle.None,
        Dock = DockStyle.Fill,
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
    };

    private readonly TabControl output = new() { Dock = DockStyle.Fill };
    private readonly TabPage resultPage = new("Resultado") { BackColor = Theme.Surface };
    private readonly TabPage messagePage = new("Mensagens") { BackColor = Theme.Surface };
    private readonly ToolStripButton execute = new("▶ Executar") { ToolTipText = "Executar a seleção ou tudo (F5)" };
    private readonly ToolStripButton stop = new("■ Parar") { ToolTipText = "Cancelar a execução (Esc)" };
    private readonly ToolStripComboBox databases = CreateChoice("Banco", 180);
    private readonly ToolStripComboBox limits = CreateChoice("Limite de linhas", 80);
    private readonly ToolStripButton disconnect = new("Trocar conexão") { Alignment = ToolStripItemAlignment.Right };
    private readonly ToolStrip resultBar = CreateBar();
    private readonly ToolStripComboBox resultChoice = CreateChoice("Resultado mostrado", 160);
    private readonly ToolStripLabel notice = new();
    private readonly ToolStripStatusLabel connectionStatus = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripStatusLabel runStatus = new();
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 100 };
    private readonly Font editorFont = Theme.CreateEditorFont();

    private QueryRun? run;
    private int shownMessages;
    private bool isChangingDatabase;

    public QueryView(DatabaseSession session)
    {
        this.session = session;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Theme.Background;

        editor.Font = editorFont;
        messages.Font = editorFont;
        FillDatabases();
        foreach (var limit in RowLimits) limits.Items.Add(limit.ToString("N0", CultureInfo.CurrentCulture));
        limits.SelectedIndex = 1;

        execute.Click += (_, _) => Execute();
        stop.Click += async (_, _) => await StopAsync();
        disconnect.Click += (_, _) => DisconnectRequested?.Invoke();
        databases.SelectedIndexChanged += async (_, _) => await ChangeDatabaseAsync();
        resultChoice.SelectedIndexChanged += (_, _) => RenderResult();
        refresh.Tick += (_, _) => RenderRun();

        var bar = CreateBar();
        bar.Items.AddRange([
            execute, stop, new ToolStripSeparator(), new ToolStripLabel("Banco:"), databases,
            new ToolStripLabel("Limite de linhas:"), limits, disconnect]);
        resultBar.Items.AddRange([resultChoice, notice]);
        resultBar.Visible = false;
        resultPage.Controls.Add(grid);
        resultPage.Controls.Add(resultBar);
        messagePage.Controls.Add(messages);
        output.TabPages.AddRange([resultPage, messagePage]);

        var split = new SplitContainer
        {
            BackColor = Theme.Border,
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            Size = new Size(960, 540),
            SplitterDistance = 220,
        };
        split.Panel1.BackColor = Theme.Surface;
        split.Panel2.BackColor = Theme.Background;
        split.Panel1.Padding = new Padding(8, 6, 0, 0);
        split.Panel1.Controls.Add(editor);
        split.Panel2.Controls.Add(output);

        var status = new StatusStrip { BackColor = Theme.Background, SizingGrip = false };
        status.Items.AddRange([connectionStatus, runStatus]);

        Controls.Add(split);
        Controls.Add(bar);
        Controls.Add(status);
        UpdateState();
        ResumeLayout(true);
    }

    public event Action? DisconnectRequested;

    /// <summary>Vai até a tela mostrar o fim da execução, e não só até a execução terminar.</summary>
    private bool IsRunning => refresh.Enabled;

    public void FocusEditor() => editor.Focus();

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
            case Keys.Control | Keys.A when editor.Focused:
                editor.SelectAll();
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
            editorFont.Dispose();
        }

        base.Dispose(disposing);
    }

    private static ToolStrip CreateBar() => new()
    {
        BackColor = Theme.Background,
        GripStyle = ToolStripGripStyle.Hidden,
        Padding = new Padding(6, 3, 6, 3),
        RenderMode = ToolStripRenderMode.System,
    };

    private static ToolStripComboBox CreateChoice(string name, int width) => new()
    {
        AccessibleName = name,
        AutoSize = false,
        DropDownStyle = ComboBoxStyle.DropDownList,
        Width = width,
    };

    private void Execute()
    {
        if (IsRunning || isChangingDatabase) return;

        var hasSelection = editor.SelectionLength > 0;
        var script = hasSelection ? editor.SelectedText : editor.Text;
        var firstLine = hasSelection ? BatchSplitter.LineAt(editor.Text, editor.SelectionStart) : 1;

        shownMessages = 0;
        messages.Clear();
        resultChoice.Items.Clear();
        resultBar.Visible = false;
        grid.Render(null);
        output.SelectedTab = resultPage;

        run = session.Start(script, firstLine, RowLimits[limits.SelectedIndex]);
        refresh.Start();
        UpdateState();
    }

    private async Task StopAsync()
    {
        stop.Enabled = false;
        await session.StopAsync();
        RenderRun();
    }

    /// <summary>Mostra o que chegou até agora. Roda a cada 100 ms durante a execução.</summary>
    private void RenderRun()
    {
        if (run is null || IsDisposed) return;

        // Lido antes do conteúdo: se já terminou aqui, tudo o que chegou aparece nesta passada.
        var outcome = run.Outcome;
        if (outcome != QueryOutcome.Running) refresh.Stop();

        var results = run.Results;
        for (var i = resultChoice.Items.Count; i < results.Count; i++) resultChoice.Items.Add($"Resultado {i + 1}");
        if (resultChoice.SelectedIndex < 0 && results.Count > 0) resultChoice.SelectedIndex = 0;
        RenderResult();
        RenderMessages(run.Messages);

        if (outcome == QueryOutcome.Running)
        {
            runStatus.Text = $"Executando… {FormatElapsed(run.Elapsed)}";
            return;
        }

        var problem = outcome is QueryOutcome.Failed or QueryOutcome.Blocked;
        if (problem || results.Count == 0) output.SelectedTab = messagePage;
        UpdateState();
    }

    private void RenderResult()
    {
        if (run is null || resultChoice.SelectedIndex < 0) return;

        var results = run.Results;
        var result = results[resultChoice.SelectedIndex];
        grid.Render(result);
        resultChoice.Visible = results.Count > 1;
        notice.Text = result.IsPartial
            ? string.Format(CultureInfo.CurrentCulture, "Mostrando as primeiras {0:N0} linhas", result.RowCount)
            : "";
        resultBar.Visible = results.Count > 1 || result.IsPartial;
        if (!IsRunning) runStatus.Text = $"{FormatRows(result.RowCount)} · {FormatElapsed(run.Elapsed)}";
    }

    private void RenderMessages(IReadOnlyList<string> all)
    {
        for (; shownMessages < all.Count; shownMessages++)
        {
            messages.AppendText(all[shownMessages] + Environment.NewLine);
        }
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
        catch (Exception error)
        {
            var described = session.Describe(error);
            messages.Text = $"{described.Message}{Environment.NewLine}{Environment.NewLine}{described.Original}";
            output.SelectedTab = messagePage;
        }

        if (IsDisposed) return;
        FillDatabases();
        isChangingDatabase = false;
        UpdateState();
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
        var user = session.Settings.User ?? $@"{Environment.UserDomainName}\{Environment.UserName}";
        connectionStatus.Text = $"{session.Settings.Server} · {user} · {session.Database}";
        if (run is not null && !IsRunning && run.Results.Count == 0) runStatus.Text = FormatElapsed(run.Elapsed);
    }

    private static string FormatRows(int rows) =>
        rows == 1 ? "1 linha" : string.Format(CultureInfo.CurrentCulture, "{0:N0} linhas", rows);

    private static string FormatElapsed(TimeSpan elapsed) =>
        string.Format(CultureInfo.CurrentCulture, "{0:N2} s", elapsed.TotalSeconds);
}
