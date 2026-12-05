using System.Linq;
using System.Text.Json.Nodes;

namespace Pasb.Bridge;

/// <summary>
/// Ferramentas de edição do Conector IA (criar, alterar, apagar, numerar, vistas, catálogos e API C#).
/// Portadas do AdvancedSteelMCP (licença MIT). O plugin executa cada uma pelo nome em EditMethod.
/// Unidades: milímetros, coordenadas do mundo (WCS), Z para cima.
/// </summary>
public static partial class ToolCatalog
{
    public const string EditPrefix = "pasb_";

    private static ToolDef[] EditTools => new[]
    {
        // ------------------------------------------------------------------ consulta
        Edit("pasb_overview", "status", "Visão geral do modelo",
            "Versão do Advance Steel, desenho aberto, unidade, contagem de objetos por tipo, quantos objetos estão selecionados " +
            "e se a numeração está em dia. Use antes de modelar.",
            P(), read: true),
        Edit("pasb_list_objects", "list_objects", "Listar objetos",
            "Lista objetos do modelo com filtros (todos são trechos de texto, sem diferenciar maiúsculas). Devolve handle, tipo, " +
            "perfil/tamanho, material, marcas, pontos inicial/final das vigas etc.",
            P(("types", StrArr("Qualquer um de: beam, plate, bolts, anchors, weld, special_part, connector, concrete, feature, joint, grid, user_point, physical (padrão = peças de aço), all")),
              ("profile", Str("Trecho do perfil, ex. \"W 310\" ou \"Ue 127\"; chapas casam \"PL 10\"")),
              ("material", Str("Trecho, ex. \"A572\"")),
              ("name", Str("Trecho do nome (denominação)")),
              ("assembly", Str("Trecho do conjunto")),
              ("role", Str("Trecho da função (role)")),
              ("layer", Str("Trecho da layer")),
              ("part_number", Str("Trecho da marca de peça ou de conjunto")),
              ("detailed", Bool("Detalhe completo por objeto (mais lento)")),
              ("limit", Int("Máximo de objetos (1 a 5000, padrão 200)")),
              ("offset", Int("Pular os N primeiros (paginação)"))), read: true),
        Edit("pasb_get_objects", "get_objects", "Detalhes de objetos",
            "Detalhes completos: geometria (início/fim, contorno, extents), perfil, material, pintura, marcas, atributos do usuário, " +
            "features (cortes/encurtamentos), pesos, dados de parafusos e soldas.",
            P(("handles", Handles())), read: true, required: "handles"),
        Edit("pasb_get_selection", "get_selection", "Ler a seleção",
            "Objetos que o usuário deixou selecionados no Advance Steel (selecionados sem comando ativo). Use quando ele disser " +
            "\"esta viga\", \"as peças selecionadas\". Também devolve entidades do AutoCAD selecionadas (linhas, polilinhas, textos).",
            P(("detailed", Bool("Detalhe completo (padrão true)"))), read: true),
        Edit("pasb_model_summary", "model_summary", "Resumo de quantidades",
            "Quantidades do modelo inteiro: contagem por tipo, vigas por perfil (quantidade, comprimento, peso), chapas por espessura, " +
            "parafusos e chumbadores por tipo, peso total de aço.",
            P(), read: true),
        Edit("pasb_bill_of_materials", "bill_of_materials", "Lista de material (edição)",
            "Lista de material: linhas de peças (marca, quantidade, perfil, comprimento, chapa, material, pesos) e de fixadores. " +
            "Rode pasb_run_numbering antes para ter as marcas.",
            P(("group_by", En("auto = por marca se tudo estiver numerado; senão por perfil/tamanho/material", "auto", "part_number", "profile", "none")),
              ("handles", StrArr("Só estes objetos (padrão: modelo inteiro)")),
              ("csv_path", Str("Também gravar um CSV (separado por ponto e vírgula), caminho completo"))), read: true),

        // ------------------------------------------------------------------ criação
        Edit("pasb_create_beam", "create_beam", "Criar viga/pilar",
            "Cria viga, pilar, barra (reta, curva ou poligonal). Devolve handle, comprimento e peso. Confira o nome do perfil com " +
            "pasb_search_profiles antes. Exemplo de pilar: profile=\"W 200x15.0\", start=[0,0,0], end=[0,0,3000], role=\"Column\".",
            P(("profile", Str("Nome do perfil, ex. \"W 200x15.0\", ou o 'profile' completo devolvido por pasb_search_profiles (\"Classe#@§@#Seção\")")),
              ("start", Pt("Ponto inicial [x, y, z] mm (vigas retas e curvas)")),
              ("end", Pt("Ponto final [x, y, z] mm (vigas retas e curvas)")),
              ("kind", En("Padrão straight (poly se 'points' for dado, curved se 'arc_point' for dado)", "straight", "curved", "poly")),
              ("arc_point", Pt("Viga curva: qualquer ponto do arco entre início e fim")),
              ("points", Pts("Viga poligonal: lista de vértices [[x,y,z], ...]")),
              ("section_type", Str("Classe do perfil quando só o nome for ambíguo (de pasb_search_profiles)")),
              ("z_axis", Vec("Direção do z local da seção (alma/altura). Padrão: +Z para vigas, +X para pilares verticais")),
              ("rotation", Num("Rotação em graus em torno do eixo da peça (absoluta, sobre o z_axis)")),
              ("ref_axis", Str("Ponto da seção sobre a linha início-fim: center (padrão), upper_left, upper_center, upper_right, middle_left, middle_right, lower_left, lower_center, lower_right, contour_center")),
              ("material", Str("Chave do material, ex. \"A572-50\"; valor desconhecido devolve sugestões")),
              ("coating", Str("Pintura/revestimento")),
              ("role", Str("Função (chave ou nome exibido), ex. \"Column\", \"Beam\", \"Rafter\", \"Purlin\", \"Bracing1\"")),
              ("name", Str("Nome/denominação")),
              ("assembly", Str("Conjunto")),
              ("note", Str("Observação")),
              ("layer", Str("Layer")),
              ("user_attributes", UserAttrs())), required: "profile"),
        Edit("pasb_create_plate", "create_plate", "Criar chapa",
            "Cria chapa retangular (center + length + width), circular (center + radius) ou poligonal (points). Exemplo de chapa de " +
            "base sob pilar em [0,0,0]: thickness=20, center=[0,0,0], length=300, width=300, portioning=0, role=\"Baseplate\".",
            P(("thickness", Num("Espessura em mm")),
              ("shape", En("Padrão rectangle (polygon se 'points' for dado)", "rectangle", "polygon", "circle")),
              ("center", Pt("Centro [x, y, z] mm (retângulo/círculo)")),
              ("length", Num("Tamanho ao longo de x_direction, mm")),
              ("width", Num("Tamanho transversal, mm")),
              ("radius", Num("Raio do círculo, mm")),
              ("points", Pts("Vértices do polígono [[x,y,z], ...] (coplanares), mm")),
              ("normal", Vec("Normal da chapa (padrão +Z = chapa deitada; \"x\" = chapa no plano YZ)")),
              ("x_direction", Vec("Direção do 'length' (padrão: X do mundo projetado na chapa)")),
              ("portioning", Num("Para onde vai a espessura: 1 = lado +normal (padrão), 0.5 = centrada, 0 = lado -normal")),
              ("material", Str("Material")), ("coating", Str("Pintura")), ("role", Str("Função")), ("name", Str("Nome")),
              ("assembly", Str("Conjunto")), ("note", Str("Observação")), ("layer", Str("Layer")), ("user_attributes", UserAttrs())),
            required: "thickness"),
        Edit("pasb_create_bolts", "create_bolts", "Criar parafusos",
            "Cria grupo de parafusos (fura as peças ligadas; o comprimento é calculado pela espessura apertada). Ponha 'center' na face " +
            "externa da primeira peça e 'normal' apontando para dentro das peças. Normas/classes/conjuntos válidos: pasb_db_query em AstorBase.",
            FastenerProps(true), required: "center"),
        Edit("pasb_create_anchors", "create_anchors", "Criar chumbadores",
            "Cria grupo de chumbadores (ex. sob a chapa de base). Com normal +Z e center no topo da chapa, os chumbadores descem para a fundação.",
            FastenerProps(false), required: "center"),
        Edit("pasb_create_weld", "create_weld", "Criar solda",
            "Cria solda (ponto ou linha) ligando peças; as peças soldadas formam um conjunto (peça principal + anexas).",
            P(("connect", StrArr("Handles das peças soldadas (a primeira é a principal)")),
              ("point", Pt("Posição do ponto de solda [x, y, z] mm")),
              ("points", Pts("Linha de solda por estes pontos (alternativa a 'point')")),
              ("closed", Bool("Linha de solda fechada (todo o contorno)")),
              ("weld_type", Str("fillet (padrão), double_fillet, butt, v, x, bevel, k, y, hy, u, j, plug, spot, seam")),
              ("thickness", Num("Espessura/garganta em mm (padrão 4)")),
              ("lower_weld_type", Str("Tipo do cordão do outro lado, se houver")),
              ("lower_thickness", Num("Espessura do cordão do outro lado, mm")),
              ("normal", Vec("Normal do sistema da solda (padrão +Z)")),
              ("x_direction", Vec("Direção x do sistema da solda")),
              ("location", En("Onde é feita (padrão shop)", "shop", "site"))), required: "connect"),

        // ------------------------------------------------------------------ alteração
        Edit("pasb_set_properties", "set_properties", "Alterar propriedades",
            "Altera propriedades de um ou mais objetos. Tudo ou nada: se um valor for recusado, nada muda. " +
            "Exemplo: handles=[\"2A7F\"], properties={\"profile\": \"W 250x17.9\", \"material\": \"A572-50\"}.",
            P(("handles", Handles()),
              ("properties", Obj("Qualquer um de: material, coating, role, name, assembly, note, item_number, layer, sp_prefix, mp_prefix, sp_number, " +
                  "mp_number, is_main_part, explicit_quantity, user_attributes {\"1\": \"..\"}; vigas: profile (+ section_type), rotation (graus), ref_axis, " +
                  "start [x,y,z], end [x,y,z]; chapas: thickness, portioning; soldas: thickness, weld_type, location; parafusos/chumbadores: " +
                  "standard, grade, diameter, bolt_assembly, hole_tolerance, location, nx, ny, dx, dy, count, radius"))),
            required: new[] { "handles", "properties" }),
        Edit("pasb_transform_objects", "transform_objects", "Mover/girar/espelhar",
            "Move, gira ou espelha objetos (informe exatamente um entre move, rotate e mirror). Inclua parafusos/soldas ligados se devem acompanhar.",
            P(("handles", Handles()),
              ("move", Pt("Translação [dx, dy, dz] mm")),
              ("rotate", Obj("{\"angle\": graus, \"axis\": [0,0,1], \"center\": [x,y,z]}")),
              ("mirror", Obj("{\"point\": [x,y,z], \"normal\": [1,0,0]} - plano de espelhamento"))), required: "handles"),
        Edit("pasb_copy_objects", "copy_objects", "Copiar objetos",
            "Copia objetos (usa o COPY do Advance Steel: ligações, cortes e parafusos das peças vêm junto). Exemplo: 5 pórticos a cada 6 m -> " +
            "displacement=[0,6000,0], count=5. Devolve os objetos criados.",
            P(("handles", Handles()),
              ("displacement", Pt("Deslocamento da primeira cópia [dx, dy, dz] mm; a cópia i fica em i x deslocamento")),
              ("count", Int("Número de cópias (1 a 200, padrão 1)"))), required: new[] { "handles", "displacement" }),
        Edit("pasb_delete_objects", "delete_objects", "Apagar objetos",
            "Apaga objetos (um passo de desfazer: o usuário pode usar Ctrl+Z no Advance Steel). Confirme com o usuário antes.",
            P(("handles", Handles())), required: "handles", destructive: true),
        Edit("pasb_add_beam_feature", "add_beam_feature", "Encurtar ponta de viga",
            "Adiciona encurtamento numa ponta de viga (com ângulos de corte opcionais). Outros cortes: pasb_run_csharp com BeamNotch / " +
            "BeamMultiContourNotch. ATENÇÃO: no AS 2027 criar encurtamento pela API já derrubou o programa; salve antes.",
            P(("handle", Str("Handle da viga")),
              ("length", Num("Comprimento do encurtamento em mm (negativo alonga)")),
              ("end", En("Ponta (padrão start)", "start", "end")),
              ("kind", En("Tipo de feature", "shorten")),
              ("angle_y", Num("Ângulo de corte em torno do y da seção")),
              ("angle_z", Num("Ângulo de corte em torno do z da seção"))), required: new[] { "handle", "length" }),
        Edit("pasb_run_numbering", "run_numbering", "Rodar numeração",
            "Roda a numeração do Advance Steel (detecção de peças iguais) com a configuração atual, podendo trocar início/passo só nesta rodada. " +
            "Necessária antes de listas, desenhos e NC.",
            P(("handles", StrArr("Só estes objetos (padrão: modelo inteiro)")),
              ("sp_start", Int("Primeiro número de peça simples")), ("sp_step", Int("Passo das peças simples")),
              ("mp_start", Int("Primeiro número de conjunto")), ("mp_step", Int("Passo dos conjuntos")),
              ("reuse_numbers", Bool("Reaproveitar números")),
              ("single_parts", Bool("Numerar peças simples (padrão: configuração atual)")),
              ("main_parts", Bool("Numerar conjuntos (padrão: configuração atual)")))),

        // ------------------------------------------------------------------ vista
        Edit("pasb_select_objects", "select_objects", "Selecionar na tela",
            "Seleciona (destaca) objetos no Advance Steel para o usuário ver, com zoom opcional.",
            P(("handles", Handles()), ("zoom", Bool("Dar zoom nos objetos (padrão true)"))), read: true, required: "handles"),
        Edit("pasb_set_view", "set_view", "Mudar a vista",
            "Muda a vista: direção, zoom (modelo, objetos ou caixa) e estilo visual. Direção ou zoom_box sem clip_to_box desliga o corte de seção.",
            P(("direction", En("Direção da vista", ViewDirections)),
              ("zoom", En("extents = modelo inteiro", "extents", "none")),
              ("zoom_handles", StrArr("Enquadrar estes objetos")),
              ("zoom_box", Obj("Enquadrar esta caixa do mundo: {\"min\": [x,y,z], \"max\": [x,y,z]} (mm)")),
              ("clip_to_box", Bool("Mostrar só o que está dentro da zoom_box na direção da vista (corte)")),
              ("visual_style", En("Estilo visual", VisualStyles))), read: true),
        Edit("pasb_capture_view", "capture_view", "Imagem da vista",
            "Tira uma imagem da janela do Advance Steel como o usuário vê (inclusive nuvem de pontos) e devolve como imagem. " +
            "Pode mudar direção/zoom/corte antes.",
            P(("direction", En("Direção da vista", ViewDirections)),
              ("zoom_handles", StrArr("Enquadrar estes objetos antes")),
              ("zoom_box", Obj("Enquadrar esta caixa: {\"min\": [x,y,z], \"max\": [x,y,z]} (mm)")),
              ("clip_to_box", Bool("Corte pela zoom_box")),
              ("zoom", En("extents = enquadrar o modelo inteiro antes", "extents", "none")),
              ("width", Int("Largura da imagem (200 a 3840, padrão 1280)")),
              ("height", Int("Altura da imagem (200 a 2160, padrão 800)")),
              ("save_to", Str("Também gravar o PNG neste caminho"))), read: true),
        Edit("pasb_send_command", "send_command", "Enviar comando",
            "Envia um comando para a linha de comando do Advance Steel (roda depois desta chamada voltar). Use para UNDO, QSAVE, REGEN, " +
            "LISP ou comandos sem ferramenta própria. Evite comandos que abrem janelas.",
            P(("command", Str("Entrada da linha de comando, ex. \"_.ZOOM _E\", \"_.QSAVE\", \"(command \\\"_.LINE\\\" ...)\""))), required: "command"),

        // ------------------------------------------------------------------ catálogo
        Edit("pasb_search_profiles", "search_profiles", "Procurar perfil",
            "Procura no catálogo de perfis do Advance Steel. Devolve classe, seção e o 'profile' completo para pasb_create_beam.",
            P(("query", Str("Nome ou trecho, ex. \"W 310\", \"Ue 127\", \"92X30\"")),
              ("section_type", Str("Só classes que contenham este texto, ex. \"Gerdau\"")),
              ("limit", Int("Máximo de resultados (1 a 500, padrão 50)"))), read: true, required: "query"),
        Edit("pasb_list_databases", "list_databases", "Listar bancos",
            "Lista os bancos de catálogo do Advance Steel (AstorProfiles, AstorBase = materiais/parafusos/pinturas, AstorRules...).",
            P(), read: true),
        Edit("pasb_db_query", "db_query", "Consulta SQL no catálogo",
            "Consulta SQL somente leitura (um SELECT, T-SQL) num banco de catálogo do Advance Steel. Para materiais, normas/classes/conjuntos " +
            "de parafuso, pinturas, dimensões de perfil e configurações.",
            P(("sql", Str("Um SELECT, ex. SELECT TABLE_NAME FROM INFORMATION_SCHEMA.TABLES ORDER BY 1")),
              ("database", Str("AstorProfiles (padrão), AstorBase, AstorSettings, AstorRules, AstorDetails...")),
              ("max_rows", Int("Máximo de linhas (1 a 5000, padrão 200)"))), read: true, required: "sql"),

        // ------------------------------------------------------------------ API completa
        Edit("pasb_run_csharp", "run_csharp", "Rodar C# no Advance Steel",
            "Roda C# dentro do Advance Steel com a API .NET completa, numa transação (exceção desfaz tudo). Já importados: System, System.Linq, " +
            "Autodesk.AdvanceSteel.{CADAccess, ConstructionTypes, DocumentManagement, Geometry, Modelling, Profiles}; apelidos AcApp, AcDb, AcGe, AcEd. " +
            "ctx: Get(handle), All(\"beam\", ...), P(x,y,z), V(x,y,z), Profile(\"W 200x15.0\"), Log(obj), Doc, Ed. Objetos novos: construa e chame " +
            ".WriteToDb(). Exemplo: var b = (Beam)ctx.Get(\"2A7F\"); b.Material = \"A572-50\"; return new { b.Handle, len = b.GetLength() }; " +
            "Veja assinaturas com pasb_api_help e teste com dry_run=true.",
            P(("code", Str("Corpo de `object Run(ScriptContext ctx)`; use `return` para devolver um valor em JSON")),
              ("dry_run", Bool("Roda, informa o resultado e desfaz todas as alterações")),
              ("usings", StrArr("Namespaces extras, ex. [\"Autodesk.AdvanceSteel.Services\"]"))), required: "code", destructive: true),
        Edit("pasb_api_help", "api_help", "Ajuda da API",
            "Mostra construtores, propriedades, métodos ou valores de enum de tipos da API .NET do Advance Steel/AutoCAD, lidos do programa instalado. " +
            "Use antes de pasb_run_csharp.",
            P(("type", Str("Nome do tipo (\"StraightBeam\", \"Autodesk.AdvanceSteel.Modelling.Plate\") ou termo de busca (\"Bolt\", \"Notch\")")),
              ("member", Str("Só membros que contenham este texto"))), read: true, required: "type"),
    };

