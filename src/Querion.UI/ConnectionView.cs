using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Querion.Core;
using Querion.Core.Catalog;
using Querion.Core.Execution;
using Querion.Core.Profiles;

namespace Querion.UI;

/// <summary>Uma conexão pronta para usar.</summary>
/// <param name="catalog">Conexão da árvore de tabelas, a mesma em todas as abas desta conexão, ou nulo para criar.</param>
internal sealed class OpenedConnection(
    DatabaseSession session, string name, ConnectionColor color, string? warning, CatalogSession? catalog = null)
{
    public DatabaseSession Session { get; } = session;

    public CatalogSession Catalog { get; } = catalog ?? session.CreateCatalog();

    public string Name { get; } = name;

    public ConnectionColor Color { get; } = color;

    /// <summary>Conectou, mas algo ao salvar não deu certo.</summary>
    public string? Warning { get; } = warning;
}

/// <summary>Conexões salvas e formulário para conectar.</summary>
internal sealed class ConnectionView : Panel
{
    private readonly IDatabaseProvider provider;
    private readonly ConnectionStore store;
    private readonly IPasswordProtector protector;

    private readonly Panel side = new() { BackColor = Theme.Surface, Dock = DockStyle.Left, Width = Dpi.Px(340) };
    private readonly SavedConnectionList list = new() { Dock = DockStyle.Fill };
    private readonly Panel form = new() { AutoScroll = true, Dock = DockStyle.Fill };

    private readonly Label heading = new() { AutoSize = true, Font = Theme.Fonts.Heading };
    private readonly Label serverLabel = CreateLabel("Servidor");
    private readonly FieldBox server = new("Servidor");
    private readonly Label databaseLabel = CreateLabel("");
    private readonly FieldBox database = new("");
    private readonly Label authenticationLabel = CreateLabel("Entrar com");
    private readonly RadioButton windowsAccount = new() { AutoSize = true, Checked = true, Text = "Usuário do Windows" };
    private readonly RadioButton databaseAccount = new() { AutoSize = true };
    private readonly Label userLabel = CreateLabel("Usuário");
    private readonly FieldBox user = new("Usuário");
    private readonly Label passwordLabel = CreateLabel("Senha");
    private readonly FieldBox password = new("Senha");
    private readonly CheckBox savePassword = new() { AutoSize = true, Text = "Salvar a senha neste computador" };
    private readonly Label savePasswordHint = CreateHint("Fica protegida pela sua conta do Windows. Evite em computador de cliente.");
    private readonly CheckBox saveConnection = new() { AutoSize = true, Text = "Salvar esta conexão" };
    private readonly Label saveConnectionHint = CreateHint("Guarda servidor, usuário e cor. A senha é uma escolha à parte.");
    private readonly Label nameLabel = CreateLabel("Nome");
    private readonly FieldBox name = new("Nome");
    private readonly Label colorLabel = CreateLabel("Cor");
    private readonly ColorPicker color = new();
    private readonly FlatButton connect = new("Conectar", ButtonKind.Primary);
    private readonly FlatButton remove = new("Remover da lista");
    private readonly FlatButton cancelConnecting = new("Cancelar");
    private readonly Label connectingLabel = CreateHint("Conectando…");

    private readonly FlatButton cancelNotice = new("Cancelar", ButtonKind.Primary);
    private readonly FlatButton connectAnyway = new("Conectar mesmo assim");
    private readonly NoticePanel notice;
    private readonly Label errorTitle = new() { AutoSize = true, Font = Theme.Fonts.Title, ForeColor = Theme.Danger };
    private readonly Label errorAdvice = new() { AutoSize = true };
    private readonly Label originalLabel = CreateHint("Mensagem original");
    private readonly TextBox original = new()
    {
        AccessibleName = "Mensagem original",
        BackColor = Theme.Background,
        BorderStyle = BorderStyle.None,
        Font = Theme.Fonts.Editor,
        ForeColor = Theme.MutedText,
        Multiline = true,
        ReadOnly = true,
        TabStop = false,
    };

    private CancellationTokenSource? connecting;
    private ConnectionSettings? unconfirmed;
    private DatabaseError? error;
    private bool isFilling;
    private bool isArranging;

