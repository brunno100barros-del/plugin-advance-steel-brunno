using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Autodesk.AdvanceSteel.CADAccess;
using Autodesk.AdvanceSteel.ConstructionTypes;
using Autodesk.AdvanceSteel.Modelling;
using Autodesk.AdvanceSteel.Services;
using Autodesk.AdvanceSteel.Utils;
using AcDoc = Autodesk.AutoCAD.ApplicationServices.Document;
using AcEd = Autodesk.AutoCAD.EditorInput;
using AcId = Autodesk.AutoCAD.DatabaseServices.ObjectId;

namespace Pasb.Steel
{
    internal static class QueryHandlers
    {
        public static JsonNode Status(Params p)
        {
            AcDoc doc = As.Doc;
            var j = new JsonObject();
            Json.Try(j, "advance_steel", () => VersionInformation.GetMajorVersion() + "." + VersionInformation.GetMinorVersion());
            j["drawing"] = doc.Name;
            Json.Try(j, "saved_to_disk", () => doc.IsNamedDrawing);
            Json.Try(j, "units", () => doc.Database.Insunits.ToString());
            var counts = new JsonObject();
            foreach (IGrouping<string, FilerObject> g in Objects.All(Objects.AllCategories).GroupBy(Objects.Category).OrderBy(g => g.Key))
                counts[g.Key] = g.Count();
            j["object_counts"] = counts;
            Json.Try(j, "selected_objects", () => SelectedCadIds(doc).Length);
            Json.Try(j, "numbering_status", () => KernelServices.IsNumberingUpToDate());
            j["core_version"] = typeof(Entry).Assembly.GetName().Version?.ToString();
            return j;
        }

        public static JsonNode ListObjects(Params p)
        {
            List<string> categories = p.Has("types") ? Objects.NormalizeCategories(p.StrList("types")) : Objects.Physical.ToList();
            int limit = Math.Clamp(p.Int("limit", 200), 1, 5000);
            int offset = Math.Max(0, p.Int("offset", 0));
            bool detailed = p.Bool("detailed", false);

            var items = new JsonArray();
            int total = 0;
            foreach (FilerObject o in Objects.All(categories))
            {
                if (!PassesFilters(o, p)) continue;
                total++;
                if (total > offset && items.Count < limit)
                    items.Add(detailed ? Objects.Details(o) : Objects.Summary(o));
            }
            return new JsonObject
            {
                ["total"] = total,
                ["returned"] = items.Count,
                ["offset"] = offset,
                ["more"] = total > offset + items.Count,
                ["objects"] = items,
            };
        }

        private static bool PassesFilters(FilerObject o, Params p)
        {
            if (p.Has("layer") && !Objects.Matches(SafeGet(() => o.Layer), p.Str("layer"))) return false;
            if (p.Has("role") && !(o is ConstructionElement ce && Objects.Matches(SafeGet(() => ce.Role), p.Str("role")))) return false;
            if (o is AtomicElement ae)
            {
                if (p.Has("material") && !Objects.Matches(SafeGet(() => ae.Material), p.Str("material"))) return false;
                if (p.Has("assembly") && !Objects.Matches(SafeGet(() => ae.Assembly), p.Str("assembly"))) return false;
                if (p.Has("name") && !Objects.Matches(SafeGet(() => ae.Denotation), p.Str("name"))) return false;
                if (p.Has("part_number") &&
                    !Objects.Matches(SafeGet(() => ae.GetSinglePartPositionNumber() + " " + ae.GetMainPartPositionNumber()), p.Str("part_number")))
                    return false;
            }
            else if (p.Has("material") || p.Has("assembly") || p.Has("name") || p.Has("part_number")) return false;

            if (p.Has("profile"))
            {
                string profile = o switch
                {
                    Beam b => SafeGet(() => b.ProfSectionType + " " + b.ProfSectionName),
                    PlateBase pl => SafeGet(() => "PL " + pl.Thickness.ToString(CultureInfo.InvariantCulture)),
                    _ => null,
                };
                if (!Objects.Matches(profile, p.Str("profile"))) return false;
            }
            return true;
        }

        private static string SafeGet(Func<string> f)
        {
            try { return f(); } catch (Exception) { return null; }
        }

        public static JsonNode GetObjects(Params p)
        {
            List<string> handles = p.Has("handles") ? p.StrList("handles") : new List<string> { p.RequireStr("handle") };
            var items = new JsonArray();
            foreach (string h in handles)
            {
                try { items.Add(Objects.Details(Objects.Get(h))); }
                catch (McpException ex) { items.Add(new JsonObject { ["handle"] = h, ["error"] = ex.Message }); }
            }
            return new JsonObject { ["objects"] = items };
        }

