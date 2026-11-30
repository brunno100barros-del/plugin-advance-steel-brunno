using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Pasb.Model;

namespace Pasb.Ui;

/// <summary>O que o usuário pediu na janela "Classe IFC".</summary>
public enum IfcClassAction { Apply, Remove }

/// <summary>
/// Janela do PASB_CLASSE_IFC: escolhe a classe IFC4, o PredefinedType e a descrição (ObjectType) das peças selecionadas.
/// "Aplicar" grava; "Voltar ao padrão" apaga a escolha (a peça volta à classe da categoria).
/// </summary>
public sealed class IfcClassDialog : Form
{
    private static readonly Color Back = Brand.BgDark, Panel_ = Brand.Ink, Field = Brand.Field, Text_ = Brand.BgLight, Muted = Brand.Muted;

    private readonly ComboBox _class = Combo();
    private readonly ComboBox _type = Combo();
    private readonly TextBox _objectType = new() { Width = 380, BackColor = Field, ForeColor = Text_ };
    private readonly Label _errors = new() { ForeColor = Brand.ErrorText, AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
    private readonly string[] _classes = IfcOverride.Catalog.Keys.ToArray();

    public IfcClassAction Action { get; private set; }
    public IfcOverride? Result { get; private set; }

    /// <param name="parts">Quantidade de peças selecionadas.</param>
    /// <param name="current">Classe já gravada, quando todas as peças têm a mesma; nula = nenhuma ou diferentes.</param>
    /// <param name="withOverride">Quantas peças já têm classe definida.</param>
    public IfcClassDialog(int parts, IfcOverride? current, int withOverride, string version = "")
    {
        Text = "PASB — Classe IFC" + (version.Length > 0 ? "  (" + version + ")" : "");
        BackColor = Back; ForeColor = Text_; Font = Brand.Sans(9f);
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(560, 500);

        var col = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Panel_,
            Padding = new Padding(14), Margin = new Padding(0),
        };
        string state = withOverride == 0 ? "nenhuma com classe definida (todas no padrão)"
            : current is not null && withOverride == parts ? "todas com " + current
            : $"{withOverride} com classe definida, valores diferentes";
        col.Controls.Add(Note($"{parts} peça(s) selecionada(s): {state}.", Text_));

        col.Controls.Add(Brand.SectionLabel("Atalhos"));
        var presets = new FlowLayoutPanel { AutoSize = true, MaximumSize = new Size(530, 0), BackColor = Panel_, Margin = new Padding(0) };
        presets.Controls.Add(Preset("Laje", "IfcSlab", "FLOOR"));
        presets.Controls.Add(Preset("Viga de laje", "IfcBeam", "JOIST"));
        presets.Controls.Add(Preset("Terça", "IfcMember", "PURLIN"));
        presets.Controls.Add(Preset("Pilar", "IfcColumn", "COLUMN"));
        col.Controls.Add(presets);

        col.Controls.Add(Brand.SectionLabel("Classe IFC4"));
        _class.Items.AddRange(_classes.Select(c => (object)$"{c}  —  {IfcOverride.Labels[c]}").ToArray());
        col.Controls.Add(_class);
        col.Controls.Add(Brand.SectionLabel("Tipo (PredefinedType)"));
        col.Controls.Add(_type);
        col.Controls.Add(Brand.SectionLabel("Descrição (ObjectType)"));
        col.Controls.Add(_objectType);
        col.Controls.Add(Note("Opcional, ex.: \"Laje 1 - Nível +3,00\". Obrigatória com USERDEFINED. Vazia = tipo do Advance Steel.", Muted));
        col.Controls.Add(_errors);

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = 46, BackColor = Back, Padding = new Padding(8) };
        var ok = Brand.Btn("Aplicar", primary: true); ok.Width = 110;
        var cancel = Brand.Btn("Cancelar"); cancel.Width = 90;
        var remove = Brand.Btn("Voltar ao padrão"); remove.Enabled = withOverride > 0;
        buttons.Controls.Add(ok); buttons.Controls.Add(cancel); buttons.Controls.Add(remove);
        Controls.Add(Brand.Header("Classe IFC", version)); Controls.Add(buttons); Controls.Add(col);
        col.BringToFront();
        AcceptButton = ok; CancelButton = cancel;

        _class.SelectedIndexChanged += (_, _) => FillTypes(null);
        ok.Click += (_, _) => { if (Collect()) { Action = IfcClassAction.Apply; DialogResult = DialogResult.OK; Close(); } };
        remove.Click += (_, _) => { Action = IfcClassAction.Remove; Result = null; DialogResult = DialogResult.OK; Close(); };
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

        Choose(current?.IfcClass ?? "IfcSlab", current?.PredefinedType ?? "FLOOR");
        _objectType.Text = current?.ObjectType ?? "";
    }

    private bool Collect()
    {
        string cls = _classes[Math.Max(0, _class.SelectedIndex)];
        string type = _type.SelectedItem as string ?? "";
        string? ot = string.IsNullOrWhiteSpace(_objectType.Text) ? null : _objectType.Text.Trim();
        var r = new IfcOverride(cls, type, ot);
        string? err = r.Validate();
        _errors.Text = err ?? "";
        if (err is not null) return false;
        Result = r;
        return true;
    }

    private void Choose(string cls, string type)
    {
        int i = Array.IndexOf(_classes, cls);
        _class.SelectedIndex = i < 0 ? 0 : i;   // dispara FillTypes(null)
        FillTypes(type);
    }

    private void FillTypes(string? wanted)
    {
        string cls = _classes[Math.Max(0, _class.SelectedIndex)];
        string[] types = IfcOverride.Catalog[cls];
        _type.Items.Clear();
        _type.Items.AddRange(types.Cast<object>().ToArray());
        int i = wanted is null ? 0 : Array.IndexOf(types, wanted);
        _type.SelectedIndex = i < 0 ? 0 : i;
    }

    private Button Preset(string text, string cls, string type)
    {
        Button b = Brand.Btn($"{text} ({cls} {type})");
        b.Click += (_, _) => Choose(cls, type);
        return b;
    }

    private static ComboBox Combo() => new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 380, BackColor = Field, ForeColor = Text_, FlatStyle = FlatStyle.Flat,
    };

    private static Label Note(string t, Color c) => new() { Text = t, AutoSize = false, Width = 520, Height = 34, ForeColor = c, Margin = new Padding(3, 4, 3, 3) };
}