    public ConnectionView(IDatabaseProvider provider, ConnectionStore store, IPasswordProtector protector)
    {
        this.provider = provider;
        this.store = store;
        this.protector = protector;
        notice = new NoticePanel(cancelNotice, connectAnyway);
        SuspendLayout();
        BackColor = Theme.Background;
        Dock = DockStyle.Fill;
        Font = Theme.Fonts.Interface;
        ForeColor = Theme.Text;

        var product = provider.Product;
        databaseAccount.Text = $"Usuário do {product.Name}";
        server.Hint = product.ServerHint;
        databaseLabel.Text = database.Box.AccessibleName = product.DatabaseField;
        database.Hint = product.DatabaseHint;
        if (!product.AcceptsWindowsAccount)
        {
            databaseAccount.Checked = true;
            authenticationLabel.Visible = windowsAccount.Visible = databaseAccount.Visible = false;
        }

        password.Box.UseSystemPasswordChar = true;
        saveConnection.CheckedChanged += (_, _) => OnSaveConnectionChanged();
        savePassword.CheckedChanged += (_, _) => OnSavePasswordChanged();
        windowsAccount.CheckedChanged += (_, _) => RefreshForm();
        connect.Click += async (_, _) => await ConnectAsync();
        remove.Click += (_, _) => RemoveCurrent();
        cancelConnecting.Click += (_, _) => connecting?.Cancel();
        cancelNotice.Click += (_, _) => DismissNotice();
        connectAnyway.Click += async (_, _) => await OpenAsync(
            error!.Kind == DatabaseErrorKind.Unencrypted ? unconfirmed!.AllowingUnencrypted() : unconfirmed!.TrustingAnyCertificate());
        list.SelectedIndexChanged += (_, _) => FillFromList();
        list.DoubleClick += async (_, _) => await ConnectAsync();
        store.Changed += RefreshList;

        var sideHeader = new Panel { Dock = DockStyle.Top, Size = new Size(side.Width, Dpi.Px(48)) };
        var sideTitle = new Label { AutoSize = true, Font = Theme.Fonts.Bold, Location = new Point(Dpi.Px(13), Dpi.Px(15)), Text = "Conexões salvas" };
        var create = new LinkLabel
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            AutoSize = true,
            Font = Theme.Fonts.Interface,
            LinkColor = Theme.Accent,
            Text = "Nova",
        };
        create.LinkClicked += (_, _) => StartNew();
        sideHeader.Controls.Add(sideTitle);
        sideHeader.Controls.Add(create);
        create.Location = new Point(side.Width - create.PreferredWidth - Dpi.Px(13), Dpi.Px(15));
        side.Controls.Add(list);
        side.Controls.Add(sideHeader);
        side.Controls.Add(new Panel { BackColor = Theme.Border, Dock = DockStyle.Right, Width = 1 });

