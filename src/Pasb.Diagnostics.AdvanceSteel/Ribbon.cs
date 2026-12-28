using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autodesk.Windows;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace Pasb.Diagnostics.AdvanceSteel;

/// <summary>
/// Aba "PASB" na faixa de opções (ribbon) do Advance Steel. Cada botão só envia um comando PASB_* para a linha de comando;
/// nenhuma lógica de leitura ou exportação roda aqui.
/// </summary>
internal static class PasbRibbon
{
    private const string TabId = "PASB_TAB";
    private static bool _hooked;
    private static RibbonButton? _connector;
    private static RibbonButton? _links;
    private static int _linksOutdated;

    /// <summary>Chamado pelo Initialize do plugin. Nunca lança: falha na aba não pode impedir o AutoCAD de abrir.</summary>
    public static void Initialize()
    {
        try
        {
            if (ComponentManager.Ribbon == null) ComponentManager.ItemInitialized += OnItemInitialized;
            else Create();
            if (!_hooked)
            {
                // Trocar de espaço de trabalho recria a faixa de opções: recolocar a aba.
                AcApp.SystemVariableChanged += (_, e) => { if (string.Equals(e.Name, "WSCURRENT", StringComparison.OrdinalIgnoreCase)) SafeCreate(); };
                _hooked = true;
            }
        }
        catch (Exception ex) { StartupLog.Write("Aba PASB (Initialize) falhou: " + ex); }
    }

    private static void OnItemInitialized(object? sender, RibbonItemEventArgs e)
    {
        if (ComponentManager.Ribbon == null) return;
        ComponentManager.ItemInitialized -= OnItemInitialized;
        SafeCreate();
    }

    private static void SafeCreate() { try { Create(); } catch (Exception ex) { StartupLog.Write("Aba PASB (Create) falhou: " + ex); } }

    private static void Create()
    {
        RibbonControl? ribbon = ComponentManager.Ribbon;
        if (ribbon == null || ribbon.FindTab(TabId) != null) return;

        var tab = new RibbonTab { Title = "PASB", Id = TabId };
        _links = Large("IFCs\nvinculados", "PASB_VINCULAR_IFC", "VIN", false,
            "Vincula um ou mais IFCs como referência 3D, na origem 0,0,0 do desenho, e avisa quando um deles precisa ser atualizado.");
        ApplyLinkLook(_linksOutdated);
        tab.Panels.Add(Panel("IFC", Large("Exportar\nIFC", "PASB_EXPORTAR_IFC", "IFC", false,
            "Exporta o modelo para IFC4 georreferenciado, com todas as propriedades do Advance Steel."),
            Large("Importar\nIFC", "PASB_IMPORTAR_IFC", "IMP", false,
            "Importa qualquer IFC como sólidos (plotam) ou malhas (leves), com níveis, cores por nível, layers e blocos."),
            _links,
            Large("Classe\nIFC", "PASB_CLASSE_IFC", "CLS", false,
            "Define a classe IFC das peças selecionadas (ex.: perfis de laje → IfcSlab FLOOR). A janela abre com a classe atual; VAR = valores diferentes. Vale na exportação IFC."),
            Large("Peças com\nclasse IFC", "PASB_CLASSE_IFC_LISTA", "LST", false,
            "Lista as peças do desenho com classe IFC alterada pelo PASB: selecione para aproximar no desenho ou voltar ao padrão.")));
        tab.Panels.Add(Panel("Ligações",
            Large("Menu de\nligações", "PASB_LIGACOES", "LIG", false,
                "Lista as ligações do PASB (contraventamento em X, sistema antidobra...) com uma descrição de cada uma. Escolha e clique Criar."),
            Large("Contraventa-\nmento em X", "PASB_CONTRAVENTAMENTO", "CV", false,
                "Macro (ligação nativa) de contraventamento em X com barra redonda e esticador: clique os 2 cantos opostos (plano XY da UCS) e, se quiser, as vigas de apoio. Para editar: botão direito numa peça da ligação > Editar ligação."),
            Large("Sistema\nantidobra", "PASB_ANTIDOBRA", "AD", false,
                "Macro (ligação nativa) de correntes de terça: agulhas entre as almas, barras rígidas com cantoneiras parafusadas e tirantes diagonais. Selecione as terças de uma água e depois os pórticos A e B (ENTER usa as pontas das terças). Para editar: botão direito numa peça da ligação > Editar ligação."),
            Large("Mão\nfrancesa", "PASB_MAOFRANCESA", "MF", false,
                "Macro (ligação nativa) de mão francesa entre a terça e o banzo inferior: cantoneira (ou perfil) parafusada na lateral da terça e numa chapa soldada no banzo. Clique a terça e depois o banzo inferior. Para editar: botão direito numa peça da ligação > Editar ligação."),
            Large("Editar\ncontravent.", "PASB_EDITAR_CONTRAVENTAMENTO", "ED", false,
                "Só para contraventamentos da versão simples (antes da macro nativa). A macro nativa edita pelo botão direito numa peça > Editar ligação.")));
        tab.Panels.Add(Panel("Render",
            Large("Renderizar", "PASB_RENDERIZAR", "RND", false,
                "Abre uma janela com a estrutura renderizada na vista atual (realista ou render completo com materiais e luzes). Nada é salvo: na janela há Salvar imagem, Copiar e Inserir na prancha."),
            Large("Vista realista\nna prancha", "PASB_VISTA_REALISTA", "VR", false,
                "Num layout (prancha): cria uma janela de vista com a vista atual do modelo em estilo Realista, que sai realista na impressão e no PDF.")));
        tab.Panels.Add(Panel("Numeração", Large("Numerar\nitens", "PASB_NUMERAR_ITENS", "Nº", false,
            "Numeração itemizada, como no Revit: peças iguais ganham o mesmo item (vigas por perfil, chapas por espessura, parafusos por diâmetro x comprimento), com prévia e filtros antes de gravar.")));
        tab.Panels.Add(Panel("Listas", Large("Lista de\nmaterial", "PASB_LISTA_MATERIAL", "LM", false,
            "Lê o modelo (sem alterá-lo) e insere no desenho uma tabela com perfis, chapas e parafusos: comprimento, quantidade, peso e pintura.")));
        tab.Panels.Add(Panel("Diagnóstico",
            Large("Diagnóstico\nseleção", "PASB_DIAG_SEL", "SEL", false, "Lê os objetos selecionados (somente leitura) e grava o resultado em Documentos\\PASB-Diagnostics."),
            Large("Diagnóstico\nmodelo", "PASB_DIAG_ALL", "ALL", false, "Lê todos os objetos do modelo (somente leitura).")));
        _connector = Large("Conector\nIA", "PASB_CONECTOR_IA", "IA", true,
            "Liga/desliga a ponte local para o assistente de IA (Claude) ler o modelo e exportar IFC. Nenhuma ferramenta altera o desenho.");
        ApplyConnectorLook(AiConnector.IsRunning);
        tab.Panels.Add(Panel("IA", _connector));
        tab.Panels.Add(Panel("PASB", Large("Sobre", "PASB_DIAG_VERSION", "i", false, "Mostra a versão instalada do plugin.")));
        ribbon.Tabs.Add(tab);
    }