        internal static AcId[] SelectedCadIds(AcDoc doc)
        {
            AcEd.PromptSelectionResult result = doc.Editor.SelectImplied();
            return result.Status == AcEd.PromptStatus.OK && result.Value != null ? result.Value.GetObjectIds() : Array.Empty<AcId>();
        }

        /// <summary>Handle, tipo DXF, layer e caixa (mm) de uma entidade AutoCAD que não é peça do Advance Steel (ex.: sólido de arquitetura).</summary>
        static JsonObject CadEntitySummary(AcId id)
        {
            var j = new JsonObject { ["handle"] = id.Handle.ToString(), ["dxf"] = id.ObjectClass?.DxfName };
            try
            {
                using var tr = id.Database.TransactionManager.StartOpenCloseTransaction();
                if (tr.GetObject(id, Autodesk.AutoCAD.DatabaseServices.OpenMode.ForRead) is Autodesk.AutoCAD.DatabaseServices.Entity e)
                {
                    j["layer"] = e.Layer;
                    Autodesk.AutoCAD.DatabaseServices.Extents3d x = e.GeometricExtents;
                    j["extents"] = new JsonObject
                    {
                        ["min"] = new JsonArray(Math.Round(x.MinPoint.X, 1), Math.Round(x.MinPoint.Y, 1), Math.Round(x.MinPoint.Z, 1)),
                        ["max"] = new JsonArray(Math.Round(x.MaxPoint.X, 1), Math.Round(x.MaxPoint.Y, 1), Math.Round(x.MaxPoint.Z, 1)),
                    };
                }
                tr.Commit();
            }
            catch (Exception ex) { j["error"] = ex.Message; }
            return j;
        }

        public static JsonNode GetSelection(Params p)
        {
            bool detailed = p.Bool("detailed", true);
            var items = new JsonArray();
            var cad = new JsonArray();
            AcId[] ids = SelectedCadIds(As.Doc);
            foreach (AcId id in ids)
            {
                FilerObject o = Objects.FromCad(id);
                if (o == null) { cad.Add(CadEntitySummary(id)); continue; }
                items.Add(detailed ? Objects.Details(o) : Objects.Summary(o));
            }
            // Ler a seleção pelo SelectImplied a esvazia: devolve-se a mesma seleção à tela.
            if (ids.Length > 0) { try { As.Doc.Editor.SetImpliedSelection(ids); } catch { } }
            return new JsonObject
            {
                ["count"] = items.Count,
                ["other_autocad_entities"] = cad.Count,
                ["autocad_entities"] = cad,
                ["objects"] = items,
                ["hint"] = items.Count == 0 ? "Nothing selected. Ask the user to select objects in Advance Steel (no command running), then call this again." : null,
            };
        }

        public static JsonNode ModelSummary(Params p)
        {
            var counts = new Dictionary<string, int>();
            var beams = new Dictionary<string, (int n, double len, double kg)>();
            var plates = new Dictionary<string, (int n, double area, double kg)>();
            var bolts = new Dictionary<string, int>();
            double totalKg = 0;

            foreach (FilerObject o in Objects.All(Objects.Physical))
            {
                string cat = Objects.Category(o);
                counts[cat] = counts.GetValueOrDefault(cat) + 1;
                try
                {
                    switch (o)
                    {
                        case Beam b:
                        {
                            string key = $"{b.ProfSectionName} | {b.Material}";
                            double kg = Objects.Kg(b.GetWeight(1));
                            var e = beams.GetValueOrDefault(key);
                            beams[key] = (e.n + 1, e.len + b.GetLength(), e.kg + kg);
                            totalKg += kg;
                            break;
                        }
                        case PlateBase pl:
                        {
                            string key = $"PL {pl.Thickness.ToString("0.#", CultureInfo.InvariantCulture)} | {pl.Material}";
                            double kg = Objects.Kg(pl.GetWeight());
                            var e = plates.GetValueOrDefault(key);
                            plates[key] = (e.n + 1, e.area + pl.GetArea(), e.kg + kg);
                            totalKg += kg;
                            break;
                        }
                        case ScrewBoltPattern s:
                        {
                            string key = $"{Objects.Category(o)}: {s.Standard} {s.Grade} M{s.ScrewDiameter:0.#}x{s.ScrewLength:0} ({s.BoltAssembly})";
                            bolts[key] = bolts.GetValueOrDefault(key) + s.NumberOfScrews;
                            break;
                        }
                    }
                }
                catch (Exception) { }
            }

            return new JsonObject
            {
                ["counts"] = ToJson(counts.OrderBy(kv => kv.Key).Select(kv => (kv.Key, (JsonNode)kv.Value))),
                ["total_steel_weight_kg"] = Geo.R(totalKg, 1),
                ["beams_by_profile"] = Json.Array(beams.OrderBy(kv => kv.Key).Select(kv => (JsonNode)new JsonObject
                {
                    ["profile_material"] = kv.Key, ["count"] = kv.Value.n,
                    ["total_length_m"] = Geo.R(kv.Value.len / 1000, 2), ["total_weight_kg"] = Geo.R(kv.Value.kg, 1),
                })),
                ["plates_by_thickness"] = Json.Array(plates.OrderBy(kv => kv.Key).Select(kv => (JsonNode)new JsonObject
                {
                    ["plate_material"] = kv.Key, ["count"] = kv.Value.n,
                    ["total_area_m2"] = Geo.R(kv.Value.area / 1e6, 2), ["total_weight_kg"] = Geo.R(kv.Value.kg, 1),
                })),
                ["fasteners"] = ToJson(bolts.OrderBy(kv => kv.Key).Select(kv => (kv.Key, (JsonNode)kv.Value))),
            };
        }

