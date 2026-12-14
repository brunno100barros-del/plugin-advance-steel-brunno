using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcDb = Autodesk.AutoCAD.DatabaseServices;
using AcDoc = Autodesk.AutoCAD.ApplicationServices.Document;
using AcEd = Autodesk.AutoCAD.EditorInput;
using AcGe = Autodesk.AutoCAD.Geometry;

namespace Pasb.Steel
{
    /// <summary>
    /// Folhas de detalhe (o .dwg de prancha gerado pelo Advance Steel): ler a geometria das vistas e criar cotas
    /// nativas (ASTXDIMLINE, a cota que acompanha a peça) com o comando "Linear" da faixa Legendas e cotas.
    ///
    /// Não há API .NET pública para criar a cota, então o comando roda com Editor.Command e pontos exatos:
    /// 1) "Selecionar um modo da vista": um ponto em cima de uma linha da vista (com zoom fechado nele);
    /// 2) primeiro e segundo ponto; 3) _H/_V quando preciso; 4) posição da linha de cota;
    /// 5) cada ponto extra entra na mesma cadeia; Enter fecha a cadeia e Enter de novo sai do comando.
    /// Coordenada digitada não "gruda" na peça: os pontos têm de ser vértices exatos (leia com read_sheet_view).
    /// </summary>
    internal static class SheetHandlers
    {
        public const string DimensionCommand = "_AstM16CommDetAddUCSLinearDim";
        private const string DimensionCommandName = "ASTORDETADDUCSLINEARDIM";
        private const string DetailClass = "ASTXDETAIL";
        private const string DimensionClass = "ASTXDIMLINE";
        private const double Eps = 1e-4;

        // ------------------------------------------------------------------ leitura

        /// <summary>
        /// Lista os detalhes e as cotas da folha aberta, SEM ler as linhas das vistas.
        /// A 0.18.0/0.18.1 explodiam o ASTXDETAIL para pegar eixos e vértices; isso derrubou o Advance Steel duas vezes
        /// (erro fatal no Explode nativo, também com todas as cotas íntegras), então a leitura de geometria foi retirada.
        /// </summary>
        public static JsonNode ReadSheetView(Params p)
        {
            AcDoc doc = As.Doc;
            AcDb.Database db = doc.Database;
            string onlyDetail = p.Str("detail");

            using AcDb.Transaction tr = db.TransactionManager.StartOpenCloseTransaction();
            AcDb.BlockTableRecord sheet = CurrentSheet(doc, tr, out string layout);
            List<DetailInfo> details = Details(tr, sheet);
            if (onlyDetail != null && !details.Any(d => string.Equals(d.Handle, onlyDetail, StringComparison.OrdinalIgnoreCase)))
                throw new McpException($"Detail '{onlyDetail}' not found on layout '{layout}'. Details: {string.Join(", ", details.Select(d => d.Handle))}.");

            var dims = new JsonArray();
            var broken = new List<string>();
            foreach (AcDb.ObjectId id in sheet)
            {
                if (id.ObjectClass.DxfName != DimensionClass || id.IsErased) continue;
                JsonArray box = null;
                try
                {
                    AcDb.Extents3d x = ((AcDb.Entity)tr.GetObject(id, AcDb.OpenMode.ForRead)).GeometricExtents;
                    if (Finite(x.MinPoint) && Finite(x.MaxPoint) && x.MaxPoint.X >= x.MinPoint.X && x.MaxPoint.Y >= x.MinPoint.Y)
                        box = new JsonArray(Geo.R(x.MinPoint.X), Geo.R(x.MinPoint.Y), Geo.R(x.MaxPoint.X), Geo.R(x.MaxPoint.Y));
                }
                catch (Exception) { }
                if (box == null) broken.Add(id.Handle.ToString());
                else dims.Add(new JsonObject { ["handle"] = id.Handle.ToString(), ["box"] = box });
            }

            var result = new JsonObject
            {
                ["layout"] = layout,
                ["details"] = Json.Array(details
                    .Where(d => onlyDetail == null || string.Equals(d.Handle, onlyDetail, StringComparison.OrdinalIgnoreCase))
                    .Select(d => (JsonNode)new JsonObject
                    {
                        ["handle"] = d.Handle,
                        ["box"] = new JsonArray(Geo.R(d.Min.X), Geo.R(d.Min.Y), Geo.R(d.Max.X), Geo.R(d.Max.Y)),
                    })),
                ["dimensions"] = dims,
                ["note"] = "Geometry of the views (axes, vertices) is no longer read: exploding the detail crashed Advance Steel. " +
                           "Dimension points must come from elsewhere (known sheet coordinates).",
            };
            if (broken.Count > 0) result["broken_dimensions"] = Json.Strings(broken);
            return result;
        }

