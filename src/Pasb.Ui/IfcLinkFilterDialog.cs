using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Pasb.IfcImport.Model;

namespace Pasb.Ui;

/// <summary>
/// Níveis e tipos de um IFC vinculado que aparecem no desenho, com as mesmas listas da janela Importar IFC.
/// Uma peça aparece quando o nível e o tipo dela estão marcados.
/// </summary>
public sealed class IfcLinkFilterDialog : Form
{
    private readonly DataGridView _storeys = ImportDialog.Grid(), _types = ImportDialog.Grid();
    private readonly Label _error = new() { Dock = DockStyle.Fill, ForeColor = Brand.ErrorText, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0) };
    private readonly Button _ok = Brand.Btn("Aplicar", primary: true), _cancel = Brand.Btn("Cancelar");

    public List<string> HiddenStoreys { get; private set; }
    public List<string> HiddenTypes { get; private set; }

    public IfcLinkFilterDialog(string name, LinkContents contents, IReadOnlyCollection<string> hiddenStoreys, IReadOnlyCollection<string> hiddenTypes, string version = "")
    {
        HiddenStoreys = hiddenStoreys.ToList(); HiddenTypes = hiddenTypes.ToList();
        Text = "PASB — Níveis e tipos: " + name;
        BackColor = Brand.BgDark; ForeColor = Brand.BgLight; Font = Brand.Sans(9f);
        MinimizeBox = false; StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(680, 760); MinimumSize = new Size(560, 520);

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, BackColor = Brand.Ink, Padding = new Padding(12) };
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        body.Controls.Add(new Label { Text = name, AutoSize = true, Font = Brand.Sans(10.5f, FontStyle.Bold), Margin = new Padding(3, 3, 3, 2) }, 0, 0);
        body.Controls.Add(ImportDialog.HeaderRow("Níveis", "Desmarque o que quiser ocultar", out Button stAll, out Button stNone), 0, 1);
        body.Controls.Add(_storeys, 0, 2);
        body.Controls.Add(ImportDialog.HeaderRow("Tipos", "Desmarque o que quiser ocultar", out Button tyAll, out Button tyNone), 0, 3);
        body.Controls.Add(_types, 0, 4);

        var foot = new Panel { Dock = DockStyle.Bottom, Height = 46, BackColor = Brand.BgDark };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 240, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8), BackColor = Brand.BgDark };
        buttons.Controls.Add(_ok); buttons.Controls.Add(_cancel);
        foot.Controls.Add(_error); foot.Controls.Add(buttons);
        _error.BringToFront();
        Controls.Add(Brand.Header("Níveis e tipos", version)); Controls.Add(foot); Controls.Add(body);
        body.BringToFront();
        AcceptButton = _ok; CancelButton = _cancel;

        AddColumns(_storeys, "Nível", "Cota (m)", 90);
        AddColumns(_types, "Tipo", "Classe IFC", 190);
        _storeys.Columns[2].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        foreach (ScanStorey s in contents.Storeys)
            Add(_storeys, s.Name, !hiddenStoreys.Contains(s.Name, StringComparer.OrdinalIgnoreCase), s.Name, s.Elevation?.ToString("N3", CultureInfo.GetCultureInfo("pt-BR")) ?? "—", s.Count);
        foreach (ScanType t in contents.Types.OrderBy(t => ImportDialog.FriendlyName(t.Name), StringComparer.CurrentCultureIgnoreCase))
            Add(_types, t.Name, !hiddenTypes.Contains(t.Name), ImportDialog.FriendlyName(t.Name), t.Name, t.Count);

        stAll.Click += (_, _) => ImportDialog.CheckAll(_storeys, true); stNone.Click += (_, _) => ImportDialog.CheckAll(_storeys, false);
        tyAll.Click += (_, _) => ImportDialog.CheckAll(_types, true); tyNone.Click += (_, _) => ImportDialog.CheckAll(_types, false);
        _ok.Click += (_, _) => { if (Collect()) { DialogResult = DialogResult.OK; Close(); } };
        _cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
    }

    internal void Check(string key, bool on)
    {
        foreach (DataGridViewRow r in _storeys.Rows.Cast<DataGridViewRow>().Concat(_types.Rows.Cast<DataGridViewRow>()))
            if ((string)r.Tag! == key) r.Cells[0].Value = on;
    }

    /// <summary>Lê as marcas. O que estava oculto e não existe mais nesta revisão continua lembrado.</summary>
    internal bool Collect()
    {
        if (All(_storeys, false) || All(_types, false))
        {
            _error.Text = "Marque ao menos um nível e um tipo. Para esconder o IFC inteiro, use Descarregar.";
            return false;
        }
        HiddenStoreys = Merge(_storeys, HiddenStoreys, StringComparer.OrdinalIgnoreCase);
        HiddenTypes = Merge(_types, HiddenTypes, StringComparer.Ordinal);
        return true;
    }

    private static bool All(DataGridView g, bool on) => g.Rows.Count > 0 && g.Rows.Cast<DataGridViewRow>().All(r => r.Cells[0].Value is true == on);

    private static List<string> Merge(DataGridView g, List<string> before, StringComparer cmp)
    {
        var rows = g.Rows.Cast<DataGridViewRow>().ToList();
        var known = rows.Select(r => (string)r.Tag!).ToHashSet(cmp);
        return before.Where(b => !known.Contains(b)).Concat(rows.Where(r => r.Cells[0].Value is not true).Select(r => (string)r.Tag!)).ToList();
    }

    private static void AddColumns(DataGridView g, string first, string second, int width)
    {
        g.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "", Width = 32 });
        g.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = first, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, ReadOnly = true });
        g.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = second, Width = width, ReadOnly = true });
        g.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Peças", Width = 80, ReadOnly = true, DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight } });
    }

    private static void Add(DataGridView g, string key, bool on, params object[] cells)
    {
        int r = g.Rows.Add(new object[] { on }.Concat(cells).ToArray());
        g.Rows[r].Tag = key;
    }
}