        private static JsonObject ToJson(IEnumerable<(string key, JsonNode value)> pairs)
        {
            var o = new JsonObject();
            foreach (var (key, value) in pairs) o[key] = value;
            return o;
        }

        // ---------------------------------------------------------------- bill of materials

        public static JsonNode BillOfMaterials(Params p)
        {
            IEnumerable<FilerObject> source = p.Has("handles")
                ? Objects.GetMany(p.StrList("handles"))
                : Objects.All(Objects.Physical);
            List<FilerObject> objects = source.ToList();

            var parts = objects.Where(o => o is Beam || o is PlateBase || o is SpecialPart).ToList();
            var fasteners = objects.OfType<ScrewBoltPattern>().ToList();

            string groupBy = (p.Str("group_by") ?? "auto").ToLowerInvariant();
            List<JsonObject> rows = parts.Select(PartRow).ToList();
            if (groupBy == "auto")
                groupBy = rows.Count > 0 && rows.All(r => !string.IsNullOrEmpty((string)r["sp_number"])) ? "part_number" : "profile";

            Func<JsonObject, string> key = groupBy switch
            {
                "part_number" or "position" => r => (string)r["sp_number"],
                "profile" => r => $"{r["category"]}|{r["profile"]}|{r["length_mm"]}|{r["width_mm"]}|{r["material"]}",
                "none" => r => (string)r["handle"],
                _ => throw new McpException("group_by must be auto, part_number, profile or none."),
            };

            var grouped = rows.GroupBy(key).Select(g =>
            {
                JsonObject first = g.First();
                var row = (JsonObject)first.DeepClone();
                row.Remove("handle");
                row["qty"] = g.Count();
                double each = first["weight_kg"]?.GetValue<double>() ?? 0;
                row["total_weight_kg"] = Geo.R(each * g.Count(), 2);
                row["handles"] = Json.Strings(g.Select(r => (string)r["handle"]));
                return row;
            }).OrderBy(r => (string)r["category"]).ThenBy(r => (string)r["sp_number"] ?? (string)r["profile"]).ToList();

            var bolts = fasteners
                .GroupBy(s => $"{Objects.Category(s)}|{s.Standard}|{s.Grade}|{s.ScrewDiameter:0.#}|{s.ScrewLength:0}|{s.BoltAssembly}|{Objects.Location(s.AssemblyLocation)}")
                .Select(g =>
                {
                    ScrewBoltPattern s = g.First();
                    return new JsonObject
                    {
                        ["category"] = Objects.Category(s),
                        ["standard"] = s.Standard,
                        ["grade"] = s.Grade,
                        ["diameter_mm"] = Geo.R(s.ScrewDiameter, 1),
                        ["length_mm"] = Geo.R(s.ScrewLength, 1),
                        ["bolt_assembly"] = s.BoltAssembly,
                        ["location"] = Objects.Location(s.AssemblyLocation),
                        ["qty"] = g.Sum(x => x.NumberOfScrews),
                    };
                }).ToList();

            double totalKg = grouped.Sum(r => r["total_weight_kg"]?.GetValue<double>() ?? 0);
            var result = new JsonObject
            {
                ["group_by"] = groupBy,
                ["part_rows"] = Json.Array(grouped),
                ["fastener_rows"] = Json.Array(bolts),
                ["total_weight_kg"] = Geo.R(totalKg, 1),
                ["note"] = groupBy == "profile"
                    ? "Parts are not (all) numbered, so rows are grouped by profile/size/material. Run advsteel_run_numbering for position numbers."
                    : null,
            };

            string csv = p.Str("csv_path");
            if (!string.IsNullOrWhiteSpace(csv))
            {
                WriteCsv(csv, grouped, bolts);
                result["csv_path"] = csv;
            }
            return result;
        }