    /// <summary>Ferramenta de edição pelo nome do método no plugin.</summary>
    public static bool IsEdit(ToolDef t) => !string.IsNullOrEmpty(t.EditMethod);

    // ------------------------------------------------------------------ construtores de esquema

    // Propriedades (não campos): All, em ToolCatalog.cs, é montado na inicialização estática e a ordem entre arquivos parciais não é garantida.
    private static string[] ViewDirections => new[] { "top", "bottom", "front", "back", "left", "right", "sw_iso", "se_iso", "ne_iso", "nw_iso" };
    private static string[] VisualStyles => new[] { "2d_wireframe", "wireframe", "hidden", "realistic", "conceptual", "shaded", "shaded_edges", "xray" };

    private static ToolDef Edit(string name, string method, string title, string description, JsonObject props,
        bool read = false, string? required = null, bool destructive = false) =>
        Edit(name, method, title, description, props, required == null ? System.Array.Empty<string>() : new[] { required }, read, destructive);

    private static ToolDef Edit(string name, string method, string title, string description, JsonObject props,
        string[] required, bool read = false, bool destructive = false) =>
        new(name, title, description, Schema(props, required), read, method, destructive);

    private static JsonObject P(params (string Key, JsonObject Schema)[] items)
    {
        var o = new JsonObject();
        foreach (var (k, s) in items) o[k] = s;
        return o;
    }

