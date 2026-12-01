using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Pasb.Model;

namespace Pasb.Ui;

/// <summary>O que o usuário pediu na janela "Classe IFC".</summary>
public enum IfcClassAction { Apply, Remove, ShowList }

/// <summary>
/// Janela do PASB_CLASSE_IFC: escolhe a classe IFC4, o PredefinedType e a descrição (ObjectType) das peças selecionadas.
/// Abre com os valores atuais da seleção (a classe gravada pelo PASB ou, sem ela, a classe padrão da exportação); campo com
/// valores diferentes mostra "VAR" e, se ficar VAR, cada peça mantém o seu valor.
/// "Aplicar" grava; "Voltar ao padrão" apaga a escolha (a peça volta à classe da categoria); "Peças alteradas…" pede a lista.
/// </summary>
public sealed class IfcClassDialog : Form
{
    private static readonly Color Back = Brand.BgDark, Panel_ = Brand.Ink, Field = Brand.Field, Text_ = Brand.BgLight, Muted = Brand.Muted;
    private const string VarClassItem = IfcField.VarText + "  —  valores diferentes";

    private readonly ComboBox _class = Combo();
    private readonly ComboBox _type = Combo();
    private readonly TextBox _objectType = new() { Width = 380, BackColor = Field, ForeColor = Text_ };
    private readonly Label _errors = new() { ForeColor = Brand.ErrorText, AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
    private readonly string[] _classes = IfcOverride.Catalog.Keys.ToArray();
    private readonly IReadOnlyList<IfcClassPart> _parts;
    private readonly IfcClassEdit _initial;
    private readonly bool _classVar;   // a 1ª linha da lista de classes é "VAR"

    public IfcClassAction Action { get; private set; }

    /// <summary>Campos pedidos ao aplicar (VAR = manter o de cada peça). Nulo nas outras ações.</summary>
    public IfcClassEdit? Result { get; private set; }

    /// <param name="parts">Peças selecionadas, com a classe gravada (se houver) e a classe padrão da exportação.</param>
    public IfcClassDialog(IReadOnlyList<IfcClassPart> parts, string version = "")
    {
        if (parts.Count == 0) throw new ArgumentException("Nenhuma peça.", nameof(parts));
        _parts = parts;
        _initial = IfcClassEdit.FromParts(parts);
        _classVar = _initial.IfcClass.Varies;

        Text = "PASB — Classe IFC" + (version.Length > 0 ? "  (" + version + ")" : "");
        BackColor = Back; ForeColor = Text_; Font = Brand.Sans(9f);
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(600, 590);

        var col = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Panel_,
            Padding = new Padding(14), Margin = new Padding(0),
        };
        col.Controls.Add(Note(StateText(parts), Text_));

        col.Controls.Add(Brand.SectionLabel("Atalhos"));
        var presets = new FlowLayoutPanel { AutoSize = true, MaximumSize = new Size(570, 0), BackColor = Panel_, Margin = new Padding(0) };
        presets.Controls.Add(Preset("Laje", "IfcSlab", "FLOOR"));
        presets.Controls.Add(Preset("Viga de laje", "IfcBeam", "JOIST"));
        presets.Controls.Add(Preset("Terça", "IfcMember", "PURLIN"));
        presets.Controls.Add(Preset("Pilar", "IfcColumn", "COLUMN"));
        col.Controls.Add(presets);

        col.Controls.Add(Brand.SectionLabel("Classe IFC4"));
        if (_classVar) _class.Items.Add(VarClassItem);
        _class.Items.AddRange(_classes.Select(c => (object)$"{c}  —  {IfcOverride.Labels[c]}").ToArray());
        col.Controls.Add(_class);
        col.Controls.Add(Brand.SectionLabel("Tipo (PredefinedType)"));
        col.Controls.Add(_type);
        col.Controls.Add(Brand.SectionLabel("Descrição (ObjectType)"));
        col.Controls.Add(_objectType);
        col.Controls.Add(Note("Opcional, ex.: \"Laje 1 - Nível +3,00\". Obrigatória com USERDEFINED. Vazia = tipo do Advance Steel.", Muted));
        if (_initial.IfcClass.Varies || _initial.PredefinedType.Varies || _initial.ObjectType.Varies)
            col.Controls.Add(Note("VAR = as peças selecionadas têm valores diferentes. Campo deixado em VAR mantém o valor de cada peça.", Muted));
        col.Controls.Add(_errors);

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = 46, BackColor = Back, Padding = new Padding(8) };
        var ok = Brand.Btn("Aplicar", primary: true); ok.Width = 110;
        var cancel = Brand.Btn("Cancelar"); cancel.Width = 90;
        var remove = Brand.Btn("Voltar ao padrão"); remove.Enabled = parts.Any(p => p.Stored is not null);
        var list = Brand.Btn("Peças alteradas…");
        buttons.Controls.Add(ok); buttons.Controls.Add(cancel); buttons.Controls.Add(remove); buttons.Controls.Add(list);
        Controls.Add(Brand.Header("Classe IFC", version)); Controls.Add(buttons); Controls.Add(col);
        col.BringToFront();
        AcceptButton = ok; CancelButton = cancel;

