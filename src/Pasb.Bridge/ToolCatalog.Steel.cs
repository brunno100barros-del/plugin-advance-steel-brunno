using System.Linq;
using System.Text.Json.Nodes;

namespace Pasb.Bridge;

/// <summary>
/// Ferramentas de modelagem advsteel_* (mesmos nomes, parâmetros e comportamento do AdvancedSteelMCP, MIT, Shame625).
/// O plugin repassa cada uma ao Pasb.Steel.dll (método = nome sem o prefixo "advsteel_").
/// Sem campos estáticos aqui: o All (ToolCatalog.cs) é inicializado chamando SteelTools().
/// </summary>
public static partial class ToolCatalog
{
    public const string SteelPrefix = "advsteel_";
    public const string SteelReload = "advsteel_reload_plugin";

    private static ToolDef[] SteelTools() => new[]
    {
        // ------------------------------------------------------------------ consulta
        R("status", "Advance Steel: status",
            "Connection check and overview: Advance Steel version, open drawing, units, object counts per type, " +
            "number of selected objects and numbering status. Call this first.",
            S()),
        R("list_objects", "Listar objetos",
            "List model objects with optional filters (all filters are case-insensitive substrings). " +
            "Returns handle, type, profile/size, material, part numbers, start/end points for beams, etc.",
            S(new JsonObject
            {
                ["types"] = StrArr("Any of: beam, plate, bolts, anchors, weld, special_part, connector, concrete (walls/slabs/footings/concrete beams), feature, joint, grid, user_point, physical (default = steel parts), all"),
                ["profile"] = Str("Substring of the profile, e.g. \"HEA\" or \"IPE 300\"; plates match \"PL 10\""),
                ["material"] = Str("Substring, e.g. \"S355\""),
                ["name"] = Str("Substring of the object name (denotation), e.g. \"Column\""),
                ["assembly"] = Str(null),
                ["role"] = Str(null),
                ["layer"] = Str(null),
                ["part_number"] = Str("Substring of single/main part number"),
                ["detailed"] = Bool("Full details per object (slower, more text)"),
                ["limit"] = Int(null, 1, 5000, 200),
                ["offset"] = Int(null, 0, null, 0),
            })),
        R("get_objects", "Detalhes de objetos",
            "Full details of objects: geometry (start/end, contour, extents), profile, material, coating, part numbers, " +
            "user attributes, features (cuts/shortenings), weights, bolt and weld data.",
            S(new JsonObject { ["handles"] = Handles() }, "handles")),
        R("get_selection", "Objetos selecionados",
            "Objects the user has currently selected in Advance Steel (selected while no command is running). " +
            "Use when the user says \"this beam\", \"the selected parts\", etc.",
            S(new JsonObject { ["detailed"] = Bool(null, true) })),
        R("model_summary", "Resumo do modelo",
            "Quantities of the whole model: counts per type, beams grouped by profile (count, length, weight), " +
            "plates by thickness (count, area, weight), bolts/anchors by type, total steel weight.",
            S(), timeout: 300),
        R("bill_of_materials", "Lista de materiais (BOM)",
            "Bill of materials: part rows (position, quantity, profile, length, plate size, material, weights) and " +
            "fastener rows (standard, grade, diameter, length, quantity). Run advsteel_run_numbering first for positions.",
            S(new JsonObject
            {
                ["group_by"] = Enum("auto = by part number when all parts are numbered, else by profile/size/material", "auto", "auto", "part_number", "profile", "none"),
                ["handles"] = StrArr("Only these objects (default: whole model)"),
                ["csv_path"] = Str("Also write a CSV (semicolon separated, opens in Excel), e.g. C:\\Users\\me\\Desktop\\bom.csv"),
            }), timeout: 300),

        // ------------------------------------------------------------------ criação
        W("create_beam", "Criar viga/pilar",
            "Create a steel beam/column (straight, curved or poly beam). Returns the new beam's details (handle, length, weight). " +
            "Example column: profile=\"HEB200\", start=[0,0,0], end=[0,0,3000], role=\"Column\".",
            S(new JsonObject
            {
                ["profile"] = Str("Section name, e.g. \"HEA200\", \"IPE300\", or full \"SectionType#@§@SectionName\" from advsteel_search_profiles"),
                ["start"] = Point("Start point [x, y, z] mm (straight and curved beams)"),
                ["end"] = Point("End point [x, y, z] mm (straight and curved beams)"),
                ["kind"] = Enum("Default: straight (poly if 'points' given, curved if 'arc_point' given)", null, "straight", "curved", "poly"),
                ["arc_point"] = Point("Curved beam: any point on the arc between start and end"),
                ["points"] = Points("Poly beam: list of [x, y, z] vertices"),
                ["section_type"] = Str("Section type/class when the name alone is ambiguous (from advsteel_search_profiles)"),
                ["z_axis"] = Vec("Direction of the section's local z (web/height direction). Default: towards +Z for beams, +X for vertical columns"),
                ["rotation"] = Num("Rotation about the beam axis in degrees (absolute, on top of z_axis)"),
                ["ref_axis"] = Str("Which point of the section lies on the start-end line: center (default), upper_left, upper_center, upper_right, middle_left, middle_right, lower_left, lower_center (beam sits on top of the line), lower_right, contour_center"),
                ["material"] = Str("Material key, e.g. \"S235JR\", \"S355J2\" (default S355JR); unknown values return suggestions"),
                ["coating"] = Str("e.g. \"Galvanised\", \"Paint\", \"Shotblast\""),
                ["role"] = Str("Model role key or its display name, e.g. \"Column\", \"Beam\" (= Horizontal_Beam), \"Rafter\", \"Purlin\", \"Girder\", \"Bracing1\", \"Stringer\""),
                ["name"] = Str("Object name/denotation"),
                ["assembly"] = Str(null), ["note"] = Str(null), ["layer"] = Str(null),
                ["user_attributes"] = UserAttributes(),
            }, "profile")),
        W("create_plate", "Criar chapa",
            "Create a plate: rectangle (center + length + width), circle (center + radius) or polygon (points). " +
            "Example base plate under a column standing at [0,0,0]: thickness=20, center=[0,0,0], length=300, width=300, " +
            "portioning=0, role=\"Baseplate\". Weights are in kg.",
            S(new JsonObject
            {
                ["thickness"] = Num("mm (> 0)"),
                ["shape"] = Enum("Default: rectangle (polygon if 'points' given)", null, "rectangle", "polygon", "circle"),
                ["center"] = Point("Rectangle/circle centre [x, y, z] mm"),
                ["length"] = Num("Rectangle size along x_direction, mm"),
                ["width"] = Num("Rectangle size across, mm"),
                ["radius"] = Num("Circle radius, mm"),
                ["points"] = Points("Polygon vertices [[x,y,z], ...] (planar), mm"),
                ["normal"] = Vec("Plate normal (default +Z = horizontal plate; e.g. \"x\" for a plate in the YZ plane)"),
                ["x_direction"] = Vec("Direction of 'length' (default: world X projected onto the plate)"),
                ["portioning"] = Num("Where the thickness goes relative to center/points plane: 1 = on the +normal side (default), 0.5 = centred, 0 = on the -normal side (e.g. base plate under a column foot: center at the foot, portioning 0)"),
                ["material"] = Str(null), ["coating"] = Str(null), ["role"] = Str(null), ["name"] = Str(null),
                ["assembly"] = Str(null), ["note"] = Str(null), ["layer"] = Str(null),
                ["user_attributes"] = UserAttributes(),
            }, "thickness")),
        W("create_bolts", "Criar parafusos",
            "Create a bolt group (with holes in the connected parts; length is computed from the clamped thickness). " +
            "Defaults: standard \"14399-4\" (EN 14399-4 HV), grade 10.9, M16, set \"Mu2S\", hole tolerance 2 mm. " +
            "Put 'center' on the outer surface of the first part and point 'normal' into the parts. " +
            "Valid standards/grades/sets: advsteel_db_query on AstorBase (BoltDefinition, SetOfBolts) or copy from an existing group.",
            S(Fastener(new JsonObject
            {
                ["center"] = Point("Pattern centre (rectangular/circle) or first bolt (corner) [x, y, z] mm, on the connection surface"),
                ["connect"] = StrArr("Handles of the parts the bolts go through (holes are made automatically and the bolt length is computed)"),
                ["pattern"] = Enum(null, "rectangular", "rectangular", "corner", "circle"),
                ["nx"] = Int("Bolts along x_direction (default 2)", 1),
                ["ny"] = Int("Bolts across (default 2)", 1),
                ["dx"] = Num("Spacing along x_direction, mm (default 70)"),
                ["dy"] = Num("Spacing across, mm (default 70)"),
                ["count"] = Int("Circle pattern: number of bolts (default 4)"),
                ["radius"] = Num("Circle pattern radius, mm (default 60)"),
                ["normal"] = Vec("Bolt axis direction, perpendicular to the plates (default +Z)"),
                ["x_direction"] = Vec("Direction of the nx rows"),
                ["standard"] = Str("Bolt standard as named in Advance Steel, e.g. \"EN 14399-4\" (default: Advance Steel default)"),
                ["grade"] = Str("e.g. \"8.8\", \"10.9\""),
                ["diameter"] = Num("Bolt diameter mm, e.g. 16 for M16"),
                ["bolt_assembly"] = Str("Bolt set name in Advance Steel (head/nut/washers combination)"),
                ["hole_tolerance"] = Num("Hole clearance mm (e.g. 2)"),
            }), "center")),
        W("create_anchors", "Criar chumbadores",
            "Create an anchor bolt group (e.g. under a column base plate). With normal +Z and center on the top of the " +
            "base plate, the anchors go down into the foundation. Default: \"J-Anker Ringbuch\" 4.6 M16 x 450.",
            S(Fastener(new JsonObject
            {
                ["center"] = Point("Centre of the anchor group [x, y, z] mm (top of the base plate)"),
                ["connect"] = StrArr("Handles of parts to connect (usually the base plate)"),
                ["nx"] = Int(null), ["ny"] = Int(null),
                ["dx"] = Num("Spacing along x_direction, mm (default 150)"),
                ["dy"] = Num("Spacing across, mm (default 150)"),
                ["normal"] = Vec("Anchor axis direction (default +Z)"),
                ["x_direction"] = Vec(null),
                ["standard"] = Str(null), ["grade"] = Str(null), ["diameter"] = Num(null),
                ["bolt_assembly"] = Str(null), ["hole_tolerance"] = Num(null),
            }), "center")),
        W("create_weld", "Criar solda",
            "Create a weld (point or line) connecting parts; welded parts form one assembly (main part + attached parts).",
            S(new JsonObject
            {
                ["connect"] = StrArr("Handles of the welded parts (first one is the main part)", 1),
                ["point"] = Point("Weld point position [x, y, z] mm"),
                ["points"] = Points("Weld line along these points (alternative to 'point')"),
                ["closed"] = Bool("Weld line is a closed loop (all around)"),
                ["weld_type"] = Str("fillet, double_fillet, butt, v, x, bevel, k, y, hy, u, j, plug, spot, seam (default fillet)"),
                ["thickness"] = Num("Weld thickness/throat in mm (default 4)"),
                ["lower_weld_type"] = Str("Second (other side) seam type, if any"),
                ["lower_thickness"] = Num(null),
                ["normal"] = Vec("Weld coordinate system normal (default +Z)"),
                ["x_direction"] = Vec(null),
                ["location"] = Enum(null, "shop", "shop", "site"),
            }, "connect")),

        // ------------------------------------------------------------------ alteração
        W("set_properties", "Alterar propriedades",
            "Change properties of one or more objects. All-or-nothing: if any value is rejected, nothing changes. " +
            "Example: handles=[\"2A7F\"], properties={\"profile\": \"HEA240\", \"material\": \"S355J2\"}.",
            S(new JsonObject
            {
                ["handles"] = Handles(),
                ["properties"] = new JsonObject
                {
                    ["type"] = "object",
                    ["description"] = "Any of: material, coating, role, name, assembly, note, item_number, layer, sp_prefix, mp_prefix, sp_number, " +
                        "mp_number, is_main_part, explicit_quantity, user_attributes {\"1\": \"..\"}; " +
                        "beams: profile (+ section_type), rotation (deg), ref_axis, start [x,y,z], end [x,y,z]; " +
                        "plates: thickness, portioning; welds: thickness, weld_type, location; " +
                        "bolts/anchors: standard, grade, diameter, bolt_assembly, hole_tolerance, location, nx, ny, dx, dy, count, radius",
                },
            }, "handles", "properties")),
        W("transform_objects", "Mover/girar/espelhar",
            "Move, rotate or mirror objects (give exactly one of move / rotate / mirror). Include connected bolts/welds if they should follow.",
            S(new JsonObject
            {
                ["handles"] = Handles(),
                ["move"] = Point("Translation [dx, dy, dz] mm"),
                ["rotate"] = Obj("{\"angle\": degrees, \"axis\": [0,0,1], \"center\": [x,y,z]}"),
                ["mirror"] = Obj("{\"point\": [x,y,z], \"normal\": [1,0,0]} - mirror plane"),
            }, "handles")),
        W("copy_objects", "Copiar objetos",
            "Copy objects (uses Advance Steel's COPY, so joints, cuts and bolts on the copied parts come along). " +
            "Example: 5 frames at 6 m spacing -> displacement=[0,6000,0], count=5. Returns the created objects.",
            S(new JsonObject
            {
                ["handles"] = Handles(),
                ["displacement"] = Point("Offset of the first copy [dx, dy, dz] mm"),
                ["count"] = Int("Number of copies; copy i is placed at i x displacement", 1, 200, 1),
            }, "handles", "displacement"), timeout: 600),
        new ToolDef(SteelPrefix + "delete_objects", "Apagar objetos",
            "Delete objects (one undo step; the user can press U/Ctrl+Z in Advance Steel to restore). Confirm with the user first.",
            S(new JsonObject { ["handles"] = Handles() }, "handles"), ReadOnly: false, Destructive: true),
        W("add_beam_feature", "Encurtar ponta de viga",
            "Add a processing feature to a beam end (currently: shortening, optionally with cut angles). " +
            "Other cuts/copes/notches: use advsteel_run_csharp with BeamNotch / BeamMultiContourNotch.",
            S(new JsonObject
            {
                ["handle"] = Str(null),
                ["length"] = Num("Shortening length in mm (negative values lengthen)"),
                ["end"] = Enum(null, "start", "start", "end"),
                ["kind"] = Enum(null, "shorten", "shorten"),
                ["angle_y"] = Num("Cut angle about the section y axis (Advance Steel units)"),
                ["angle_z"] = Num("Cut angle about the section z axis (Advance Steel units)"),
            }, "handle", "length")),
        W("run_numbering", "Rodar numeração",
            "Run Advance Steel numbering (equal-part detection) with the current numbering settings, optionally overriding " +
            "start values/steps for this run only. Needed before BOMs, drawings and NC files.",
            S(new JsonObject
            {
                ["handles"] = StrArr("Only these objects (default: whole model)"),
                ["sp_start"] = Int("First single-part number"),
                ["sp_step"] = Int(null),
                ["mp_start"] = Int("First main-part (assembly) number"),
                ["mp_step"] = Int(null),
                ["reuse_numbers"] = Bool(null),
                ["single_parts"] = Bool("Number single parts (default: current settings)"),
                ["main_parts"] = Bool("Number main parts/assemblies (default: current settings)"),
            }), timeout: 1800),

        // ------------------------------------------------------------------ vista
        R("select_objects", "Selecionar na tela",
            "Select (highlight) objects in Advance Steel so the user sees them, optionally zooming to them.",
            S(new JsonObject { ["handles"] = Handles(), ["zoom"] = Bool(null, true) }, "handles")),
        R("set_view", "Mudar a vista",
            "Change the Advance Steel view: direction, zoom (model, objects or a box) and visual style. " +
            "Setting a direction or zoom_box without clip_to_box switches any section clipping off again.",
            S(new JsonObject
            {
                ["direction"] = ViewDirection(),
                ["zoom"] = Enum("extents = fit the whole model", "extents", "extents", "none"),
                ["zoom_handles"] = StrArr("Fit these objects instead of the whole model"),
                ["zoom_box"] = ZoomBox(),
                ["clip_to_box"] = ClipToBox(),
                ["visual_style"] = Enum(null, null, "2d_wireframe", "wireframe", "hidden", "realistic", "conceptual", "shaded", "shaded_edges", "xray"),
            })),
        R("capture_view", "Foto da vista",
            "Take a picture of the Advance Steel viewport exactly as the user sees it (including point cloud scans), " +
            "returned as an image. Optionally set the view direction / zoom / a clipped section first. " +
            "Scan measuring tip: a thin clip_to_box slice (e.g. 100 mm) seen from the side shows a wall's cross-section; " +
            "a horizontal slice seen from the top shows footprints. Image pixels are not exactly square, so calibrate " +
            "measurements against objects with known coordinates (e.g. existing lines).",
            S(new JsonObject
            {
                ["direction"] = ViewDirection(),
                ["zoom_handles"] = StrArr("Fit these objects before capturing"),
                ["zoom_box"] = ZoomBox(),
                ["clip_to_box"] = ClipToBox(),
                ["zoom_extents"] = Bool("Fit the whole model first (ignored when zoom_handles/zoom_box given)", false),
                ["width"] = Int("Image width; the height follows the Advance Steel window's aspect ratio", 200, 3840, 1280),
                ["height"] = Int(null, 200, 2160, 800),
                ["save_to"] = Str("Also save the PNG to this path"),
            })),
        W("send_command", "Enviar comando",
            "Send a command to the Advance Steel command line (runs asynchronously after this call returns). " +
            "Useful for UNDO, QSAVE, REGEN or Advance Steel commands without a dedicated tool. Avoid commands that open dialogs.",
            S(new JsonObject { ["command"] = Str("Command line input, e.g. \"_.ZOOM _E\", \"_.UNDO 1\", \"_.QSAVE\". Use underscore-prefixed English names.") }, "command")),

        // ------------------------------------------------------------------ folha de detalhe (prancha)
        R("read_sheet_view", "Ler vista da folha",
            "Read the detail views of the open DETAIL SHEET (the layout tab of a drawing created by Advance Steel), " +
            "without changing it. Lists the details (ASTXDETAIL handle and box in sheet coordinates); for one detail " +
            "(parameter detail, or the only one on the sheet) returns the part axes (axes_horizontal [y, x0, x1], " +
            "axes_vertical [x, y0, y1]), holes [x, y, r], texts and, with include_vertices, the exact outline vertices. " +
            "Use before advsteel_dimension_sheet: dimension points must be exact vertices or axis ends from here.",
            S(new JsonObject
            {
                ["detail"] = Str("Handle of the detail (ASTXDETAIL) to read; omit to list the details"),
                ["box"] = new JsonObject
                {
                    ["type"] = "array", ["items"] = new JsonObject { ["type"] = "number" }, ["minItems"] = 4, ["maxItems"] = 4,
                    ["description"] = "Only geometry inside [xmin, ymin, xmax, ymax] (sheet coordinates)",
                },
                ["include_vertices"] = Bool("Also return the part outline vertices (use with box on big views)", false),
                ["max_points"] = Int(null, 1, 20000, 2000),
            })),
        W("dimension_sheet", "Cotar vista da folha",
            "Add a NATIVE Advance Steel dimension (ASTXDIMLINE, follows the parts on detail update) to a view of the open " +
            "detail sheet, with Advance Steel's own 'Linear' dimension command, no mouse needed. 2 points = one dimension, " +
            "more points = a chain. Points are sheet coordinates and must be EXACT vertices or axis ends of the view " +
            "(get them from advsteel_read_sheet_view); 'pick' (default: first point) must lie on a line of the view. " +
            "Good practice: chains between part axes, overall dimension further out, dimension lines outside the parts. " +
            "Returns the created handles (empty = nothing created) and Advance Steel's warnings, e.g. points not " +
            "recognized (they may disappear when the details are updated). points and position are required unless only erasing.",
            S(new JsonObject
            {
                ["points"] = Points("Points to dimension [[x, y], ...] (sheet coordinates), at least 2"),
                ["position"] = Point("A point [x, y] the dimension line passes through"),
                ["direction"] = Enum("auto = vertical when the points spread more in y than in x", "auto", "auto", "horizontal", "vertical"),
                ["pick"] = Point("Point on a line of the view that selects it (default: the first point)"),
                ["pick_zoom"] = Num("Size of the temporary zoom around 'pick', sheet units (default 6)"),
                ["erase"] = StrArr("Handles of Advance Steel dimensions (ASTXDIMLINE only) to delete first, e.g. the broken_dimensions " +
                    "reported by advsteel_read_sheet_view. With erase and no points, only deletes."),
            }), timeout: 120),

        // ------------------------------------------------------------------ catálogo
        R("search_profiles", "Procurar perfis",
            "Search the Advance Steel profile catalogue. Returns section type, section name and the full profile string to " +
            "pass to advsteel_create_beam (profile=...).",
            S(new JsonObject
            {
                ["query"] = Str("Section name or part of it, e.g. \"HEA200\", \"IPE 3\", \"RHS 100\", \"L 50x5\", \"UPN\""),
                ["section_type"] = Str("Restrict to section types containing this text, e.g. \"DIN\" or \"EN 10365\""),
                ["limit"] = Int(null, 1, 500, 50),
            }, "query")),
        R("list_databases", "Listar bancos",
            "List the Advance Steel catalogue databases (AstorProfiles, AstorBase = materials/bolts/coatings, AstorRules, ...).",
            S()),
        R("db_query", "Consulta SQL no catálogo",
            "Read-only SQL query on an Advance Steel catalogue database (SQL Server LocalDB). Use it to look up materials, " +
            "bolt standards/grades/sets, coatings, profile dimensions or settings.",
            S(new JsonObject
            {
                ["sql"] = Str("One read-only SELECT statement (T-SQL), e.g. SELECT TABLE_NAME FROM INFORMATION_SCHEMA.TABLES ORDER BY 1"),
                ["database"] = Str("AstorProfiles, AstorBase, AstorSettings, AstorRules, AstorDetails, ... (default AstorProfiles)"),
                ["max_rows"] = Int(null, 1, 5000, 200),
            }, "sql")),

        // ------------------------------------------------------------------ API livre
        new ToolDef(SteelPrefix + "run_csharp", "Rodar C# no Advance Steel",
            "Run C# inside Advance Steel with the full .NET API, in one transaction (an exception rolls everything back). " +
            "Pre-imported: System, System.Linq, Autodesk.AdvanceSteel.{CADAccess, ConstructionTypes, DocumentManagement, " +
            "Geometry, Modelling, Profiles}; aliases AcApp, AcDb, AcGe, AcEd for AutoCAD (AS Point3d/Vector3d are the default). " +
            "ctx: Get(handle) -> FilerObject, All(\"beam\", ...) -> list, P(x,y,z), V(x,y,z), Profile(\"HEA200\"), Log(obj), Doc, Ed. " +
            "New objects: construct, then .WriteToDb(). Example: " +
            "var b = (Beam)ctx.Get(\"2A7F\"); b.Material = \"S355J2\"; return new { b.Handle, len = b.GetLength() }; " +
            "Check exact signatures with advsteel_api_help before writing scripts.",
            S(new JsonObject
            {
                ["code"] = Str("C# statements forming the body of `object Run(ScriptContext ctx)`; `return` a value to get it back as JSON"),
                ["dry_run"] = Bool("Run, report the result, then roll back every change", false),
                ["usings"] = StrArr("Extra namespaces, e.g. [\"Autodesk.AdvanceSteel.Services\"]"),
            }, "code"), ReadOnly: false, Destructive: true, TimeoutSeconds: 600),
        R("api_help", "Ajuda da API",
            "Show constructors, properties, methods or enum values of Advance Steel / AutoCAD .NET API types, " +
            "taken live from the installed Advance Steel. Use before advsteel_run_csharp.",
            S(new JsonObject
            {
                ["type"] = Str("Type name (\"StraightBeam\", \"Autodesk.AdvanceSteel.Modelling.Plate\") or a search term (\"Bolt\", \"Notch\")"),
                ["member"] = Str("Only members containing this text"),
            }, "type")),
        W("reload_plugin", "Recarregar Pasb.Steel",
            "Reload Pasb.Steel.dll (the modelling tools) after it was rebuilt (developer tool; no Advance Steel restart needed).",
            S()),
    };

