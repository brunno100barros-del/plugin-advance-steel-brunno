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

        public static JsonNode ReadSheetView(Params p)
        {
            AcDoc doc = As.Doc;
            AcDb.Database db = doc.Database;
            string onlyDetail = p.Str("detail");
            bool vertices = p.Bool("include_vertices", false);
            int maxPoints = Math.Clamp(p.Int("max_points", 2000), 1, 20000);
            double[] box = Box(p);

            using AcDb.Transaction tr = db.TransactionManager.StartOpenCloseTransaction();
            AcDb.BlockTableRecord sheet = CurrentSheet(doc, tr, out string layout);
            List<DetailInfo> details = Details(tr, sheet);
            var result = new JsonObject
            {
                ["layout"] = layout,
                ["details"] = Json.Array(details.Select(d => (JsonNode)new JsonObject
                {
                    ["handle"] = d.Handle,
                    ["box"] = new JsonArray(Geo.R(d.Min.X), Geo.R(d.Min.Y), Geo.R(d.Max.X), Geo.R(d.Max.Y)),
                })),
                ["dimensions_on_sheet"] = sheet.Cast<AcDb.ObjectId>().Count(id => id.ObjectClass.DxfName == DimensionClass),
            };
            // Cota do Advance Steel que perdeu os pontos (ex.: depois de "Atualizar detalhes") fica sem geometria;
            // explodir o detalhe com ela dentro derrubou o Advance Steel (erro fatal, 0.18.0). Nunca explode nesse caso.
            List<string> broken = BrokenDimensions(tr, sheet);
            if (broken.Count > 0) result["broken_dimensions"] = Json.Strings(broken);

            IEnumerable<DetailInfo> chosen = onlyDetail != null
                ? details.Where(d => string.Equals(d.Handle, onlyDetail, StringComparison.OrdinalIgnoreCase))
                : details.Count == 1 ? details : Enumerable.Empty<DetailInfo>();
            if (onlyDetail != null && !chosen.Any())
                throw new McpException($"Detail '{onlyDetail}' not found on layout '{layout}'. Details: {string.Join(", ", details.Select(d => d.Handle))}.");
            if (!chosen.Any())
            {
                result["hint"] = "Several details on this sheet: call again with detail=<handle> to get its geometry.";
                return result;
            }

            if (broken.Count > 0)
                throw new McpException(
                    $"The sheet has {broken.Count} Advance Steel dimension(s) without geometry (they lost their points, e.g. after " +
                    $"'Update details'): {string.Join(", ", broken)}. Reading the view geometry with them on the sheet can crash " +
                    "Advance Steel, so nothing was read. Ask the user to delete them (select and Delete) or erase them with " +
                    "advsteel_dimension_sheet erase=[...], then read again.");
            if (chosen.Any(d => !Sane(d)))
                throw new McpException("The detail box looks invalid (detail being updated?). Ask the user to finish 'Update details', then read again.");

            var views = new JsonArray();
            foreach (DetailInfo d in chosen) views.Add(Geometry(tr, d, box, vertices, maxPoints));
            result["geometry"] = views;
            return result;
        }

        private static JsonObject Geometry(AcDb.Transaction tr, DetailInfo d, double[] box, bool vertices, int maxPoints)
        {
            var hAxes = new SortedSet<(double y, double x0, double x1)>();
            var vAxes = new SortedSet<(double x, double y0, double y1)>();
            var inclined = new SortedSet<(double, double, double, double)>();
            var points = new SortedSet<(double x, double y)>();
            var holes = new SortedSet<(double x, double y, double r)>();
            var texts = new List<string>();
            int outlines = 0, hidden = 0;

            var entity = (AcDb.Entity)tr.GetObject(d.Id, AcDb.OpenMode.ForRead);
            var parts = new AcDb.DBObjectCollection();
            entity.Explode(parts);
            try
            {
                foreach (AcDb.DBObject o in parts)
                {
                    if (o is AcDb.Entity e && e.Layer.StartsWith("AS_DIM", StringComparison.OrdinalIgnoreCase)) continue;
                    switch (o)
                    {
                        case AcDb.Line l:
                        {
                            AcGe.Point3d a = l.StartPoint, b = l.EndPoint;
                            if (!Inside(box, a) && !Inside(box, b)) break;
                            string kind = LineKind(l.Linetype);
                            if (kind == "hidden") { hidden++; break; }
                            if (kind == "axis")
                            {
                                if (Math.Abs(a.Y - b.Y) < Eps) hAxes.Add((R4(a.Y), R4(Math.Min(a.X, b.X)), R4(Math.Max(a.X, b.X))));
                                else if (Math.Abs(a.X - b.X) < Eps) vAxes.Add((R4(a.X), R4(Math.Min(a.Y, b.Y)), R4(Math.Max(a.Y, b.Y))));
                                else inclined.Add((R4(a.X), R4(a.Y), R4(b.X), R4(b.Y)));
                                break;
                            }
                            outlines++;
                            if (vertices)
                            {
                                if (Inside(box, a)) points.Add((R4(a.X), R4(a.Y)));
                                if (Inside(box, b)) points.Add((R4(b.X), R4(b.Y)));
                            }
                            break;
                        }
                        case AcDb.Circle c when Inside(box, c.Center):
                            holes.Add((R4(c.Center.X), R4(c.Center.Y), R4(c.Radius)));
                            break;
                        case AcDb.DBText t when !string.IsNullOrWhiteSpace(t.TextString):
                            texts.Add(t.TextString.Trim());
                            break;
                    }
                }
            }
            finally
            {
                foreach (AcDb.DBObject o in parts) o.Dispose();
            }

            var g = new JsonObject
            {
                ["detail"] = d.Handle,
                ["box"] = new JsonArray(Geo.R(d.Min.X), Geo.R(d.Min.Y), Geo.R(d.Max.X), Geo.R(d.Max.Y)),
                ["texts"] = Json.Strings(texts.Distinct()),
                ["axes_horizontal"] = Json.Array(hAxes.Select(a => (JsonNode)new JsonArray(a.y, a.x0, a.x1))),
                ["axes_vertical"] = Json.Array(vAxes.Select(a => (JsonNode)new JsonArray(a.x, a.y0, a.y1))),
                ["axes_inclined"] = Json.Array(inclined.Select(a => (JsonNode)new JsonArray(a.Item1, a.Item2, a.Item3, a.Item4))),
                ["holes"] = Json.Array(holes.Select(h => (JsonNode)new JsonArray(h.x, h.y, h.r))),
                ["outline_lines"] = outlines,
                ["hidden_lines"] = hidden,
                ["note"] = "Sheet coordinates (paper units). axes_horizontal = [y, x_start, x_end], axes_vertical = [x, y_start, y_end]: " +
                           "the part axes (system lines); their ends are good dimension points. Pass box=[xmin,ymin,xmax,ymax] and " +
                           "include_vertices=true to get the part outline vertices of a region.",
            };
            if (vertices)
            {
                g["vertices_total"] = points.Count;
                g["vertices"] = Json.Array(points.Take(maxPoints).Select(v => (JsonNode)new JsonArray(v.x, v.y)));
                if (points.Count > maxPoints) g["vertices_truncated"] = true;
            }
            return g;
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
            var args = new List<object> { DimensionCommand, U(pick), U(points[0]), U(points[1]) };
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
                result["hint"] = "No dimension was created. 'pick' must lie on a line of the detail view and every point must be an exact " +
                                 "vertex or axis end of the view (read them with read_sheet_view; a point in the middle of a line is not accepted).";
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

        /// <summary>Cotas do Advance Steel sem geometria válida (perderam os pontos).</summary>
        private static List<string> BrokenDimensions(AcDb.Transaction tr, AcDb.BlockTableRecord sheet)
        {
            var broken = new List<string>();
            foreach (AcDb.ObjectId id in sheet)
            {
                if (id.ObjectClass.DxfName != DimensionClass || id.IsErased) continue;
                bool ok;
                try
                {
                    AcDb.Extents3d x = ((AcDb.Entity)tr.GetObject(id, AcDb.OpenMode.ForRead)).GeometricExtents;
                    ok = Finite(x.MinPoint) && Finite(x.MaxPoint) && x.MaxPoint.X >= x.MinPoint.X && x.MaxPoint.Y >= x.MinPoint.Y;
                }
                catch (Exception) { ok = false; }
                if (!ok) broken.Add(id.Handle.ToString());
            }
            return broken;
        }

        private static bool Finite(AcGe.Point3d p) => double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z);

        private static bool Sane(DetailInfo d) =>
            Finite(d.Min) && Finite(d.Max) && d.Max.X > d.Min.X && d.Max.Y > d.Min.Y && d.Max.X - d.Min.X < 1e6 && d.Max.Y - d.Min.Y < 1e6;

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

        /// <summary>axis = linha de eixo (traço-ponto), hidden = oculta (tracejada), outline = contorno.</summary>
        internal static string LineKind(string linetype)
        {
            string lt = (linetype ?? "").ToUpperInvariant();
            if (lt.Contains("ISO04") || lt.Contains("ISO08") || lt.Contains("ISO09") || lt.Contains("ISO10") || lt.Contains("ISO12")
                || lt.Contains("CENTER") || lt.Contains("DASHDOT") || lt.Contains("PHANTOM") || lt.Contains("EIXO")) return "axis";
            if (lt.Contains("ISO02") || lt.Contains("ISO03") || lt.Contains("HIDDEN") || lt.Contains("DASHED") || lt.Contains("OCULT"))
                return "hidden";
            return "outline";
        }

        private static double[] Box(Params p)
        {
            if (p.Node("box") is not JsonArray a) return null;
            if (a.Count != 4) throw new McpException("box must be [xmin, ymin, xmax, ymax] (sheet coordinates).");
            double[] v = a.Select(n => n.GetValue<double>()).ToArray();
            return new[] { Math.Min(v[0], v[2]), Math.Min(v[1], v[3]), Math.Max(v[0], v[2]), Math.Max(v[1], v[3]) };
        }

        private static bool Inside(double[] box, AcGe.Point3d pt) =>
            box == null || (pt.X >= box[0] - Eps && pt.X <= box[2] + Eps && pt.Y >= box[1] - Eps && pt.Y <= box[3] + Eps);

        private static double R4(double d) => Math.Round(d, 4, MidpointRounding.AwayFromZero);

        private static AcGe.Point3d ToAc(Autodesk.AdvanceSteel.Geometry.Point3d p) => new(p.x, p.y, 0);
    }
}