        _class.SelectedIndexChanged += (_, _) => FillTypes(null);
        ok.Click += (_, _) => { if (Collect()) { Action = IfcClassAction.Apply; DialogResult = DialogResult.OK; Close(); } };
        remove.Click += (_, _) => { Action = IfcClassAction.Remove; Result = null; DialogResult = DialogResult.OK; Close(); };
        list.Click += (_, _) => { Action = IfcClassAction.ShowList; Result = null; DialogResult = DialogResult.OK; Close(); };
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

        Choose(_initial.IfcClass.Varies ? null : _initial.IfcClass.Value, _initial.PredefinedType.Varies ? IfcField.VarText : _initial.PredefinedType.Value);
        _objectType.Text = _initial.ObjectType.ToString();
    }

    /// <summary>Linha de resumo da seleção: quantas têm classe do PASB e qual é a classe padrão da exportação.</summary>
    public static string StateText(IReadOnlyCollection<IfcClassPart> parts)
    {
        int withOv = parts.Count(p => p.Stored is not null);
        var stored = parts.Where(p => p.Stored is not null).Select(p => p.Stored!).Distinct().ToList();
        string state = withOv == 0 ? "nenhuma com classe do PASB"
            : withOv == parts.Count && stored.Count == 1 ? "todas com " + stored[0]
            : withOv == parts.Count ? "todas com classe do PASB, valores diferentes"
            : $"{withOv} com classe do PASB, {parts.Count - withOv} no padrão";
        var defaults = parts.Select(p => p.Default).Distinct().ToList();
        string def = defaults.Count == 1 ? $"{defaults[0].IfcClass}.{defaults[0].PredefinedType}" : "varia por peça";
        return $"{parts.Count} peça(s) selecionada(s): {state}. Padrão da exportação: {def}.";
    }

    /// <summary>
    /// Tipos oferecidos para a classe escolhida (nula = VAR). "VAR" entra quando a classe é VAR (cada peça mantém classe e
    /// tipo; a lista traz só os tipos comuns às classes das peças) ou quando as peças têm tipos diferentes e todos existem
    /// na classe escolhida.
    /// </summary>
    public static string[] TypeItems(string? cls, IReadOnlyCollection<IfcClassPart> parts)
    {
        if (cls is null)
        {
            string[] common = parts.Select(p => p.Effective.IfcClass).Distinct()
                .Select(c => (IEnumerable<string>)IfcOverride.Catalog[c]).Aggregate((a, b) => a.Intersect(b)).ToArray();
            return new[] { IfcField.VarText }.Concat(common).ToArray();
        }
        string[] types = IfcOverride.Catalog[cls];
        bool offerVar = parts.Select(p => p.Effective.PredefinedType).Distinct().Count() > 1
                        && parts.All(p => types.Contains(p.Effective.PredefinedType));
        return offerVar ? new[] { IfcField.VarText }.Concat(types).ToArray() : types;
    }

    // Para testes: o que os campos mostram.
    internal string ClassText => _class.SelectedItem as string ?? "";
    internal string TypeText => _type.SelectedItem as string ?? "";
    internal string GetObjectTypeText() => _objectType.Text;
    internal void SetObjectTypeText(string value) => _objectType.Text = value;
    internal bool TryApply() { bool ok = Collect(); if (ok) Action = IfcClassAction.Apply; return ok; }
    internal void ChooseForTest(string? cls, string? type) => Choose(cls, type);

    private string? SelectedClass()
    {
        int i = _class.SelectedIndex - (_classVar ? 1 : 0);
        return i < 0 ? null : _classes[i];
    }

    private bool Collect()
    {
        string? cls = SelectedClass();
        string type = _type.SelectedItem as string ?? "";
        string text = _objectType.Text.Trim();
        var edit = new IfcClassEdit(
            cls is null ? IfcField.Var : IfcField.Of(cls),
            type == IfcField.VarText ? IfcField.Var : IfcField.Of(type),
            _initial.ObjectType.Varies && text == IfcField.VarText ? IfcField.Var : IfcField.Of(text.Length == 0 ? null : text));
        string? err = edit.Validate(_parts);
        _errors.Text = err ?? "";
        if (err is not null) return false;
        Result = edit;
        return true;
    }

    /// <param name="cls">Classe, ou nula para VAR.</param>
    /// <param name="type">Tipo, "VAR" ou nulo (o primeiro da lista).</param>
    private void Choose(string? cls, string? type)
    {
        int i = cls is null ? (_classVar ? 0 : -1) : Array.IndexOf(_classes, cls) + (_classVar ? 1 : 0);
        _class.SelectedIndex = Math.Max(0, i);   // dispara FillTypes(null)
        FillTypes(type);
    }

    private void FillTypes(string? wanted)
    {
        string[] items = TypeItems(SelectedClass(), _parts);
        _type.Items.Clear();
        _type.Items.AddRange(items.Cast<object>().ToArray());
        int i = wanted is null ? 0 : Array.IndexOf(items, wanted);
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

    private static Label Note(string t, Color c) => new() { Text = t, AutoSize = false, Width = 560, Height = 34, ForeColor = c, Margin = new Padding(3, 4, 3, 3) };
}
