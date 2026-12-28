using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Pasb.IfcImport.Model;
using LinkState = Pasb.IfcImport.Model.LinkState;

namespace Pasb.Ui;

/// <summary>Uma linha da janela "IFCs vinculados".</summary>
public sealed record IfcLinkRow(string Id, string Name, LinkState State, bool DwgMissing, bool Loaded, bool AtOrigin, LinkOrigin Origin, string Path, DateTime UpdatedUtc, bool Filtered = false)
{
    public bool NeedsUpdate => State == LinkState.Outdated || DwgMissing;

    public string StatusText => State switch
    {
        LinkState.Missing => "IFC não encontrado",
        _ when DwgMissing => "DWG ausente: atualizar",
        LinkState.Outdated => "Precisa atualizar",
        LinkState.Checking => "Verificando...",
        _ => Loaded ? "Atualizado" : "Descarregado",
    };

    /// <summary>A seta abre os níveis e tipos do arquivo.</summary>
    public string NameText => "▼  " + Name + (Filtered ? "  (parcial)" : "");

    public string PositionText => !Loaded ? "—" : !AtOrigin ? "Fora do lugar" : Origin switch { LinkOrigin.Site => "0,0,0 (local do IFC)", LinkOrigin.Georeference => "0,0,0 (georref.)", _ => "0,0,0" };

    public string[] Cells() => new[]
    {
        NameText, StatusText, PositionText, UpdatedUtc == default ? "—" : UpdatedUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm"), Path,
    };
}

public enum IfcLinkAction { Close, Add, Update, ReloadFrom, Visibility, Load, Unload, Remove }

/// <summary>
/// Janela "IFCs vinculados" (PASB_VINCULAR_IFC), no molde do Gerenciar vínculos do Revit: lista com situação, posição e caminho;
/// adicionar vários arquivos de uma vez, atualizar, trocar o arquivo, descarregar e desvincular.
/// Só escolhe a ação: quem executa é o comando, que reabre a janela em seguida.
/// </summary>
public sealed class IfcLinkDialog : Form
{
    public static readonly (string title, int width)[] Columns = { ("Arquivo IFC", 250), ("Situação", 160), ("Posição", 150), ("Atualizado em", 130), ("Caminho", 160) };

