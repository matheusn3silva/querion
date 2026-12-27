using System.Drawing;
using System.Windows.Forms;
using Querion.Core;
using Querion.Core.Execution;

namespace Querion.UI;

internal sealed class MainForm : Form
{
    private readonly ConnectionView connectionView;
    private QueryView? queryView;

    public MainForm(string productName, IDatabaseProvider provider)
    {
        connectionView = new ConnectionView(provider) { Dock = DockStyle.Fill };
        connectionView.Connected += ShowQuery;

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = Theme.CreateInterfaceFont();
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        ClientSize = new Size(960, 600);
        MinimumSize = new Size(640, 400);
        StartPosition = FormStartPosition.CenterScreen;
        Text = productName;
        Controls.Add(connectionView);
        ResumeLayout(true);
    }

    private void ShowQuery(DatabaseSession session)
    {
        queryView = new QueryView(session) { Dock = DockStyle.Fill };
        queryView.DisconnectRequested += ShowConnection;
        AcceptButton = null;
        Controls.Add(queryView);
        connectionView.Hide();
        queryView.FocusEditor();
    }

    private void ShowConnection()
    {
        connectionView.Show();
        connectionView.Reset();
        queryView?.Dispose();
        queryView = null;
    }
}
