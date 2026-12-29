using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Querion.Core;
using Querion.Core.Catalog;

namespace Querion.UI;

/// <summary>Árvore de bancos, tabelas, colunas e código. Cada pasta só é lida quando o usuário a abre.</summary>
internal sealed class ExplorerView : Panel
{
    /// <summary>Mais do que isso deixa a árvore lenta e ninguém acha nada rolando. O filtro procura em todos.</summary>
    private const int MaximumShown = 2000;

    private readonly CatalogSession catalog;
    private readonly string startDatabase;
    private readonly CatalogTree tree = new() { AccessibleName = "Tabelas", Dock = DockStyle.Fill };
    private readonly FieldBox filter = new("Filtrar tabelas") { Hint = "Filtrar por nome" };
    private readonly Timer filterDelay = new() { Interval = 200 };
    private readonly ContextMenuStrip menu = new() { Font = Theme.Fonts.Interface };

    /// <summary>O segundo clique em uma tabela mostra as linhas, em vez de abrir e fechar o item.</summary>
    private bool isOpening;

    public ExplorerView(CatalogSession catalog, IReadOnlyList<string> databases, string database)
    {
        this.catalog = catalog;
        startDatabase = database;
        BackColor = Theme.Surface;
        Dock = DockStyle.Fill;
        Font = Theme.Fonts.Interface;

        var top = new Panel { Dock = DockStyle.Top, Height = Dpi.Px(46), Padding = new Padding(Dpi.Px(8)) };
        filter.Dock = DockStyle.Fill;
        top.Controls.Add(filter);
        Controls.Add(tree);
        Controls.Add(top);

        filter.Box.TextChanged += (_, _) =>
        {
            filterDelay.Stop();
            filterDelay.Start();
        };
        filterDelay.Tick += (_, _) =>
        {
            filterDelay.Stop();
            ApplyFilter();
        };
        tree.BeforeExpand += OnBeforeExpand;
        tree.BeforeCollapse += (_, e) => e.Cancel = isOpening;
        tree.MouseDown += OnTreeMouseDown;
        tree.MouseUp += (_, _) => isOpening = false;
        tree.NodeMouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && e.Node is CatalogNode node) Open(node.Item);
        };
        tree.ContextMenuStrip = menu;
        menu.Opening += (_, e) => e.Cancel = !FillMenu();
        Render(databases);
    }

    /// <summary>Mostrar as primeiras linhas de uma tabela.</summary>
    public event Action<CatalogItem>? RowsRequested;

    /// <summary>Abrir em uma aba o código de um item, ou um modelo para criar outro. Nada é executado.</summary>
    public event Action<CatalogItem, string>? CodeRequested;

    /// <summary>Escrever um nome no editor.</summary>
    public event Action<string>? NameRequested;

    public event Action<DatabaseError>? Failed;

    public void FocusTree() => tree.Focus();

    /// <summary>Lê de novo o que está aberto, depois de um script que mudou a estrutura.</summary>
    public void Reload(IReadOnlyList<string> databases)
    {
        if (!databases.SequenceEqual(tree.Nodes.OfType<CatalogNode>().Select(node => node.Item.Name)))
        {
            Render(databases);
            return;
        }

        foreach (var folder in tree.Nodes.OfType<CatalogNode>().SelectMany(database => database.Nodes.OfType<CatalogNode>()).ToList())
        {
            if (folder.Items is null) continue;
            folder.Items = null;
            if (folder.IsExpanded) Load(folder);
            else folder.ShowMessage("Carregando…");
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (FindForm()?.ActiveControl == tree)
        {
            switch (keyData)
            {
                case Keys.F5:
                    Refresh(tree.SelectedNode as CatalogNode);
                    return true;
                case Keys.Enter when tree.SelectedNode is CatalogNode node:
                    if (!Open(node.Item)) node.Toggle();
                    return true;
                case Keys.Control | Keys.C when tree.SelectedNode is CatalogNode node:
                    Copy(node.Item);
                    return true;
            }
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            filterDelay.Dispose();
            menu.Dispose();
        }

        base.Dispose(disposing);
    }

    private void Render(IReadOnlyList<string> databases)
    {
        tree.BeginUpdate();
        tree.Nodes.Clear();
        foreach (var name in databases) tree.Nodes.Add(new CatalogNode(new CatalogItem(CatalogKind.Database, name, "", name)));
        tree.EndUpdate();

        // O que quase todo mundo procura: as tabelas do banco em uso.
        var current = tree.Nodes.OfType<CatalogNode>().FirstOrDefault(node => node.Item.Name == startDatabase);
        if (current is null) return;
        Load(current);
        current.Expand();
        current.Nodes[0].Expand();
        tree.SelectedNode = current;
        current.EnsureVisible();
    }

    private void OnBeforeExpand(object sender, TreeViewCancelEventArgs e)
    {
        e.Cancel = isOpening;
        if (!e.Cancel && e.Node is CatalogNode { IsLoaded: false } node) Load(node);
    }

    private void OnTreeMouseDown(object sender, MouseEventArgs e)
    {
        var hit = tree.HitTest(e.Location);
        if (e.Button == MouseButtons.Right && hit.Node is not null) tree.SelectedNode = hit.Node;
        isOpening = e.Button == MouseButtons.Left && e.Clicks == 2 && hit.Location == TreeViewHitTestLocations.Label
            && hit.Node is CatalogNode { Item.HasRows: true };
    }

    private async void Load(CatalogNode node)
    {
        if (node.IsLoading) return;
        if (catalog.Catalog.ListFolders(node.Item) is { } folders)
        {
            node.Fill(folders);

            // Quem abre uma tabela quer ver as colunas.
            if (node.Item.HasRows) node.Nodes[0].Expand();
            return;
        }

        node.IsLoading = true;
        node.ShowMessage("Carregando…");
        try
        {
            var items = await catalog.ListAsync(node.Item);
            if (IsDisposed) return;
            node.Items = items;
            Show(node);
        }
        catch (Exception reason)
        {
            if (IsDisposed) return;
            var error = catalog.Describe(reason, node.Item.Database);
            node.ShowMessage(error.Title, $"{error.Advice}\n\n{error.Original}".Trim());
        }

        node.IsLoading = false;
    }

    /// <summary>Mostra os itens já lidos de uma pasta, com o filtro atual.</summary>
    private void Show(CatalogNode node)
    {
        var text = node.Item.Table is null ? filter.Box.Text.Trim() : "";
        var matches = text.Length == 0
            ? node.Items!
            : node.Items!.Where(item => item.Title.IndexOf(text, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
        tree.BeginUpdate();
        if (matches.Count == 0) node.ShowMessage(text.Length == 0 ? "(vazio)" : "(nada com esse nome)");
        else node.Fill(matches.Count > MaximumShown ? matches.Take(MaximumShown).ToList() : matches);
        if (matches.Count > MaximumShown)
        {
            node.AddMessage(string.Format(CultureInfo.CurrentCulture, "Há mais {0:N0}. Use o filtro.", matches.Count - MaximumShown));
        }

        tree.EndUpdate();
    }

    private void ApplyFilter()
    {
        foreach (var database in tree.Nodes.OfType<CatalogNode>())
        {
            foreach (var folder in database.Nodes.OfType<CatalogNode>())
            {
                if (folder.Items is not null) Show(folder);
            }
        }
    }

    /// <summary>Lê de novo a pasta escolhida ou, se for um banco, a lista de bancos.</summary>
    private async void Refresh(CatalogNode? node)
    {
        while (node is { Item.CanExpand: false } or { Item.HasRows: true }) node = node.Parent as CatalogNode;
        if (node is not null && node.Item.Kind != CatalogKind.Database)
        {
            node.Items = null;
            node.Expand();
            Load(node);
            return;
        }

        try
        {
            var databases = await catalog.ListDatabasesAsync(startDatabase);
            if (!IsDisposed) Render(databases);
        }
        catch (Exception reason)
        {
            if (!IsDisposed) Failed?.Invoke(catalog.Describe(reason, startDatabase));
        }
    }

    /// <returns>Falso se o item não tem nada para abrir.</returns>
    private bool Open(CatalogItem item)
    {
        if (item.HasRows) RowsRequested?.Invoke(item);
        else if (item.HasCode) OpenCode(item);
        else return false;
        return true;
    }

    private async void OpenCode(CatalogItem item)
    {
        try
        {
            var code = await catalog.ReadCodeAsync(item);
            if (IsDisposed) return;
            if (code is not null) CodeRequested?.Invoke(item, code);
            else Failed?.Invoke(new DatabaseError($"O servidor não mostra o código de {item.Title}", "Ele pode estar criptografado, ou o seu usuário pode não ter permissão.", ""));
        }
        catch (Exception reason)
        {
            if (!IsDisposed) Failed?.Invoke(catalog.Describe(reason, item.Database));
        }
    }

    private void Copy(CatalogItem item)
    {
        try
        {
            Clipboard.SetText(catalog.Catalog.WriteName(item));
        }
        catch (ExternalException)
        {
            // Outro programa está usando a área de transferência.
        }
    }

    private bool FillMenu()
    {
        menu.Items.Clear();
        if (tree.SelectedNode is not CatalogNode node) return false;

        var item = node.Item;
        if (item.HasRows) Add(string.Format(CultureInfo.CurrentCulture, "Ver as primeiras {0:N0} linhas", DatabaseCatalog.FirstRows), "Enter", () => RowsRequested?.Invoke(item));
        if (item.HasCode) Add("Abrir o código", item.HasRows ? "" : "Enter", () => OpenCode(item));
        foreach (var template in catalog.Catalog.ListTemplates(item)) Add(template.Title, "", () => CodeRequested?.Invoke(item, template.Text));
        var hasName = item.Kind == CatalogKind.Database || !item.CanExpand || item.HasRows;
        if (hasName)
        {
            Add("Escrever o nome no editor", "", () => NameRequested?.Invoke(catalog.Catalog.WriteName(item)));
            Add("Copiar o nome", "Ctrl+C", () => Copy(item));
        }

        if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
        Add("Atualizar", "F5", () => Refresh(node));
        return true;

        void Add(string text, string shortcut, Action action)
        {
            var entry = new ToolStripMenuItem(text) { ShortcutKeyDisplayString = shortcut };
            entry.Click += (_, _) => action();
            menu.Items.Add(entry);
        }
    }

    private sealed class CatalogNode : TreeNode
    {
        public CatalogNode(CatalogItem item)
            : base(item.Detail.Length > 0 ? $"{item.Title}  {item.Detail}" : item.Title)
        {
            Item = item;
            if (item.CanExpand) Nodes.Add(new TreeNode("Carregando…"));
        }

        public CatalogItem Item { get; }

        /// <summary>Tudo que o servidor listou nesta pasta, ou nulo se ainda não listou.</summary>
        public IReadOnlyList<CatalogItem>? Items { get; set; }

        public bool IsLoading { get; set; }

        /// <summary>Tem os itens de verdade, e não um aviso no lugar deles.</summary>
        public bool IsLoaded => Items is not null || (Nodes.Count > 0 && Nodes[0] is CatalogNode);

        public void Fill(IReadOnlyList<CatalogItem> items)
        {
            Nodes.Clear();
            Nodes.AddRange(items.Select(item => (TreeNode)new CatalogNode(item)).ToArray());
        }

        public void ShowMessage(string text, string details = "")
        {
            // Trocar o texto, em vez do item, mantém a pasta aberta.
            while (Nodes.Count > 1) Nodes.RemoveAt(Nodes.Count - 1);
            if (Nodes.Count == 0 || Nodes[0] is CatalogNode)
            {
                Nodes.Add(new TreeNode(text) { ToolTipText = details });
                if (Nodes.Count > 1) Nodes.RemoveAt(0);
                return;
            }

            Nodes[0].Text = text;
            Nodes[0].ToolTipText = details;
        }

        public void AddMessage(string text) => Nodes.Add(new TreeNode(text));
    }

    /// <summary>Árvore com a aparência do Explorador de Arquivos, e o complemento de cada item em cinza.</summary>
    private sealed class CatalogTree : TreeView
    {
        private const int SetExtendedStyle = 0x112C;
        private const int DoubleBuffer = 0x0004;

        public CatalogTree()
        {
            BackColor = Theme.Surface;
            BorderStyle = BorderStyle.None;
            DrawMode = TreeViewDrawMode.OwnerDrawText;
            Font = Theme.Fonts.Interface;
            ForeColor = Theme.Text;
            HideSelection = false;
            Indent = Dpi.Px(16);
            ItemHeight = Dpi.Px(24);
            ShowLines = false;
            ShowNodeToolTips = true;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            _ = SetWindowTheme(Handle, "explorer", null);
            _ = SendMessage(Handle, SetExtendedStyle, new IntPtr(DoubleBuffer), new IntPtr(DoubleBuffer));
        }

        protected override void OnDrawNode(DrawTreeNodeEventArgs e)
        {
            base.OnDrawNode(e);
            if (e.Node is null || e.Bounds.Width <= 0 || e.Bounds.Height <= 0) return;

            var isSelected = (e.State & TreeNodeStates.Selected) != 0;

            // Um ponto a mais de cada lado, para cobrir o contorno que o Windows desenha no item escolhido.
            using (var background = new SolidBrush(isSelected ? Theme.Highlight : BackColor)) e.Graphics.FillRectangle(background, Rectangle.Inflate(e.Bounds, 1, 0));
            const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
            var bounds = e.Bounds;
            bounds.X += Dpi.Px(2);
            if (e.Node is not CatalogNode node)
            {
                TextRenderer.DrawText(e.Graphics, e.Node.Text, Font, bounds, Theme.MutedText, flags);
                return;
            }

            TextRenderer.DrawText(e.Graphics, node.Item.Title, Font, bounds, ForeColor, flags);
            if (node.Item.Detail.Length > 0)
            {
                bounds.X += TextRenderer.MeasureText(e.Graphics, node.Item.Title + "  ", Font, Size.Empty, flags).Width;
                TextRenderer.DrawText(e.Graphics, node.Item.Detail, Font, bounds, Theme.MutedText, flags);
            }
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr window, string name, string? idList);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr mask, IntPtr value);
    }
}
