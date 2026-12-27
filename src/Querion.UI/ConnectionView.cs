using System;
using System.Drawing;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Querion.Core;
using Querion.Core.Execution;

namespace Querion.UI;

/// <summary>Pede os dados da conexão e conecta.</summary>
internal sealed class ConnectionView : UserControl
{
    private const int FieldWidth = 340;

    private readonly IDatabaseProvider provider;
    private readonly TextBox server = CreateField("Servidor");
    private readonly TextBox database = CreateField("Banco");
    private readonly ComboBox authentication = new()
    {
        AccessibleName = "Autenticação",
        DropDownStyle = ComboBoxStyle.DropDownList,
        Width = FieldWidth,
    };

    private readonly TextBox user = CreateField("Usuário");
    private readonly TextBox password = CreateField("Senha");
    private readonly Label heading = new() { AutoSize = true, ForeColor = Theme.Danger, Margin = new Padding(0, 12, 0, 6), MaximumSize = new Size(FieldWidth, 0) };
    private readonly Label explanation = new() { AutoSize = true, MaximumSize = new Size(FieldWidth, 0) };
    private readonly TextBox original = new()
    {
        AccessibleName = "Mensagem original",
        BackColor = Theme.Background,
        BorderStyle = BorderStyle.None,
        ForeColor = Theme.MutedText,
        Height = 64,
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        TabStop = false,
        Width = FieldWidth,
    };

    private readonly Button connect = CreateButton("Conectar");
    private readonly Button cancel = CreateButton("Cancelar");
    private readonly Button connectAnyway = CreateButton("Conectar mesmo assim");

    private CancellationTokenSource? connecting;
    private ConnectionSettings? unconfirmed;

    public ConnectionView(IDatabaseProvider provider)
    {
        this.provider = provider;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Theme.Background;

        authentication.Items.AddRange(["Usuário do Windows", "Usuário do SQL Server"]);
        authentication.SelectedIndex = 0;
        authentication.SelectedIndexChanged += (_, _) => UpdateState();
        password.UseSystemPasswordChar = true;
        connect.Click += async (_, _) => await ConnectAsync(ReadSettings());
        connectAnyway.Click += async (_, _) => await ConnectAsync(unconfirmed!.TrustingAnyCertificate());
        cancel.Click += (_, _) => Cancel();

        var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 12, 0, 0), WrapContents = false };
        buttons.Controls.AddRange([connect, cancel, connectAnyway]);

        // Preso ao topo, para os campos não mudarem de lugar quando uma mensagem aparece.
        var fields = new TableLayoutPanel
        {
            Anchor = AnchorStyles.Top,
            AutoSize = true,
            ColumnCount = 2,
            Margin = new Padding(0, 96, 0, 24),
        };
        AddRow(fields, "Servidor", server);
        AddRow(fields, "Banco (opcional)", database);
        AddRow(fields, "Autenticação", authentication);
        AddRow(fields, "Usuário", user);
        AddRow(fields, "Senha", password);
        AddRow(fields, "", buttons);
        AddRow(fields, "", heading);
        AddRow(fields, "", explanation);
        AddRow(fields, "", original);

        var center = new TableLayoutPanel { AutoScroll = true, Dock = DockStyle.Fill };
        center.Controls.Add(fields);
        Controls.Add(center);
        ShowNotice("", "", "");
        UpdateState();
        ResumeLayout(true);
    }

    public event Action<DatabaseSession>? Connected;

    /// <summary>Prepara a tela para outra conexão, mantendo o que não é segredo.</summary>
    public void Reset()
    {
        ShowNotice("", "", "");
        UpdateState();
        server.Focus();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        UpdateState();
        ActiveControl = server;
    }

    private static TextBox CreateField(string name) => new() { AccessibleName = name, Width = FieldWidth };

    private static Button CreateButton(string text) => new()
    {
        AutoSize = true,
        Margin = new Padding(0, 0, 8, 0),
        Padding = new Padding(8, 2, 8, 2),
        Text = text,
        UseVisualStyleBackColor = true,
    };

    private static void AddRow(TableLayoutPanel table, string label, Control control)
    {
        var caption = new Label { Anchor = AnchorStyles.Left, AutoSize = true, Margin = new Padding(0, 0, 12, 0), Text = label };
        control.Margin = control.Margin with { Left = 0 };
        table.Controls.Add(caption, 0, table.RowCount);
        table.Controls.Add(control, 1, table.RowCount);
        table.RowCount++;
    }

    private static SecureString ToSecureString(string text)
    {
        var secure = new SecureString();
        foreach (var character in text) secure.AppendChar(character);
        secure.MakeReadOnly();
        return secure;
    }

    private bool UsesWindowsAccount => authentication.SelectedIndex == 0;

    private ConnectionSettings ReadSettings()
    {
        var name = database.Text.Trim();
        return new ConnectionSettings(
            server.Text.Trim(),
            name.Length > 0 ? name : null,
            UsesWindowsAccount ? null : user.Text,
            UsesWindowsAccount ? null : ToSecureString(password.Text));
    }

    private async Task ConnectAsync(ConnectionSettings settings)
    {
        if (settings.Server.Length == 0 || settings.User?.Trim().Length == 0)
        {
            ShowNotice(settings.Server.Length == 0 ? "Informe o servidor." : "Informe o usuário.", "", "");
            return;
        }

        using var cancellation = new CancellationTokenSource();
        connecting = cancellation;
        unconfirmed = null;
        ShowNotice("", "Conectando…", "");
        UpdateState();

        DatabaseSession? session = null;
        try
        {
            session = await DatabaseSession.ConnectAsync(provider, settings, cancellation.Token);
            ShowNotice("", "", "");
        }
        catch (OperationCanceledException)
        {
            ShowNotice("", "", "");
        }
        catch (Exception error)
        {
            ShowError(provider.Describe(error), settings);
        }

        connecting = null;
        if (IsDisposed)
        {
            session?.Dispose();
            return;
        }

        if (session is not null) password.Clear();
        UpdateState();
        if (session is not null) Connected?.Invoke(session);
    }

    private void Cancel()
    {
        connecting?.Cancel();
        if (unconfirmed is null) return;
        unconfirmed = null;
        ShowNotice("", "", "");
        UpdateState();
    }

    private void ShowError(DatabaseError error, ConnectionSettings settings)
    {
        if (error.Kind != DatabaseErrorKind.UntrustedCertificate)
        {
            ShowNotice(error.Message, "", error.Original);
            return;
        }

        unconfirmed = settings;
        ShowNotice(
            error.Message,
            "Isso é comum em servidores internos, que usam um certificado próprio. Mas também pode ser outro computador se "
                + "passando por este servidor. Continue só se você confia nesta rede.",
            error.Original);
    }

    private void ShowNotice(string title, string text, string originalText)
    {
        heading.Text = title;
        explanation.Text = text;
        original.Text = originalText;
        heading.Visible = title.Length > 0;
        explanation.Visible = text.Length > 0;
        original.Visible = originalText.Length > 0;
    }

    private void UpdateState()
    {
        var editing = connecting is null && unconfirmed is null;
        server.Enabled = database.Enabled = authentication.Enabled = editing;
        user.Enabled = password.Enabled = editing && !UsesWindowsAccount;
        connect.Visible = editing;
        cancel.Visible = !editing;
        connectAnyway.Visible = unconfirmed is not null;

        if (FindForm() is { } form) form.AcceptButton = editing ? connect : cancel;
        if (unconfirmed is not null) cancel.Focus();
    }
}