        // A ordem aqui é a ordem da tecla Tab.
        form.Controls.AddRange([
            heading, serverLabel, server, databaseLabel, database, authenticationLabel, windowsAccount, databaseAccount,
            userLabel, user, passwordLabel, password, savePassword, savePasswordHint, saveConnection, saveConnectionHint,
            nameLabel, name, colorLabel, color, connect, remove, cancelConnecting, connectingLabel, notice, errorTitle, errorAdvice,
            originalLabel, original]);
        Controls.Add(form);
        Controls.Add(side);
        RefreshList();
        ShowStoreError();
        ResumeLayout(true);
    }

    public event Action<OpenedConnection>? Connected;

    /// <summary>Mudou o botão que Enter e Esc acionam.</summary>
    public event Action? DefaultButtonChanged;

    /// <summary>Botão da tecla Enter.</summary>
    public IButtonControl EnterButton => unconfirmed is not null ? cancelNotice : connecting is not null ? cancelConnecting : connect;

    /// <summary>Botão da tecla Esc, ou nulo.</summary>
    public IButtonControl? EscapeButton => unconfirmed is not null ? cancelNotice : connecting is not null ? cancelConnecting : null;

    public void FocusFirstField() => (server.Box.TextLength == 0 ? server.Box : NextField).Focus();

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        LayoutForm();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            store.Changed -= RefreshList;
            connecting?.Cancel();
        }

        base.Dispose(disposing);
    }

    private static Label CreateLabel(string text) => new() { AutoSize = true, Text = text };

    private static Label CreateHint(string text) => new() { AutoSize = true, ForeColor = Theme.MutedText, Text = text };

    private static SecureString ToSecureString(string text)
    {
        var secure = new SecureString();
        foreach (var character in text) secure.AppendChar(character);
        secure.MakeReadOnly();
        return secure;
    }

    /// <summary>Senha salva que ainda vale para o que está no formulário.</summary>
    private string? UsableSavedPassword =>
        list.Current is { ProtectedPassword: { } saved } current && current.Server == server.Box.Text.Trim() && current.User == user.Box.Text.Trim()
            ? saved
            : null;

    /// <summary>Próximo passo depois de escolher uma conexão: a senha, se faltar, ou o botão.</summary>
    private Control NextField => databaseAccount.Checked && UsableSavedPassword is null ? password.Box : connect;

    private void RefreshList()
    {
        isFilling = true;
        list.Render(store.Connections, list.Current?.Id);
        isFilling = false;
        side.Visible = store.Connections.Count > 0;
        RefreshForm();
    }

    private void ShowStoreError()
    {
        if (store.LoadError is { } reason)
        {
            ShowError(new DatabaseError(
                "Não foi possível ler as conexões salvas", "Você ainda pode conectar. O arquivo será guardado como cópia ao salvar outra.", reason));
        }
    }

    private void StartNew()
    {
        list.ClearSelected();
        FillFromList();
        server.Box.Focus();
    }

    private void FillFromList()
    {
        if (isFilling) return;
        isFilling = true;
        var saved = list.Current;
        server.Box.Text = saved?.Server ?? "";
        database.Box.Text = saved?.Database ?? "";
        user.Box.Text = saved?.User ?? "";
        password.Box.Clear();
        (saved is { User: not null } || !provider.Product.AcceptsWindowsAccount ? databaseAccount : windowsAccount).Checked = true;
        saveConnection.Checked = saved is not null;
        savePassword.Checked = saved?.ProtectedPassword is not null;
        name.Box.Text = saved?.Name ?? "";
        color.Selected = saved?.Color ?? NextColor();
        isFilling = false;
        error = null;
        RefreshForm();
        if (saved is not null && !list.Focused) NextField.Focus();
        else if (saved is not null && MouseButtons != MouseButtons.None) BeginInvoke(new Action(() => NextField.Focus()));
    }

    /// <summary>Cor menos usada, para conexões novas não nascerem iguais.</summary>
    private ConnectionColor NextColor() => Enum.GetValues(typeof(ConnectionColor)).Cast<ConnectionColor>()
        .Where(c => c != ConnectionColor.Gray)
        .OrderBy(c => store.Connections.Count(saved => saved.Color == c))
        .First();

    private void OnSaveConnectionChanged()
    {
        if (!isFilling)
        {
            if (saveConnection.Checked && list.Current is null) color.Selected = NextColor();
            if (!saveConnection.Checked) savePassword.Checked = false;
        }

        RefreshForm();
    }

    private void OnSavePasswordChanged()
    {
        // A senha é guardada junto da conexão.
        if (savePassword.Checked) saveConnection.Checked = true;
        RefreshForm();
    }

    private void RemoveCurrent()
    {
        if (list.Current is not { } current) return;
        var answer = MessageBox.Show(
            FindForm(),
            $"Remover “{current.Name}” da lista? O banco não é alterado.",
            "Querion",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return;

        try
        {
            store.Remove(current.Id);
            StartNew();
        }
        catch (Exception reason) when (reason is IOException or UnauthorizedAccessException)
        {
            ShowError(new DatabaseError("Não foi possível alterar a lista", "Confira se o arquivo de conexões não está em uso.", reason.Message));
        }
    }

    private async Task ConnectAsync()
    {
        if (connecting is not null || unconfirmed is not null) return;

        var serverName = server.Box.Text.Trim();
        var userName = databaseAccount.Checked ? user.Box.Text.Trim() : null;
        if (serverName.Length == 0 || userName?.Length == 0)
        {
            ShowError(new DatabaseError(serverName.Length == 0 ? "Informe o servidor" : "Informe o usuário", "", ""));
            (serverName.Length == 0 ? server : user).Box.Focus();
            return;
        }

        SecureString? secret = null;
        if (userName is not null)
        {
            secret = password.Box.TextLength == 0 && UsableSavedPassword is { } saved
                ? protector.Unprotect(saved, serverName, userName)
                : ToSecureString(password.Box.Text);
            if (secret is null)
            {
                ShowError(new DatabaseError(
                    "A senha salva não vale mais aqui", "Digite a senha de novo. Ela só pode ser aberta pela conta do Windows que a salvou, neste computador.", ""));
                password.Box.Focus();
                return;
            }
        }

        var databaseName = database.Box.Text.Trim();
        await OpenAsync(new ConnectionSettings(serverName, databaseName.Length > 0 ? databaseName : null, userName, secret));
    }

    private async Task OpenAsync(ConnectionSettings settings)
    {
        using var cancellation = new CancellationTokenSource();
        connecting = cancellation;
        unconfirmed = null;
        error = null;
        RefreshForm();
        cancelConnecting.Focus();

        DatabaseSession? session = null;
        DatabaseError? failure = null;
        try
        {
            session = await DatabaseSession.ConnectAsync(provider, settings, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            // O usuário desistiu. Não há o que explicar.
        }
        catch (Exception reason)
        {
            failure = provider.Describe(reason, settings.Database);
        }

        connecting = null;
        if (IsDisposed)
        {
            session?.Dispose();
            return;
        }

        if (session is null)
        {
            if (failure?.Kind is DatabaseErrorKind.UntrustedCertificate or DatabaseErrorKind.Unencrypted) unconfirmed = settings;
            error = failure;
            RefreshForm();
            if (unconfirmed is not null) cancelNotice.Focus();
            else NextField.Focus();
            return;
        }

        var warning = SaveIfAsked(settings);
        var savedName = saveConnection.Checked ? name.Box.Text.Trim() : "";
        password.Box.Clear();
        Connected?.Invoke(new OpenedConnection(
            session,
            savedName.Length > 0 ? savedName : settings.Server,
            saveConnection.Checked ? color.Selected : ConnectionColor.Gray,
            warning));
    }

    private string? SaveIfAsked(ConnectionSettings settings)
    {
        if (!saveConnection.Checked) return null;

        string? secret = null;
        if (savePassword.Checked && settings is { User: { } userName, Password: { } value }) secret = protector.Protect(value, settings.Server, userName);

        var chosenName = name.Box.Text.Trim();
        try
        {
            store.Save(new SavedConnection(
                list.Current?.Id ?? ConnectionStore.CreateId(),
                chosenName.Length > 0 ? chosenName : settings.Server,
                settings.Server,
                settings.Database,
                settings.User,
                color.Selected,
                secret));
            return null;
        }
        catch (Exception reason) when (reason is IOException or UnauthorizedAccessException)
        {
            return "Conectou, mas não foi possível salvar a conexão: " + reason.Message;
        }
    }

    private void DismissNotice()
    {
        unconfirmed = null;
        error = null;
        RefreshForm();
        NextField.Focus();
    }

    private void ShowError(DatabaseError value)
    {
        error = value;
        RefreshForm();
    }

    /// <summary>Mostra os campos que fazem sentido agora e refaz as posições.</summary>
    private void RefreshForm()
    {
        if (isFilling) return;
        var isFree = connecting is null && unconfirmed is null;
        var usesDatabaseAccount = databaseAccount.Checked;
        var hasNotice = unconfirmed is not null;

        form.SuspendLayout();
        heading.Text = list.Current?.Name ?? "Conectar a um servidor";
        list.Enabled = isFree;
        server.Enabled = database.Enabled = windowsAccount.Enabled = databaseAccount.Enabled = isFree;
        user.Enabled = password.Enabled = isFree && usesDatabaseAccount;
        savePassword.Enabled = saveConnection.Enabled = name.Enabled = color.Enabled = remove.Enabled = isFree;
        password.Hint = usesDatabaseAccount && UsableSavedPassword is not null ? "Senha salva" : "";

        userLabel.Visible = user.Visible = passwordLabel.Visible = password.Visible = !hasNotice;
        savePassword.Visible = savePasswordHint.Visible = !hasNotice && usesDatabaseAccount;
        saveConnection.Visible = !hasNotice;
        saveConnectionHint.Visible = !hasNotice && !saveConnection.Checked;
        nameLabel.Visible = name.Visible = colorLabel.Visible = color.Visible = !hasNotice && saveConnection.Checked;
        connect.Visible = isFree;
        remove.Visible = isFree && list.Current is not null;
        cancelConnecting.Visible = connectingLabel.Visible = connecting is not null;

        notice.Visible = hasNotice;
        errorTitle.Visible = errorAdvice.Visible = error is not null && !hasNotice;
        errorTitle.Text = error?.Title ?? "";
        errorAdvice.Text = error?.Advice ?? "";
        original.Text = error?.Original ?? "";
        original.Visible = originalLabel.Visible = original.TextLength > 0;
        form.ResumeLayout(false);
        LayoutForm();
        DefaultButtonChanged?.Invoke();
    }

    private void LayoutForm()
    {
        if (form.Width == 0 || isFilling || isArranging) return;
        isArranging = true;

        // Mover os campos pode fazer a barra de rolagem aparecer ou sumir, e aí a largura já é outra.
        for (var i = 0; i < 3; i++)
        {
            var available = form.ClientSize.Width;
            ArrangeForm();
            if (form.ClientSize.Width == available) break;
        }

        isArranging = false;
    }

    private void ArrangeForm()
    {
        var width = Dpi.Px(480);
        var gap = Dpi.Px(14);
        var half = (width - gap) / 2;
        var left = side.Visible ? Dpi.Px(48) : Math.Max(Dpi.Px(24), (form.ClientSize.Width - width) / 2);
        var second = left + half + gap;

        // Rótulos têm uma folga interna; sem este recuo, parecem fora do alinhamento.
        var label = left - Dpi.Px(3);
        var y = form.AutoScrollPosition.Y + Dpi.Px(side.Visible ? 36 : 48);

        heading.Location = new Point(label - Dpi.Px(2), y);
        y += Dpi.Px(45);
        serverLabel.Location = new Point(label, y);
        databaseLabel.Location = new Point(second - Dpi.Px(3), y);
        y += Dpi.Px(22);
        server.SetBounds(left, y, half, Dpi.Px(30));
        database.SetBounds(second, y, half, Dpi.Px(30));
        y += Dpi.Px(46);
        if (provider.Product.AcceptsWindowsAccount)
        {
            authenticationLabel.Location = new Point(label, y);
            y += Dpi.Px(23);
            windowsAccount.Location = new Point(left, y);
            databaseAccount.Location = new Point(windowsAccount.Right + Dpi.Px(16), y);
            y += Dpi.Px(35);
        }

        if (user.Visible)
        {
            userLabel.Location = new Point(label, y);
            passwordLabel.Location = new Point(second - Dpi.Px(3), y);
            y += Dpi.Px(22);
            user.SetBounds(left, y, half, Dpi.Px(30));
            password.SetBounds(second, y, half, Dpi.Px(30));
            y += Dpi.Px(44);
        }

        PlaceOption(savePassword, savePasswordHint);
        PlaceOption(saveConnection, saveConnectionHint);
        if (name.Visible)
        {
            var indent = Dpi.Px(24);
            nameLabel.Location = new Point(label + indent, y + Dpi.Px(4));
            y += Dpi.Px(26);
            name.SetBounds(left + indent, y, width - indent, Dpi.Px(30));
            y += Dpi.Px(38);
            color.Location = new Point(left + indent + colorLabel.Width, y);
            colorLabel.Location = new Point(label + indent, y + ((color.Height - colorLabel.Height) / 2));
            y += color.Height + Dpi.Px(4);
        }

        if (connect.Visible || cancelConnecting.Visible)
        {
            y += Dpi.Px(8);
            connect.Location = cancelConnecting.Location = new Point(left, y);
            remove.Location = new Point(connect.Right + Dpi.Px(10), y);
            connectingLabel.Location = new Point(cancelConnecting.Right + Dpi.Px(10), y + Dpi.Px(7));
            y += Dpi.Px(50);
        }

        if (notice.Visible)
        {
            notice.Width = width;
            notice.Location = new Point(left, y);
            notice.Render(error!.Title, error.Advice);
            y = notice.Bottom + Dpi.Px(16);
        }

        if (errorTitle.Visible)
        {
            errorTitle.MaximumSize = errorAdvice.MaximumSize = new Size(width, 0);
            errorTitle.Location = new Point(label, y);
            errorAdvice.Location = new Point(label, errorTitle.Bottom + Dpi.Px(6));
            y = errorAdvice.Bottom + Dpi.Px(16);
        }

        if (original.Visible)
        {
            originalLabel.Location = new Point(label, y);
            y += Dpi.Px(22);
            var height = TextRenderer.MeasureText(original.Text, original.Font, new Size(width, 0), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height;
            original.SetBounds(left, y, width, height + Dpi.Px(8));
        }

        void PlaceOption(CheckBox option, Label hint)
        {
            if (!option.Visible) return;
            option.Location = new Point(left, y);
            y += Dpi.Px(21);
            if (hint.Visible)
            {
                hint.Location = new Point(left + Dpi.Px(16), y);
                y += Dpi.Px(20);
            }

            y += Dpi.Px(10);
        }
    }
}