    /// <summary>Atualiza o botão "Conector IA" (ligado em verde, desligado em roxo). Nunca lança.</summary>
    public static void SetConnectorState(bool on)
    {
        try { ApplyConnectorLook(on); } catch (Exception ex) { StartupLog.Write("Botão Conector IA falhou: " + ex); }
    }

    /// <summary>Marca o botão "IFCs vinculados" com o número de arquivos a atualizar. Nunca lança.</summary>
    public static void SetLinkState(int outdated)
    {
        if (outdated == _linksOutdated) return;
        _linksOutdated = outdated;
        try { ApplyLinkLook(outdated); } catch (Exception ex) { StartupLog.Write("Botão IFCs vinculados falhou: " + ex); }
    }

    private static void ApplyLinkLook(int outdated)
    {
        if (_links == null) return;
        System.Drawing.Color? dot = outdated > 0 ? Pasb.Ui.Brand.P1 : null;
        _links.Text = outdated > 0 ? $"IFCs vinculados\n({outdated} a atualizar)" : "IFCs\nvinculados";
        _links.LargeImage = Icon("VIN", false, 32, dot);
        _links.Image = Icon("VIN", false, 16, dot);
    }

    private static void ApplyConnectorLook(bool on)
    {
        if (_connector == null) return;
        System.Drawing.Color? dot = on ? Pasb.Ui.Brand.Ok : null;
        _connector.Text = on ? "Conector IA\n(ligado)" : "Conector\nIA";
        _connector.LargeImage = Icon("IA", true, 32, dot);
        _connector.Image = Icon("IA", true, 16, dot);
    }

    private static RibbonPanel Panel(string title, params RibbonItem[] items)
    {
        var src = new RibbonPanelSource { Title = title };
        foreach (RibbonItem i in items) src.Items.Add(i);
        return new RibbonPanel { Source = src };
    }

    private static RibbonButton Large(string text, string command, string glyph, bool eye, string tooltip) => new()
    {
        Text = text,
        ShowText = true,
        ShowImage = true,
        Size = RibbonItemSize.Large,
        Orientation = Orientation.Vertical,
        LargeImage = Icon(glyph, eye, 32),
        Image = Icon(glyph, eye, 16),
        ToolTip = tooltip,
        // Cancela o comando em andamento e executa. "Editar" e "Classe IFC" não cancelam, para aproveitar as peças já selecionadas.
        CommandParameter = (command.StartsWith("PASB_EDITAR_", StringComparison.Ordinal) || command == "PASB_CLASSE_IFC" ? "" : "\x03\x03") + command + " ",
        CommandHandler = new SendCommand(),
    };

    /// <summary>Ícone com a identidade Coordix (cartão escuro, sigla em cobre ou o símbolo do olho), gerado em código.</summary>
    private static ImageSource Icon(string glyph, bool eye, int size, System.Drawing.Color? dot = null)
    {
        byte[] png = Pasb.Ui.Brand.RibbonIconPng(glyph, size, eye, dot);
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = new System.IO.MemoryStream(png);
        img.EndInit();
        img.Freeze();
        return img;
    }

    private sealed class SendCommand : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter)
        {
            if (parameter is RibbonButton { CommandParameter: string cmd })
                AcApp.DocumentManager.MdiActiveDocument?.SendStringToExecute(cmd, true, false, true);
        }
    }
}