    private static JsonObject Str(string d) => new() { ["type"] = "string", ["description"] = d };
    private static JsonObject Num(string d) => new() { ["type"] = "number", ["description"] = d };
    private static JsonObject Int(string d) => new() { ["type"] = "integer", ["description"] = d };
    private static JsonObject Bool(string d) => new() { ["type"] = "boolean", ["description"] = d };
    private static JsonObject Obj(string d) => new() { ["type"] = "object", ["description"] = d };
    private static JsonObject En(string d, params string[] values) => new() { ["type"] = "string", ["enum"] = Enum(values), ["description"] = d };
    private static JsonObject StrArr(string d) => new() { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = d };
    private static JsonObject Handles() => new()
    {
        ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["minItems"] = 1,
        ["description"] = "Handles dos objetos, ex. [\"2A7F\", \"2A80\"]",
    };
    private static JsonObject Pt(string d) => new()
    {
        ["type"] = "array", ["items"] = new JsonObject { ["type"] = "number" }, ["minItems"] = 2, ["maxItems"] = 3, ["description"] = d,
    };
    private static JsonObject Pts(string d) => new()
    {
        ["type"] = "array",
        ["items"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "number" }, ["minItems"] = 2, ["maxItems"] = 3 },
        ["description"] = d,
    };
    private static JsonObject Vec(string d) => new()
    {
        ["anyOf"] = new JsonArray(
            new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "number" }, ["minItems"] = 2, ["maxItems"] = 3 },
            new JsonObject { ["type"] = "string", ["enum"] = Enum("x", "-x", "y", "-y", "z", "-z") }),
        ["description"] = d + " ([x, y, z] ou nome de eixo: \"x\", \"-x\", \"y\", \"-y\", \"z\", \"-z\")",
    };
    private static JsonObject UserAttrs() => new()
    {
        ["type"] = "object", ["additionalProperties"] = new JsonObject { ["type"] = "string" },
        ["description"] = "Atributos do usuário 1 a 10, ex. {\"1\": \"Treliça T1\", \"3\": \"Etapa 2\"}",
    };

    private static JsonObject FastenerProps(bool bolts)
    {
        JsonObject o = P(
            ("center", Pt(bolts ? "Centro do grupo (retangular/círculo) ou primeiro parafuso (corner) [x, y, z] mm, na face de ligação"
                                : "Centro do grupo de chumbadores [x, y, z] mm (topo da chapa de base)")),
            ("connect", StrArr(bolts ? "Handles das peças atravessadas (os furos são feitos e o comprimento é calculado)"
                                     : "Handles das peças ligadas (normalmente a chapa de base)")),
            ("nx", Int("Quantidade ao longo de x_direction (padrão 2)")),
            ("ny", Int("Quantidade transversal (padrão 2)")),
            ("dx", Num(bolts ? "Espaçamento ao longo de x_direction, mm (padrão 70)" : "Espaçamento ao longo de x_direction, mm (padrão 150)")),
            ("dy", Num(bolts ? "Espaçamento transversal, mm (padrão 70)" : "Espaçamento transversal, mm (padrão 150)")),
            ("normal", Vec(bolts ? "Eixo do parafuso, perpendicular às chapas (padrão +Z)" : "Eixo do chumbador (padrão +Z)")),
            ("x_direction", Vec("Direção das filas nx")),
            ("standard", Str("Norma como está no Advance Steel; vazio = padrão da instalação")),
            ("grade", Str("Classe, ex. \"8.8\", \"A325\"")),
            ("diameter", Num("Diâmetro em mm, ex. 16 para M16")),
            ("bolt_assembly", Str("Conjunto (cabeça/porca/arruelas) como está no Advance Steel")),
            ("hole_tolerance", Num("Folga do furo em mm (ex. 2)")),
            ("location", En("Onde é montado (padrão site)", "site", "shop", "site_drill")));
        if (bolts)
        {
            o["pattern"] = En("Arranjo (padrão rectangular)", "rectangular", "corner", "circle");
            o["count"] = Int("Arranjo circular: número de parafusos (padrão 4)");
            o["radius"] = Num("Arranjo circular: raio, mm (padrão 60)");
        }
        return o;
    }
}