        // ------------------------------------------------------------------ cota

        /// <summary>Roda o comando de cota linear do Advance Steel; precisa do contexto de comando.</summary>
        public static JsonNode DimensionSheet(Params p)
        {
            if (AcApp.DocumentManager.IsApplicationContext)
                throw new McpException("dimension_sheet must run in command context (internal error).");

            List<string> erased = p.Has("erase") ? EraseDimensions(As.Doc.Database, p.StrList("erase")) : new List<string>();
            if (!p.Has("points"))
            {
                if (erased.Count == 0 && !p.Has("erase"))
                    throw new McpException("Missing 'points': expected [[x, y], ...] (sheet coordinates), at least 2.");
                return new JsonObject { ["ok"] = true, ["erased"] = Json.Strings(erased), ["created"] = new JsonArray() };
            }

            List<AcGe.Point3d> points = p.Points("points").Select(v => new AcGe.Point3d(v.x, v.y, 0)).ToList();
            if (points.Count < 2) throw new McpException("'points' needs at least 2 points [[x, y], ...] (sheet coordinates).");
            var position = ToAc(p.Point("position"));
            var pick = p.PointOpt("pick") is { } pk ? ToAc(pk) : points[0];
            string direction = (p.Str("direction") ?? "auto").Trim().ToLowerInvariant();
            if (direction is not ("auto" or "horizontal" or "vertical"))
                throw new McpException("direction must be auto, horizontal or vertical.");

            AcDoc doc = As.Doc;
            AcDb.Database db = doc.Database;
            AcEd.Editor ed = doc.Editor;
            if (Convert.ToInt32(AcApp.GetSystemVariable("TILEMODE")) != 0)
                throw new McpException("Open the detail sheet (a layout tab with the Advance Steel views) before dimensioning.");
            if (Convert.ToInt32(AcApp.GetSystemVariable("CVPORT")) != 1) ed.SwitchToPaperSpace();
            string busy = Convert.ToString(AcApp.GetSystemVariable("CMDNAMES"));
            if (!string.IsNullOrEmpty(busy) && busy.Contains(DimensionCommandName, StringComparison.OrdinalIgnoreCase))
                throw new McpException("The dimension command is already running in Advance Steel; press Esc there and try again.");

            string keyword = DirectionKeyword(direction, points);
            HashSet<string> before = DimensionHandles(db);

            AcGe.Matrix3d toUcs = ed.CurrentUserCoordinateSystem.Inverse();
            object U(AcGe.Point3d pt) => pt.TransformBy(toUcs);
            // O Advance Steel só reconhece os pontos que estão visíveis na tela durante o comando: os outros são aceitos,
            // mas somem no "Atualizar detalhes" (aviso "Nem todos os pontos foram reconhecidos"). Mas o clique que escolhe
            // a vista precisa de zoom fechado, senão pega outra linha ("Seleção inválida"). Por isso: zoom fechado no pick,
            // clique, e logo em seguida um ZOOM transparente que mostra todos os pontos e a linha de cota.
            List<AcGe.Point3d> all = points.Append(position).ToList();
            double minX = all.Min(q => q.X), maxX = all.Max(q => q.X), minY = all.Min(q => q.Y), maxY = all.Max(q => q.Y);
            double margin = Math.Max(10, 0.1 * Math.Max(maxX - minX, maxY - minY));
            var args = new List<object>
            {
                DimensionCommand, U(pick),
                "'_.ZOOM", "_W", U(new AcGe.Point3d(minX - margin, minY - margin, 0)), U(new AcGe.Point3d(maxX + margin, maxY + margin, 0)),
                U(points[0]), U(points[1]),
            };
            if (keyword != null) args.Add(keyword);
            args.Add(U(position));
            args.AddRange(points.Skip(2).Select(U));
            // Enter fecha a cadeia; Enter no "Selecionar um modo da vista" sai do comando; o terceiro é folga
            // para o comando nunca ficar esperando o usuário (Editor.Command bloqueia se faltar entrada).
            args.AddRange(new object[] { "", "", "" });

            object osmode = AcApp.GetSystemVariable("OSMODE");
            AcDb.ViewTableRecord savedView = ed.GetCurrentView();
            try
            {
                AcApp.SetSystemVariable("OSMODE", (short)0);
                ZoomAround(ed, pick, p.Num("pick_zoom", 6));
                ed.Command(args.ToArray());
            }
            finally
            {
                AcApp.SetSystemVariable("OSMODE", osmode);
                try { ed.SetCurrentView(savedView); } catch (Exception) { }
                savedView.Dispose();
            }

            List<string> created = DimensionHandles(db).Where(h => !before.Contains(h)).ToList();
            List<string> messages = CommandMessages();

            // Clique que não escolheu a vista: o comando repete "Selecionar um modo da vista" e consome os pontos seguintes
            // como novas tentativas, então a cota que sair fica com os pontos trocados. Nesse caso ela é apagada.
            int selectPrompts = messages.TakeWhile(m => !m.Contains("primeiro ponto", StringComparison.OrdinalIgnoreCase)
                                                     && !m.Contains("first point", StringComparison.OrdinalIgnoreCase))
                                        .Count(m => m.Contains("modo da vista", StringComparison.OrdinalIgnoreCase)
                                                 || m.Contains("view mode", StringComparison.OrdinalIgnoreCase));
            // Um clique que falha nem sempre repete o pedido: o comando pode usar o 1º ponto como clique e tudo anda uma
            // posição (aí aparecem "Ponto inválido", "Seleção inválida" ou "Ponto ou opção necessário" na linha de comando).
            bool inputRejected = messages.Any(m => m.Contains("inválid", StringComparison.OrdinalIgnoreCase)
                                                || m.Contains("invalid", StringComparison.OrdinalIgnoreCase)
                                                || m.Contains("necessário", StringComparison.OrdinalIgnoreCase)
                                                || m.Contains("required", StringComparison.OrdinalIgnoreCase));
            if (selectPrompts > 1 || inputRejected)
            {
                if (created.Count > 0) EraseDimensions(db, created);
                return new JsonObject
                {
                    ["ok"] = false,
                    ["created"] = new JsonArray(),
                    ["erased"] = Json.Strings(erased),
                    ["hint"] = "The 'pick' click did not select the view on the first try, so Advance Steel took the next points as new " +
                               "selection attempts; anything it created was erased. Pass a 'pick' on a part OUTLINE line away from " +
                               "crossings and axes (e.g. the edge of a chord), then try again.",
                    ["command_lines"] = Json.Strings(messages),
                };
            }
            var result = new JsonObject
            {
                ["created"] = Json.Strings(created),
                ["points"] = points.Count,
                ["direction"] = keyword switch { "_H" => "horizontal", "_V" => "vertical", _ => "from points" },
            };
            if (erased.Count > 0) result["erased"] = Json.Strings(erased);
            List<string> warnings = messages.Where(m => m.StartsWith("Erro", StringComparison.OrdinalIgnoreCase)
                                                     || m.StartsWith("Error", StringComparison.OrdinalIgnoreCase)
                                                     || m.Contains("reconhecid", StringComparison.OrdinalIgnoreCase)
                                                     || m.Contains("recogni", StringComparison.OrdinalIgnoreCase)).ToList();
            if (warnings.Count > 0) result["warnings"] = Json.Strings(warnings);
            if (created.Count == 0)
            {
                result["ok"] = false;
                result["hint"] = "No dimension was created. 'pick' must lie on a line of a part of the detail view (not where several " +
                                 "lines meet; '*Seleção inválida*' = the click did not select the view) and every point must be an exact " +
                                 "vertex or axis end of the view (a point in the middle of a line or a bounding-box corner of a channel " +
                                 "is not accepted).";
                result["command_lines"] = Json.Strings(messages);
            }
            else result["ok"] = true;
            return result;
        }

