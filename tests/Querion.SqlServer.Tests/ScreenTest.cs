using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core;
using Querion.UI;

namespace Querion.SqlServer.Tests;

/// <summary>Abre a janela de verdade e usa os controles como o usuário usaria.</summary>
internal sealed class ScreenTest(MainForm form)
{
    public static void Run(IDatabaseProvider provider, Func<ScreenTest, Task> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException, threadScope: true);
            Application.EnableVisualStyles();
            using var form = new MainForm("Querion para SQL Server", provider);
            form.Shown += async (_, _) =>
            {
                try
                {
                    await test(new ScreenTest(form));
                }
                catch (Exception error)
                {
                    failure = error;
                }

                form.Close();
            };
            Application.Run(form);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(90)), "A janela não fechou.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    public Button Button(string text) => All<Button>(form).Single(b => b.Text == text);

    public T Find<T>(string name)
        where T : Control => All<T>(form).Single(c => c.AccessibleName == name);

    public ToolStripItem Item(string text) =>
        All<ToolStrip>(form).SelectMany(s => s.Items.Cast<ToolStripItem>()).Single(i => i.Text == text || i.AccessibleName == text);

    public string StatusText() => string.Join(" | ", All<StatusStrip>(form).Single().Items.Cast<ToolStripItem>().Select(i => i.Text));

    public bool HasQuery => All<SqlEditor>(form).Any();

    public Control? Focused
    {
        get
        {
            Control? control = form;
            while (control is ContainerControl { ActiveControl: { } inner }) control = inner;
            return control;
        }
    }

    public async Task ConnectAsync(string server)
    {
        Find<TextBox>("Servidor").Text = server;
        Button("Conectar").PerformClick();
        await WaitAsync(() => HasQuery || Button("Conectar mesmo assim").Visible || Find<TextBox>("Mensagem original").Visible);
        if (!HasQuery && Button("Conectar mesmo assim").Visible)
        {
            Button("Conectar mesmo assim").PerformClick();
            await WaitAsync(() => HasQuery || Find<TextBox>("Mensagem original").Visible);
        }

        Assert.IsTrue(HasQuery, "Não conectou: " + Find<TextBox>("Mensagem original").Text);
    }

    public async Task ExecuteAsync(string sql)
    {
        Find<SqlEditor>("Comando SQL").Text = sql;
        Item("▶ Executar").PerformClick();
        await WaitAsync(() => Item("▶ Executar").Enabled);
    }

    public static async Task WaitAsync(Func<bool> condition, int seconds = 45)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.IsLessThan(seconds, clock.Elapsed.TotalSeconds, "A tela não chegou ao estado esperado.");
            await Task.Delay(20);
        }
    }

    /// <summary>Guarda uma imagem da janela na pasta de QUERION_CAPTURAS, se ela estiver definida.</summary>
    public async Task CaptureAsync(string name)
    {
        var folder = Environment.GetEnvironmentVariable("QUERION_CAPTURAS");
        if (string.IsNullOrEmpty(folder)) return;

        await Task.Delay(200);
        Directory.CreateDirectory(folder);
        using var image = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
        image.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
    }

    private static IEnumerable<T> All<T>(Control root)
        where T : Control =>
        root.Controls.Cast<Control>().SelectMany(c => All<T>(c).Concat(c is T match ? [match] : []));
}