    private readonly ListView _list = new()
    {
        View = View.Details, FullRowSelect = true, MultiSelect = true, HideSelection = false, Dock = DockStyle.Fill,
        BackColor = Brand.Field, ForeColor = Brand.BgLight, BorderStyle = BorderStyle.None, OwnerDraw = true, ShowItemToolTips = true,
    };
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 28, ForeColor = Brand.Muted, Padding = new Padding(2, 6, 2, 0) };
    private readonly ComboBox _geometry = Combo(190, "Malhas (leve, referência)", "Sólidos (plota, pesado)");
    private readonly ComboBox _layers = Combo(150, "Por nível", "Por tipo IFC", "Por layer do IFC");
    private readonly ComboBox _colors = Combo(150, "Por nível", "Originais do IFC");
    private readonly ComboBox _origin = Combo(330, "Origem do IFC no 0,0,0 do desenho", "Local do IFC (IfcSite) no 0,0,0 do desenho");
    private readonly Button _add = Brand.Btn("Adicionar IFCs...", primary: true), _update = Brand.Btn("Atualizar"), _updateAll = Brand.Btn("Atualizar todos"),
        _show = Brand.Btn("Níveis e tipos..."), _from = Brand.Btn("Trocar arquivo..."), _load = Brand.Btn("Descarregar"), _remove = Brand.Btn("Desvincular"), _close = Brand.Btn("Fechar");

    public ImportSettings Settings { get; }
    public IfcLinkAction Action { get; private set; } = IfcLinkAction.Close;
    /// <summary>Vínculos escolhidos para a ação.</summary>
    public IReadOnlyList<string> Ids { get; private set; } = Array.Empty<string>();
    /// <summary>Arquivos IFC escolhidos (Adicionar: um ou mais; Trocar arquivo: um).</summary>
    public IReadOnlyList<string> Files { get; private set; } = Array.Empty<string>();
    public LinkOrigin Origin => (LinkOrigin)_origin.SelectedIndex;

    /// <summary>Escolha de arquivos; trocável nos testes.</summary>
    internal Func<bool, IReadOnlyList<string>> Browse;
    internal Func<string, bool> Confirm;

    public IfcLinkDialog(IReadOnlyList<IfcLinkRow> rows, ImportSettings settings, string message = "", string version = "",
        bool hasGeoreference = false, LinkOrigin origin = LinkOrigin.IfcOrigin)
    {
        Settings = settings;
        Browse = OpenFiles;
        Confirm = t => MessageBox.Show(this, t, "PASB", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        Text = "PASB — IFCs vinculados" + (version.Length > 0 ? "  (" + version + ")" : "");
        BackColor = Brand.BgDark; ForeColor = Brand.BgLight; Font = Brand.Sans(9f);
        FormBorderStyle = FormBorderStyle.Sizable; MinimizeBox = false; StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1120, 560); MinimumSize = new Size(960, 460);

        foreach (var (title, width) in Columns) _list.Columns.Add(title, width);
        _list.DrawColumnHeader += DrawHeader;
        _list.DrawItem += (_, e) => e.DrawDefault = true;
        _list.DrawSubItem += (_, e) => e.DrawDefault = true;
        _list.Resize += (_, _) => FillLastColumn();

        var options = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 112, ColumnCount = 1, RowCount = 3, BackColor = Brand.Ink };
        options.Controls.Add(Brand.SectionLabel("Opções dos próximos vínculos"), 0, 0);
        options.Controls.Add(Line(Caption("Geometria"), _geometry, Caption("Layers"), _layers, Caption("Cores"), _colors), 0, 1);
        options.Controls.Add(Line(Caption("Posição"), _origin), 0, 2);

        var side = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 168, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Brand.Ink, Padding = new Padding(10, 0, 0, 0) };
        foreach (Button b in new[] { _add, _update, _updateAll, _show, _from, _load, _remove }) { b.AutoSize = false; b.Size = new Size(152, 32); side.Controls.Add(b); }

        var body = new Panel { Dock = DockStyle.Fill, BackColor = Brand.Ink, Padding = new Padding(14, 12, 14, 6) };
        body.Controls.Add(_list); body.Controls.Add(_status); body.Controls.Add(side); body.Controls.Add(options);
        _list.BringToFront();
        var foot = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = 46, BackColor = Brand.BgDark, Padding = new Padding(8) };
        foot.Controls.Add(_close);
        Controls.Add(Brand.Header("IFCs vinculados", version)); Controls.Add(foot); Controls.Add(body);
        body.BringToFront();
        CancelButton = _close;

        _geometry.SelectedIndex = settings.Geometry == ImportGeometry.Solid ? 1 : 0;
        _layers.SelectedIndex = settings.LayerMode switch { ImportLayerMode.ByIfcType => 1, ImportLayerMode.ByIfcLayer => 2, _ => 0 };
        _colors.SelectedIndex = settings.ColorMode == ImportColorMode.Original ? 1 : 0;
        if (hasGeoreference) _origin.Items.Add("Georreferência da exportação IFC deste desenho");
        _origin.SelectedIndex = Math.Min((int)origin, _origin.Items.Count - 1);

        foreach (IfcLinkRow r in rows)
        {
            var item = new ListViewItem(r.Cells()) { Tag = r, UseItemStyleForSubItems = false, ToolTipText = r.Path };
            foreach (ListViewItem.ListViewSubItem c in item.SubItems) { c.BackColor = Brand.Field; c.ForeColor = Brand.BgLight; }
            item.SubItems[1].ForeColor = r.State == LinkState.Missing ? Brand.ErrorText : r.NeedsUpdate ? Brand.CopperDark : r.Loaded ? Brand.BgLight : Brand.Muted;
            if (r.Loaded && !r.AtOrigin) item.SubItems[2].ForeColor = Brand.ErrorText;
            _list.Items.Add(item);
        }
        _status.Text = message.Length > 0 ? message : Summary(rows);

        _list.SelectedIndexChanged += (_, _) => UpdateButtons();
        _add.Click += (_, _) => { var f = Browse(true); if (f.Count > 0) Choose(IfcLinkAction.Add, files: f); };
        _update.Click += (_, _) => Choose(IfcLinkAction.Update, Selected());
        _updateAll.Click += (_, _) => Choose(IfcLinkAction.Update, All());
        _from.Click += (_, _) => { var f = Browse(false); if (f.Count > 0) Choose(IfcLinkAction.ReloadFrom, Selected(), f); };
        _show.Click += (_, _) => Choose(IfcLinkAction.Visibility, Selected());
        // A seta ao lado do nome (ou clique duplo na linha) abre os níveis e tipos daquele IFC.
        _list.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left && e.X < ArrowWidth && _list.GetItemAt(e.X, e.Y) is { } i) OpenFilter(i); };
        _list.MouseMove += (_, e) => _list.Cursor = e.X < ArrowWidth && _list.GetItemAt(e.X, e.Y) != null ? Cursors.Hand : Cursors.Default;
        _list.MouseDoubleClick += (_, e) => { if (e.X >= ArrowWidth && _list.GetItemAt(e.X, e.Y) is { } i) OpenFilter(i); };
        _load.Click += (_, _) => Choose(AnySelectedLoaded() ? IfcLinkAction.Unload : IfcLinkAction.Load, Selected());
        _remove.Click += (_, _) =>
        {
            var s = Selected();
            if (Confirm($"Desvincular {s.Count} IFC(s) deste desenho? O arquivo IFC não é apagado.")) Choose(IfcLinkAction.Remove, s);
        };
        _close.Click += (_, _) => { Apply(); DialogResult = DialogResult.Cancel; Close(); };
        UpdateButtons();
        FillLastColumn();
    }

    public static string Summary(IReadOnlyCollection<IfcLinkRow> rows)
    {
        if (rows.Count == 0) return "Nenhum IFC vinculado. Clique em \"Adicionar IFCs...\" e escolha um ou mais arquivos.";
        int old = rows.Count(r => r.NeedsUpdate), lost = rows.Count(r => r.State == LinkState.Missing);
        return $"{rows.Count} IFC(s) vinculado(s)" + (old > 0 ? $", {old} para atualizar" : "") + (lost > 0 ? $", {lost} não encontrado(s)" : "") + (old + lost == 0 ? ", tudo em dia" : "") + ".";
    }

    private IEnumerable<IfcLinkRow> SelectedRows() => _list.SelectedItems.Cast<ListViewItem>().Select(i => (IfcLinkRow)i.Tag!);
    private List<string> Selected() => SelectedRows().Select(r => r.Id).ToList();
    private List<string> All() => _list.Items.Cast<ListViewItem>().Select(i => ((IfcLinkRow)i.Tag!).Id).ToList();
    private bool AnySelectedLoaded() => SelectedRows().Any(r => r.Loaded);
    internal void SelectRows(params string[] ids) { foreach (ListViewItem i in _list.Items) i.Selected = ids.Contains(((IfcLinkRow)i.Tag!).Id); }

    private const int ArrowWidth = 24;
    private void OpenFilter(ListViewItem i)
    {
        if (DialogResult == DialogResult.None && ((IfcLinkRow)i.Tag!) is { DwgMissing: false } r) Choose(IfcLinkAction.Visibility, new[] { r.Id });
    }

    private void Apply()
    {
        Settings.Geometry = _geometry.SelectedIndex == 1 ? ImportGeometry.Solid : ImportGeometry.Mesh;
        Settings.LayerMode = _layers.SelectedIndex switch { 1 => ImportLayerMode.ByIfcType, 2 => ImportLayerMode.ByIfcLayer, _ => ImportLayerMode.ByStorey };
        Settings.ColorMode = _colors.SelectedIndex == 1 ? ImportColorMode.Original : ImportColorMode.ByStorey;
    }

    private void Choose(IfcLinkAction action, IReadOnlyList<string>? ids = null, IReadOnlyList<string>? files = null)
    {
        Apply();
        Action = action; Ids = ids ?? Array.Empty<string>(); Files = files ?? Array.Empty<string>();
        DialogResult = DialogResult.OK; Close();
    }

    private void UpdateButtons()
    {
        int n = _list.SelectedItems.Count;
        _update.Enabled = _load.Enabled = _remove.Enabled = n > 0;
        _from.Enabled = n == 1;
        _show.Enabled = n == 1 && !SelectedRows().First().DwgMissing;
        _updateAll.Enabled = _list.Items.Count > 0;
        _load.Text = n == 0 || AnySelectedLoaded() ? "Descarregar" : "Carregar";
    }

    private IReadOnlyList<string> OpenFiles(bool many)
    {
        using var dlg = new OpenFileDialog
        {
            Filter = "IFC (*.ifc)|*.ifc", Multiselect = many,
            Title = many ? "Vincular IFC: escolha um ou mais arquivos (Ctrl ou Shift)" : "Trocar o arquivo IFC deste vínculo",
            InitialDirectory = Directory.Exists(Settings.LastFolder) ? Settings.LastFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return Array.Empty<string>();
        Settings.LastFolder = Path.GetDirectoryName(dlg.FileName) ?? "";
        return dlg.FileNames;
    }

    private void FillLastColumn()
    {
        int used = _list.Columns.Cast<ColumnHeader>().Take(_list.Columns.Count - 1).Sum(c => c.Width);
        _list.Columns[^1].Width = Math.Max(Columns[^1].width, _list.ClientSize.Width - used);
    }

    private static ComboBox Combo(int width, params string[] items)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, Width = width, BackColor = Brand.Button, ForeColor = Brand.BgLight, Margin = new Padding(3, 3, 14, 3) };
        c.Items.AddRange(items);
        return c;
    }

    private static Label Caption(string t) => new() { Text = t, AutoSize = true, ForeColor = Brand.Muted, Margin = new Padding(3, 7, 3, 3) };

    private static FlowLayoutPanel Line(params Control[] controls)
    {
        var p = new FlowLayoutPanel { AutoSize = true, BackColor = Brand.Ink, WrapContents = false, Margin = new Padding(0) };
        p.Controls.AddRange(controls);
        return p;
    }

    private static void DrawHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
    {
        using (var b = new SolidBrush(Brand.Button)) e.Graphics.FillRectangle(b, e.Bounds);
        using (var p = new Pen(Brand.Line)) e.Graphics.DrawLine(p, e.Bounds.Right - 1, e.Bounds.Top, e.Bounds.Right - 1, e.Bounds.Bottom);
        TextRenderer.DrawText(e.Graphics, e.Header?.Text ?? "", e.Font ?? SystemFonts.DefaultFont, Rectangle.Inflate(e.Bounds, -4, 0), Brand.Muted,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
    }
}