    // ------------------------------------------------------------------ montagem de schemas

    private static ToolDef R(string name, string title, string description, JsonObject schema, int timeout = 600) =>
        new(SteelPrefix + name, title, description, schema, ReadOnly: true, Destructive: false, TimeoutSeconds: timeout);

    private static ToolDef W(string name, string title, string description, JsonObject schema, int timeout = 600) =>
        new(SteelPrefix + name, title, description, schema, ReadOnly: false, Destructive: false, TimeoutSeconds: timeout);

    /// <summary>Schema de objeto sem additionalProperties=false (o Pasb.Steel ignora campos que não usa).</summary>
    private static JsonObject S(JsonObject? properties = null, params string[] required)
    {
        var o = new JsonObject { ["type"] = "object", ["properties"] = properties ?? new JsonObject() };
        if (required.Length > 0) o["required"] = new JsonArray(required.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray());
        return o;
    }

    private static JsonObject Fastener(JsonObject p)
    {
        p["location"] = Enum(null, "site", "site", "shop", "site_drill");
        return p;
    }

    private static JsonObject Describe(JsonObject o, string? description)
    {
        if (description != null) o["description"] = description;
        return o;
    }

    private static JsonObject Str(string? d) => Describe(new JsonObject { ["type"] = "string" }, d);