        private static string DirectionKeyword(string direction, List<AcGe.Point3d> pts)
        {
            bool sameX = pts.All(q => Math.Abs(q.X - pts[0].X) < Eps);
            bool sameY = pts.All(q => Math.Abs(q.Y - pts[0].Y) < Eps);
            if (direction == "auto")
            {
                double dx = pts.Max(q => q.X) - pts.Min(q => q.X), dy = pts.Max(q => q.Y) - pts.Min(q => q.Y);
                direction = dy > dx ? "vertical" : "horizontal";
            }
            // Com todos os pontos alinhados na direção pedida o comando já mede certo; passar _V/_H nesse caso falha.
            if (direction == "vertical") return sameX ? null : "_V";
            return sameY ? null : "_H";
        }

        /// <summary>Zoom fechado no ponto: o comando escolhe a vista pelo que está sob o "clique".</summary>
        private static void ZoomAround(AcEd.Editor ed, AcGe.Point3d center, double size)
        {
            double h = Math.Max(size, 0.5) / 2;
            ViewHandlers.ZoomWindow(ed, new AcGe.Point3d(center.X - h, center.Y - h, 0), new AcGe.Point3d(center.X + h, center.Y + h, 0), 1.0);
        }

        private static List<string> CommandMessages()
        {
            List<string> lines;
            try { lines = Autodesk.AutoCAD.Internal.Utils.GetLastCommandLines(40, true)?.ToList() ?? new List<string>(); }
            catch (Exception) { return new List<string>(); }
            // A lista vem da mais nova para a mais velha: corta no início do nosso comando.
            int start = lines.FindIndex(l => l.Contains(DimensionCommand, StringComparison.OrdinalIgnoreCase)
                                          || l.Contains(DimensionCommandName, StringComparison.OrdinalIgnoreCase));
            if (start >= 0) lines = lines.Take(start + 1).ToList();
            lines.Reverse();
            return lines.Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        }