        private static JsonObject PartRow(FilerObject o)
        {
            var r = new JsonObject { ["handle"] = o.Handle, ["category"] = Objects.Category(o) };
            if (o is AtomicElement ae)
            {
                Json.Try(r, "sp_number", () => Objects.Blank(ae.GetSinglePartPositionNumber()));
                Json.Try(r, "mp_number", () => Objects.Blank(ae.GetMainPartPositionNumber()));
                Json.Try(r, "name", () => Objects.Blank(ae.Denotation));
                Json.Try(r, "material", () => Objects.Blank(ae.Material));
                Json.Try(r, "coating", () => Objects.Blank(ae.Coating));
                Json.Try(r, "assembly", () => Objects.Blank(ae.Assembly));
            }
            switch (o)
            {
                case Beam b:
                    Json.Try(r, "profile", () => b.ProfSectionName);
                    Json.Try(r, "length_mm", () => Geo.R(b.GetLength(), 0));
                    Json.Try(r, "weight_kg", () => Geo.R(Objects.Kg(b.GetWeight(1)), 2));
                    break;
                case PlateBase pl:
                    Json.Try(r, "profile", () => "PL" + pl.Thickness.ToString("0.#", CultureInfo.InvariantCulture));
                    Json.Try(r, "thickness_mm", () => Geo.R(pl.Thickness, 1));
                    pl.GetPhysLengthAndWidth(out double length, out double width);
                    r["length_mm"] = Geo.R(length, 0);
                    r["width_mm"] = Geo.R(width, 0);
                    Json.Try(r, "weight_kg", () => Geo.R(Objects.Kg(pl.GetWeight()), 2));
                    break;
                case SpecialPart sp:
                    Json.Try(r, "profile", () => sp.BlockName);
                    Json.Try(r, "weight_kg", () => Geo.R(sp.Weight, 2));
                    break;
            }
            return r;
        }

        private static void WriteCsv(string path, List<JsonObject> parts, List<JsonObject> bolts)
        {
            // Excel opens a CSV with the Windows list separator and decimal symbol (not AutoCAD's UI culture).
            string listSeparator = WindowsRegional("sList", ";");
            var numbers = new NumberFormatInfo { NumberDecimalSeparator = WindowsRegional("sDecimal", ","), NumberGroupSeparator = "" };
            if (numbers.NumberDecimalSeparator == listSeparator) listSeparator = ";";
            string Cell(JsonNode n) =>
                n == null ? "" :
                n is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number
                    ? double.Parse(v.ToJsonString(), CultureInfo.InvariantCulture).ToString(numbers)
                    : "\"" + n.ToString().Replace("\"", "\"\"") + "\"";

            var sb = new StringBuilder();
            string[] partColumns = { "sp_number", "mp_number", "qty", "category", "name", "profile", "length_mm", "width_mm", "thickness_mm", "material", "coating", "weight_kg", "total_weight_kg", "assembly" };
            sb.AppendLine(string.Join(listSeparator, partColumns));
            foreach (JsonObject r in parts) sb.AppendLine(string.Join(listSeparator, partColumns.Select(c => Cell(r[c]))));
            sb.AppendLine();
            string[] boltColumns = { "category", "standard", "grade", "diameter_mm", "length_mm", "bolt_assembly", "location", "qty" };
            sb.AppendLine(string.Join(listSeparator, boltColumns));
            foreach (JsonObject r in bolts) sb.AppendLine(string.Join(listSeparator, boltColumns.Select(c => Cell(r[c]))));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }

        private static string WindowsRegional(string name, string fallback)
        {
            try
            {
                using Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\International");
                return key?.GetValue(name) is string s && s.Length > 0 ? s : fallback;
            }
            catch (Exception) { return fallback; }
        }
    }
}