public enum IfcLinkToastChoice { Later, Update, Manage }

/// <summary>Aviso no canto inferior direito: "o IFC mudou". Não tira o foco do desenho e não interrompe o comando em andamento.</summary>
public sealed class IfcLinkToast : Form
{
    private readonly Action<IfcLinkToastChoice> _done;
    private bool _answered;

    protected override bool ShowWithoutActivation => true;

    public IfcLinkToast(IReadOnlyList<string> names, Action<IfcLinkToastChoice> done)
    {
        _done = done;
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
        BackColor = Brand.CopperDark; Padding = new Padding(4, 1, 1, 1); Font = Brand.Sans(9f); ForeColor = Brand.BgLight;
        ClientSize = new Size(430, 132);

        var body = new Panel { Dock = DockStyle.Fill, BackColor = Brand.Ink, Padding = new Padding(16, 12, 12, 10) };
        var title = new Label { Dock = DockStyle.Top, Height = 24, Font = Brand.Sans(10.5f, FontStyle.Bold), AutoEllipsis = true, Text = Title(names) };
        var text = new Label { Dock = DockStyle.Top, Height = 40, ForeColor = Brand.Muted, AutoEllipsis = true, Text = Detail(names) };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38, WrapContents = false, BackColor = Brand.Ink, Margin = new Padding(0) };
        void Add(string t, bool primary, IfcLinkToastChoice c) { Button b = Brand.Btn(t, primary); b.Click += (_, _) => Answer(c); buttons.Controls.Add(b); }
        Add("Atualizar agora", true, IfcLinkToastChoice.Update);
        Add("Ver vínculos", false, IfcLinkToastChoice.Manage);
        Add("Depois", false, IfcLinkToastChoice.Later);
        body.Controls.Add(text); body.Controls.Add(title); body.Controls.Add(buttons);
        Controls.Add(body);
    }

    public static string Title(IReadOnlyList<string> names) => names.Count == 1 ? "IFC vinculado precisa ser atualizado" : $"{names.Count} IFCs vinculados precisam ser atualizados";
    internal static string Detail(IReadOnlyList<string> names) => string.Join(", ", names.Take(3)) + (names.Count > 3 ? $" e mais {names.Count - 3}" : "") + (names.Count == 1 ? " foi modificado." : " foram modificados.");

    /// <summary>Posiciona no canto inferior direito da janela do programa (em pixels de tela).</summary>
    public void PlaceIn(Rectangle window) => Location = new Point(window.Right - Width - 28, window.Bottom - Height - 60);

    private void Answer(IfcLinkToastChoice c)
    {
        if (_answered) return;
        _answered = true;
        Close();
        _done(c);
    }
}
