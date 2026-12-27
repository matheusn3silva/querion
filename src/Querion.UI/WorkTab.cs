using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Querion.Core;
using Querion.Core.Profiles;

namespace Querion.UI;

/// <summary>Conteúdo de uma aba: começa na conexão e, ao conectar, vira consulta.</summary>
internal sealed class WorkTab : Panel, ITabInfo
{
    private string baseTitle = "Nova conexão";
    private OpenedConnection? opened;
    private Footer? connectionFooter;

    public WorkTab()
    {
        BackColor = Theme.Background;
        Dock = DockStyle.Fill;
        Visible = false;
    }

    /// <summary>Mudou o título, a cor ou o conteúdo.</summary>
    public event Action<WorkTab>? Changed;

    /// <summary>Distingue abas com a mesma conexão: 1 não aparece, 2 vira "(2)".</summary>
    public int Number { get; set; } = 1;

    public string BaseTitle => baseTitle;

    public string Title => Number > 1 ? $"{baseTitle} ({Number})" : baseTitle;

    public Color TabColor => Theme.Of(opened?.Color ?? ConnectionColor.Gray);

    public bool IsPending => Query?.IsPending == true;

    public ConnectionView? Connection { get; private set; }

    public QueryView? Query { get; private set; }

    public void ShowConnection(IDatabaseProvider provider, ConnectionStore store, IPasswordProtector protector)
    {
        Connection = new ConnectionView(provider, store, protector);
        Connection.Connected += ShowQuery;
        Connection.DefaultButtonChanged += () => Changed?.Invoke(this);
        connectionFooter = new Footer { BackColor = Theme.MutedText, Text = "Sem conexão" };
        Controls.Add(Connection);
        Controls.Add(connectionFooter);
    }

    public void ShowQuery(OpenedConnection connection)
    {
        opened = connection;
        baseTitle = $"{connection.Name} · {connection.Session.Settings.User ?? "Windows"}";
        Query = new QueryView(connection);
        Query.PendingChanged += () => Changed?.Invoke(this);

        SuspendLayout();
        Controls.Add(Query);
        Query.BringToFront();
        Connection?.Dispose();
        connectionFooter?.Dispose();
        Connection = null;
        connectionFooter = null;
        ResumeLayout(true);
        Changed?.Invoke(this);
        Query.FocusEditor();
    }

    /// <summary>A mesma conexão para outra aba, que só conecta quando executar algo.</summary>
    public OpenedConnection? CloneConnection() =>
        opened is null || Query is null ? null : new OpenedConnection(Query.Session.Clone(), opened.Name, opened.Color, null);

    /// <returns>Falso se a aba deve continuar aberta.</returns>
    public Task<bool> PrepareToCloseAsync() => Query?.PrepareToCloseAsync(Title) ?? Task.FromResult(true);

    public void FocusContent()
    {
        if (Query is not null) Query.FocusEditor();
        else Connection?.FocusFirstField();
    }
}
