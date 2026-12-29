using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core;
using Querion.Core.Profiles;
using Querion.UI;

namespace Querion.Tests.Screens;

/// <summary>Abre a janela de verdade e usa os controles como o usuário usaria.</summary>
internal sealed class ScreenTest(MainForm form, ConnectionStore store, string product, string folder)
{
    public static void Run(IDatabaseProvider provider, Func<ScreenTest, Task> test, float zoom = 1)
    {
        Exception? failure = null;
        var finished = false;
        var folder = Path.Combine(Path.GetTempPath(), "querion-teste-" + Guid.NewGuid().ToString("N"));
        var thread = new Thread(() =>
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException, threadScope: true);
            Application.EnableVisualStyles();
            Dpi.Factor = zoom;

            // As conexões salvas do teste ficam longe das de quem roda os testes.
            var store = new ConnectionStore(Path.Combine(folder, "conexoes.json"));
            using var form = new MainForm(
                provider, store, new DpapiPasswordProtector(), new Preferences(Path.Combine(folder, "preferencias.json")));
            form.Shown += async (_, _) =>
            {
                try
                {
                    await test(new ScreenTest(form, store, provider.Product.Name, folder));
                    finished = true;
                }
                catch (Exception error)
                {
                    // Fechar a janela perguntaria sobre a alteração pendente, e o motivo da falha não apareceria.
                    failure = error;
                    Application.ExitThread();
                    return;
                }

                form.Close();
            };
            try
            {
                Application.Run(form);
            }
            catch (Exception error)
            {
                // No programa de verdade, isto derrubaria a janela.
                failure = error;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(60)), "A janela não fechou.");
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        Assert.IsTrue(finished, "A janela fechou antes de o teste terminar.");
    }

    public ConnectionStore Store { get; } = store;

    /// <summary>Pasta do teste, no lugar da pasta do usuário.</summary>
    public string UserFolder { get; } = folder;

    /// <summary>Aba que está na frente. As buscas valem só para ela.</summary>
    public WorkTab Tab => All<WorkTab>(form).Single(tab => tab.Visible);

    public string TabTitles => All<TabStrip>(form).Single().AccessibleDescription;

    public bool HasQuery => Tab.Query is not null;

    public CodeEditor Editor => Find<CodeEditor>("Comando SQL");

    public ResultGrid Grid => Find<ResultGrid>("Resultado");

    public MessageView Messages => All<MessageView>(Tab).Single();

    public Footer Footer => All<Footer>(Tab).Single();

    public NoticePanel Notice => All<NoticePanel>(Tab).Single();

    public ConfirmationBand Band => All<ConfirmationBand>(Tab).Single();

    /// <summary>Janela de aviso aberta, ou nulo.</summary>
    public static WarningDialog? Dialog => Application.OpenForms.OfType<WarningDialog>().SingleOrDefault();

    public Button Button(string text) => All<Button>(Tab).Single(b => (b.AccessibleName ?? b.Text) == text);

    /// <summary>O botão está à vista.</summary>
    public bool HasButton(string text) => All<Button>(Tab).Any(b => b.Visible && (b.AccessibleName ?? b.Text) == text);

    public T Find<T>(string name)
        where T : Control => All<T>(Tab).Single(c => (c.AccessibleName ?? c.Text) == name);

    /// <summary>Procura na janela toda, e não só na aba.</summary>
    public T FindInWindow<T>(string name)
        where T : Control => FindIn<T>(form, name);

    public static T FindIn<T>(Control root, string name)
        where T : Control => All<T>(root).Single(c => (c.AccessibleName ?? c.Text) == name);

    public bool IsShown<T>()
        where T : Control => All<T>(form).Any(c => c.Visible);

    /// <summary>Item da árvore, pelos nomes desde a raiz, separados por barra.</summary>
    public TreeNode? Node(string path)
    {
        TreeNode? node = null;
        var nodes = All<TreeView>(form).Single(tree => tree.Visible).Nodes;
        foreach (var name in path.Split('/'))
        {
            node = nodes.Cast<TreeNode>().FirstOrDefault(n => n.Text.Split(["  "], StringSplitOptions.None)[0] == name);
            if (node is null) return null;
            nodes = node.Nodes;
        }

        return node;
    }

    /// <summary>Janela pequena que pede algo ao usuário, ou nulo.</summary>
    public static T? Window<T>()
        where T : Form => Application.OpenForms.OfType<T>().SingleOrDefault();

    /// <summary>Há um controle deste tipo à vista.</summary>
    public bool Has<T>()
        where T : Control => All<T>(Tab).Any(c => c.Visible);

    public Control? Focused
    {
        get
        {
            Control? control = form;
            while (control is ContainerControl { ActiveControl: { } inner }) control = inner;
            return control;
        }
    }

    /// <summary>Aperta teclas como o Windows entregaria à janela, sem depender de ela estar na frente.</summary>
    public void Press(Keys keys) => Press(Focused ?? form, keys);

    public static void Press(Control control, Keys keys)
    {
        var message = Message.Create(control.Handle, 0x0100, new IntPtr((int)(keys & Keys.KeyCode)), IntPtr.Zero);
        var processCommand = typeof(Control).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic)!;
        processCommand.Invoke(control, [message, keys]);
    }

    public void Type(string text)
    {
        foreach (var character in text) SendMessage(Editor.Handle, 0x0102, new IntPtr(character), IntPtr.Zero);
    }

    public void PressInEditor(Keys key) => SendMessage(Editor.Handle, 0x0100, new IntPtr((int)key), IntPtr.Zero);

    /// <summary>Faz algo que abre um aviso. Sem isto, o teste ficaria parado até o aviso fechar.</summary>
    public void Post(Action action) => form.BeginInvoke(action);

    public void CloseWindow() => form.Close();

    public void SetClientSize(int width, int height) => form.ClientSize = new Size(Dpi.Px(width), Dpi.Px(height));

    public async Task ConnectAsync(string server, string? user = null, string password = "senha-de-teste")
    {
        Find<TextBox>("Servidor").Text = server;
        if (user is not null)
        {
            // Quando o banco só tem um tipo de login, a escolha não aparece.
            if (All<RadioButton>(Tab).SingleOrDefault(r => r.Text == $"Usuário do {product}") is { } choice) choice.Checked = true;
            Find<TextBox>("Usuário").Text = user;
            Find<TextBox>("Senha").Text = password;
        }

        await ConnectAsync();
    }

    /// <summary>Conecta com o que já está no formulário.</summary>
    public async Task ConnectAsync()
    {
        Button("Conectar").PerformClick();
        await WaitAsync(() => HasQuery || Notice.Visible || Button("Conectar").Visible);
        if (!HasQuery && Notice.Visible)
        {
            Button("Conectar mesmo assim").PerformClick();
            await WaitAsync(() => HasQuery || Button("Conectar").Visible);
        }

        Assert.IsTrue(HasQuery, "Não conectou.");
    }

    /// <summary>Executa algo que abre um aviso e clica no botão escolhido.</summary>
    public async Task ExecuteAndAnswerAsync(string sql, string answer, string? capture = null)
    {
        Editor.Text = sql;
        Button("Executar").PerformClick();
        await AnswerAsync(answer, capture);
        await WaitAsync(() => Button("Executar").Enabled);
    }

    public async Task AnswerAsync(string answer, string? capture = null)
    {
        await WaitAsync(() => Dialog is { Visible: true });
        var dialog = Dialog!;
        if (capture is not null) await CaptureAsync(capture, dialog);
        All<Button>(dialog).Single(b => b.Text == answer).PerformClick();
        await WaitAsync(() => Dialog is null);
    }

    public async Task ExecuteAsync(string sql)
    {
        Editor.Text = sql;
        Button("Executar").PerformClick();
        await WaitAsync(() => Button("Executar").Enabled);
    }

    /// <param name="seconds">Prazo, ou zero para o padrão. As máquinas do GitHub às vezes são lentas.</param>
    public static async Task WaitAsync(Func<bool> condition, int seconds = 0)
    {
        if (seconds == 0) seconds = Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" ? 45 : 15;
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.IsLessThan(seconds, clock.Elapsed.TotalSeconds, "A tela não chegou ao estado esperado.");
            await Task.Delay(20);
        }
    }

    /// <summary>Guarda uma imagem da janela na pasta de QUERION_CAPTURAS, se ela estiver definida.</summary>
    public async Task CaptureAsync(string name, Form? window = null)
    {
        window ??= form;
        var folder = Environment.GetEnvironmentVariable("QUERION_CAPTURAS");
        if (string.IsNullOrEmpty(folder)) return;

        await Task.Delay(200);
        Directory.CreateDirectory(folder);
        using var image = new Bitmap(window.Width, window.Height);
        window.DrawToBitmap(image, new Rectangle(Point.Empty, window.Size));
        image.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
    }

    /// <summary>Guarda uma imagem de um menu aberto.</summary>
    public async Task CaptureMenuAsync(string name, ContextMenuStrip menu)
    {
        var folder = Environment.GetEnvironmentVariable("QUERION_CAPTURAS");
        if (string.IsNullOrEmpty(folder)) return;

        await Task.Delay(200);
        Directory.CreateDirectory(folder);
        using var image = new Bitmap(menu.Width, menu.Height);
        menu.DrawToBitmap(image, new Rectangle(Point.Empty, menu.Size));
        image.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr key, IntPtr details);

    private static IEnumerable<T> All<T>(Control root)
        where T : Control =>
        root.Controls.Cast<Control>().SelectMany(c => All<T>(c).Concat(c is T match ? [match] : []));
}