    private static JsonObject Num(string? d) => Describe(new JsonObject { ["type"] = "number" }, d);

    private static JsonObject Bool(string? d, bool? def = null)
    {
        var o = Describe(new JsonObject { ["type"] = "boolean" }, d);
        if (def != null) o["default"] = def.Value;
        return o;
    }

    private static JsonObject Int(string? d, int? min = null, int? max = null, int? def = null)
    {
        var o = Describe(new JsonObject { ["type"] = "integer" }, d);
        if (min != null) o["minimum"] = min.Value;
        if (max != null) o["maximum"] = max.Value;
        if (def != null) o["default"] = def.Value;
        return o;
    }

    private static JsonObject Obj(string? d) => Describe(new JsonObject { ["type"] = "object" }, d);

    private static JsonObject Enum(string? d, string? def, params string[] values)
    {
        var o = Describe(new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray()) }, d);
        if (def != null) o["default"] = def;
        return o;
    }

    private static JsonObject StrArr(string? d, int? minItems = null)
    {
        var o = Describe(new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } }, d);
        if (minItems != null) o["minItems"] = minItems.Value;
        return o;
    }

    private static JsonObject Handles() => StrArr("Object handles, e.g. [\"2A7F\", \"2A80\"]", 1);

    private static JsonObject Point(string? d) => Describe(new JsonObject
    {
        ["type"] = "array", ["items"] = new JsonObject { ["type"] = "number" }, ["minItems"] = 2, ["maxItems"] = 3,
    }, d ?? "[x, y, z] in mm (world coordinates)");

    private static JsonObject Points(string? d) => Describe(new JsonObject
    {
        ["type"] = "array",
        ["items"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "number" }, ["minItems"] = 2, ["maxItems"] = 3 },
    }, d);

    private static JsonObject Vec(string? d) => new()
    {
        ["anyOf"] = new JsonArray(
            new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "number" }, ["minItems"] = 2, ["maxItems"] = 3 },
            new JsonObject { ["type"] = "string" }),
        ["description"] = (d ?? "Direction") + ". As [x, y, z] or an axis name: \"x\", \"-x\", \"y\", \"-y\", \"z\", \"-z\"",
    };

    private static JsonObject UserAttributes() => new()
    {
        ["type"] = "object",
        ["additionalProperties"] = new JsonObject { ["type"] = "string" },
        ["description"] = "User attributes 1-10, e.g. {\"1\": \"Pozicija A\", \"3\": \"Faza 2\"}",
    };

    private static JsonObject ViewDirection() =>
        Enum(null, null, "top", "bottom", "front", "back", "left", "right", "sw_iso", "se_iso", "ne_iso", "nw_iso");

    private static JsonObject ZoomBox() => Obj("Fit this world box: {\"min\": [x,y,z], \"max\": [x,y,z]} (mm)");

    private static JsonObject ClipToBox() => Bool("Show only what lies inside zoom_box along the view direction - a section, e.g. a thin slice through a point cloud scan to measure walls", false);
}
