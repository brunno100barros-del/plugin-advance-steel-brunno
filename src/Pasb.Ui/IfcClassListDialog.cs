using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Pasb.Model;

namespace Pasb.Ui;

/// <summary>Uma peça do desenho com classe IFC definida pelo PASB (XData PASB_CLASSE_IFC).</summary>
/// <param name="Handle">Handle da peça (hex).</param>
/// <param name="PartType">Tipo do Advance Steel, ex.: "StraightBeam", "Plate".</param>
/// <param name="Profile">Perfil (vigas) ou espessura (chapas); vazio quando não se aplica.</param>
public sealed record IfcClassListRow(string Handle, string PartType, string Profile, IfcOverride Override)
{
    /// <summary>Textos das colunas, na ordem de <see cref="IfcClassListDialog.Columns"/>.</summary>
    public string[] Cells() => new[] { Handle, PartType, Profile, Override.IfcClass, Override.PredefinedType, Override.ObjectType ?? "" };

    /// <summary>Ordem da lista: classe, tipo, descrição, perfil e handle (numérico).</summary>
    public static IReadOnlyList<IfcClassListRow> Sort(IEnumerable<IfcClassListRow> rows) => rows
        .OrderBy(r => r.Override.IfcClass, StringComparer.Ordinal).ThenBy(r => r.Override.PredefinedType, StringComparer.Ordinal)
        .ThenBy(r => r.Override.ObjectType ?? "", StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(r => r.Profile, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(r => long.TryParse(r.Handle, System.Globalization.NumberStyles.HexNumber, null, out long h) ? h : long.MaxValue)
        .ToList();

    /// <summary>Resumo por classe para o rodapé: "12 peça(s): 10 IfcSlab.FLOOR, 2 IfcMember.PURLIN".</summary>
    public static string Summary(IReadOnlyCollection<IfcClassListRow> rows) => rows.Count == 0
        ? "Nenhuma peça deste desenho tem classe IFC definida pelo PASB: todas saem com a classe padrão."
        : $"{rows.Count} peça(s): " + string.Join(", ", rows.GroupBy(r => r.Override.IfcClass + "." + r.Override.PredefinedType)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}"));
}

/// <summary>O que o usuário pediu na lista de peças alteradas.</summary>
public enum IfcClassListAction { Close, Select }

/// <summary>
/// Lista das peças do desenho com classe IFC definida pelo PASB (PASB_CLASSE_IFC_LISTA, ou "Peças alteradas…" na janela
/// Classe IFC). Permite selecionar/aproximar as peças no desenho e voltá-las ao padrão (apagar o XData).
/// A leitura e a gravação ficam com o comando (<paramref name="load"/> e <paramref name="reset"/>): a janela não usa a API.
/// </summary>
public sealed class IfcClassListDialog : Form
{
    private static readonly Color Back = Brand.BgDark, Panel_ = Brand.Ink, Field = Brand.Field, Text_ = Brand.BgLight, Muted = Brand.Muted;

    public static readonly (string title, int width)[] Columns =
    {
        ("Handle", 70), ("Peça", 110), ("Perfil / chapa", 150), ("Classe IFC", 150), ("Tipo", 100), ("Descrição", 180),
    };

    private readonly ListView _list = new()
    {
        View = View.Details, FullRowSelect = true, MultiSelect = true, HideSelection = false, Dock = DockStyle.Fill,
        BackColor = Field, ForeColor = Text_, BorderStyle = BorderStyle.None, OwnerDraw = true,
    };
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 40, ForeColor = Muted, Padding = new Padding(2, 6, 2, 0) };
    private readonly Func<IReadOnlyList<IfcClassListRow>> _load;
    private readonly Func<IReadOnlyList<string>, string> _reset;
    private readonly Button _select, _remove;
    private IReadOnlyList<IfcClassListRow> _rows = Array.Empty<IfcClassListRow>();
    private int _sortColumn = -1;
    private bool _sortDesc;

    public IfcClassListAction Action { get; private set; } = IfcClassListAction.Close;

    /// <summary>Handles escolhidos para selecionar no desenho (ação <see cref="IfcClassListAction.Select"/>).</summary>
    public IReadOnlyList<string> SelectedHandles { get; private set; } = Array.Empty<string>();

    /// <param name="load">Lê as peças com classe definida (chamado ao abrir e depois de cada "Voltar ao padrão").</param>
    /// <param name="reset">Apaga a classe das peças (handles) e devolve a mensagem para o rodapé.</param>
    public IfcClassListDialog(Func<IReadOnlyList<IfcClassListRow>> load, Func<IReadOnlyList<string>, string> reset, string version = "")
    {
        _load = load; _reset = reset;
        Text = "PASB — Peças com classe IFC" + (version.Length > 0 ? "  (" + version + ")" : "");
        BackColor = Back; ForeColor = Text_; Font = Brand.Sans(9f);
        FormBorderStyle = FormBorderStyle.Sizable; MaximizeBox = true; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(800, 520); MinimumSize = new Size(640, 360);

        foreach (var (title, width) in Columns) _list.Columns.Add(title, width);
        _list.DrawColumnHeader += DrawHeader;
        _list.DrawItem += (_, e) => e.DrawDefault = true;
        _list.DrawSubItem += (_, e) => e.DrawDefault = true;
        _list.Resize += (_, _) => FillLastColumn();

        var body = new Panel { Dock = DockStyle.Fill, BackColor = Panel_, Padding = new Padding(14, 10, 14, 6) };
        var intro = new Label
        {
            Dock = DockStyle.Top, Height = 38, ForeColor = Text_,
            Text = "Peças deste desenho com classe IFC definida pelo PASB (as demais saem com a classe padrão). " +
                   "Selecione uma ou mais linhas (Ctrl, Shift, Ctrl+A).",
        };
        body.Controls.Add(_list); body.Controls.Add(_status); body.Controls.Add(intro);
        _list.BringToFront();

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = 46, BackColor = Back, Padding = new Padding(8) };
        _select = Brand.Btn("Selecionar no desenho", primary: true);
        var close = Brand.Btn("Fechar"); close.Width = 90;
        _remove = Brand.Btn("Voltar ao padrão");
        buttons.Controls.Add(_select); buttons.Controls.Add(close); buttons.Controls.Add(_remove);
        Controls.Add(Brand.Header("Peças com classe IFC", version)); Controls.Add(buttons); Controls.Add(body);
        body.BringToFront();
        CancelButton = close;

        _list.SelectedIndexChanged += (_, _) => UpdateButtons();
        _list.DoubleClick += (_, _) => Choose();
        _list.ColumnClick += (_, e) => { _sortDesc = e.Column == _sortColumn && !_sortDesc; _sortColumn = e.Column; Fill(); };
        _list.KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.A) { foreach (ListViewItem i in _list.Items) i.Selected = true; e.Handled = true; }
        };
        _select.Click += (_, _) => Choose();
        _remove.Click += (_, _) => ResetSelected();
        close.Click += (_, _) => { Action = IfcClassListAction.Close; DialogResult = DialogResult.Cancel; Close(); };

        Reload(null);
    }

    /// <summary>Linhas mostradas, na ordem da lista (para testes).</summary>
    internal IReadOnlyList<IfcClassListRow> Rows => _list.Items.Cast<ListViewItem>().Select(i => (IfcClassListRow)i.Tag!).ToList();
    internal string StatusText => _status.Text;
    internal void SelectRows(params string[] handles) { foreach (ListViewItem i in _list.Items) i.Selected = handles.Contains(((IfcClassListRow)i.Tag!).Handle); }
    internal void ResetSelectedForTest() => ResetSelected();
    internal void ChooseForTest() => Choose();

    private IReadOnlyList<string> Selected() => _list.SelectedItems.Cast<ListViewItem>().Select(i => ((IfcClassListRow)i.Tag!).Handle).ToList();

    private void Choose()
    {
        var handles = Selected();
        if (handles.Count == 0) return;
        SelectedHandles = handles; Action = IfcClassListAction.Select; DialogResult = DialogResult.OK; Close();
    }

    private void ResetSelected()
    {
        var handles = Selected();
        if (handles.Count == 0) return;
        string msg;
        try { msg = _reset(handles); }
        catch (Exception ex) { msg = "Falhou: " + ex.Message; }
        Reload(msg);
    }

    private void Reload(string? message)
    {
        try { _rows = IfcClassListRow.Sort(_load()); }
        catch (Exception ex) { _rows = Array.Empty<IfcClassListRow>(); message = "Não foi possível ler o desenho: " + ex.Message; }
        Fill();
        _status.Text = (message is null ? "" : message + "  ") + IfcClassListRow.Summary(_rows);
    }

    private void Fill()
    {
        IEnumerable<IfcClassListRow> rows = _rows;
        if (_sortColumn >= 0)
        {
            int c = _sortColumn;
            rows = _sortDesc ? rows.OrderByDescending(r => r.Cells()[c], StringComparer.CurrentCultureIgnoreCase)
                             : rows.OrderBy(r => r.Cells()[c], StringComparer.CurrentCultureIgnoreCase);
        }
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var r in rows) _list.Items.Add(new ListViewItem(r.Cells()) { Tag = r });
        _list.EndUpdate();
        FillLastColumn();
        UpdateButtons();
    }

    /// <summary>A última coluna ocupa o resto da largura (sem a faixa clara do cabeçalho do Windows à direita).</summary>
    private void FillLastColumn()
    {
        if (_list.Columns.Count == 0) return;
        int used = _list.Columns.Cast<ColumnHeader>().Take(_list.Columns.Count - 1).Sum(c => c.Width);
        _list.Columns[_list.Columns.Count - 1].Width = Math.Max(Columns[^1].width, _list.ClientSize.Width - used);
    }

    private void UpdateButtons() { _select.Enabled = _remove.Enabled = _list.SelectedItems.Count > 0; }

    private static void DrawHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
    {
        using (var b = new SolidBrush(Brand.Button)) e.Graphics.FillRectangle(b, e.Bounds);
        using (var p = new Pen(Brand.Line)) e.Graphics.DrawLine(p, e.Bounds.Right - 1, e.Bounds.Top, e.Bounds.Right - 1, e.Bounds.Bottom);
        TextRenderer.DrawText(e.Graphics, e.Header?.Text ?? "", e.Font ?? SystemFonts.DefaultFont, Rectangle.Inflate(e.Bounds, -4, 0), Muted,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
    }
}
