using System.Drawing;
using System.Windows.Forms;

namespace Querion.UI;

internal sealed class MainForm : Form
{
    public MainForm(string productName)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9F);
        BackColor = ColorTranslator.FromHtml("#F7F8FA");
        ForeColor = ColorTranslator.FromHtml("#2B2F36");
        ClientSize = new Size(960, 600);
        MinimumSize = new Size(640, 400);
        StartPosition = FormStartPosition.CenterScreen;
        Text = productName;
        ResumeLayout(false);
    }
}