        // ------------------------------------------------------------------ apoio

        private sealed record DetailInfo(AcDb.ObjectId Id, string Handle, AcGe.Point3d Min, AcGe.Point3d Max);

        private static AcDb.BlockTableRecord CurrentSheet(AcDoc doc, AcDb.Transaction tr, out string layout)
        {
            if (Convert.ToInt32(AcApp.GetSystemVariable("TILEMODE")) != 0)
                throw new McpException("Open the detail sheet (a layout tab with the Advance Steel views); the Model tab is active.");
            layout = AcDb.LayoutManager.Current.CurrentLayout;
            AcDb.ObjectId layoutId = AcDb.LayoutManager.Current.GetLayoutId(layout);
            var lay = (AcDb.Layout)tr.GetObject(layoutId, AcDb.OpenMode.ForRead);
            return (AcDb.BlockTableRecord)tr.GetObject(lay.BlockTableRecordId, AcDb.OpenMode.ForRead);
        }

        private static List<DetailInfo> Details(AcDb.Transaction tr, AcDb.BlockTableRecord sheet)
        {
            var list = new List<DetailInfo>();
            foreach (AcDb.ObjectId id in sheet)
            {
                if (id.ObjectClass.DxfName != DetailClass) continue;
                var e = (AcDb.Entity)tr.GetObject(id, AcDb.OpenMode.ForRead);
                AcDb.Extents3d x;
                try { x = e.GeometricExtents; } catch (Exception) { continue; }
                list.Add(new DetailInfo(id, id.Handle.ToString(), x.MinPoint, x.MaxPoint));
            }
            return list;
        }

        private static bool Finite(AcGe.Point3d p) => double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z);

        /// <summary>Apaga cotas do Advance Steel (só ASTXDIMLINE) pelos handles.</summary>
        private static List<string> EraseDimensions(AcDb.Database db, List<string> handles)
        {
            var erased = new List<string>();
            using AcDb.Transaction tr = db.TransactionManager.StartTransaction();
            foreach (string h in handles)
            {
                AcDb.ObjectId id;
                try { id = db.GetObjectId(false, new AcDb.Handle(Convert.ToInt64(h, 16)), 0); }
                catch (Exception) { throw new McpException($"erase: handle '{h}' not found."); }
                if (id.IsNull || id.IsErased) continue;
                if (id.ObjectClass.DxfName != DimensionClass)
                    throw new McpException($"erase: '{h}' is a {id.ObjectClass.DxfName}, not an Advance Steel dimension (ASTXDIMLINE); nothing was erased.");
                tr.GetObject(id, AcDb.OpenMode.ForWrite).Erase();
                erased.Add(id.Handle.ToString());
            }
            tr.Commit();
            return erased;
        }

        private static HashSet<string> DimensionHandles(AcDb.Database db)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using AcDb.Transaction tr = db.TransactionManager.StartOpenCloseTransaction();
            var layouts = (AcDb.DBDictionary)tr.GetObject(db.LayoutDictionaryId, AcDb.OpenMode.ForRead);
            foreach (AcDb.DBDictionaryEntry entry in layouts)
            {
                var lay = (AcDb.Layout)tr.GetObject(entry.Value, AcDb.OpenMode.ForRead);
                var space = (AcDb.BlockTableRecord)tr.GetObject(lay.BlockTableRecordId, AcDb.OpenMode.ForRead);
                foreach (AcDb.ObjectId id in space)
                    if (id.ObjectClass.DxfName == DimensionClass) set.Add(id.Handle.ToString());
            }
            return set;
        }


        private static AcGe.Point3d ToAc(Autodesk.AdvanceSteel.Geometry.Point3d p) => new(p.x, p.y, 0);
    }
}
