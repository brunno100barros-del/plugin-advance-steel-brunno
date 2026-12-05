// Portado do AdvancedSteelMCP (https://github.com/Shame625/AdvancedSteelMCP), licença MIT. Ver THIRD-PARTY-NOTICES.md.
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Autodesk.AdvanceSteel.CADAccess;
using Autodesk.AdvanceSteel.ConstructionTypes;
using Autodesk.AdvanceSteel.Geometry;
using Autodesk.AdvanceSteel.Modelling;

namespace Pasb.Diagnostics.AdvanceSteel.Edicao
{
    internal static class CreateHandlers
    {
        // ---------------------------------------------------------------- beams

        public static JsonNode CreateBeam(Params p)
        {
            string kind = (p.Str("kind") ?? (p.Has("points") ? "poly" : p.Has("arc_point") ? "curved" : "straight")).ToLowerInvariant();
            string profile = Profiles.Resolve(p.RequireStr("profile"), p.Str("section_type"));
            Vector3d z = p.VecOpt("z_axis");
            Beam beam;

            switch (kind)
            {
                case "straight":
                {
                    Point3d start = p.Point("start"), end = p.Point("end");
                    Vector3d axis = end - start;
                    if (axis.GetLength() < 1) throw new McpException("Beam start and end are (almost) the same point.");
                    beam = new StraightBeam(profile, start, end, z ?? DefaultZ(axis));
                    break;
                }
                case "curved":
                {
                    Point3d start = p.Point("start"), mid = p.Point("arc_point"), end = p.Point("end");
                    Vector3d normal = (mid - start).CrossProduct(end - start);
                    if (normal.GetLength() < 1e-6) throw new McpException("arc_point must not lie on the straight line start-end.");
                    beam = new BentBeam(profile, z ?? normal.Normalize(), start, mid, end);
                    break;
                }
                case "poly":
                {
                    List<Point3d> points = p.Points("points");
                    if (points.Count < 2) throw new McpException("A poly beam needs at least 2 points.");
                    var line = new Polyline3d(false);
                    foreach (Point3d pt in points) line.Append(pt);
                    beam = new PolyBeam(profile, line, z ?? DefaultPolyZ(points));
                    break;
                }
                default:
                    throw new McpException("kind must be straight, curved or poly.");
            }

            if (p.Has("ref_axis")) beam.RefAxis = ParseRefAxis(p.Str("ref_axis"));
            beam.WriteToDb();
            EnsureProfileKnown(beam, profile);
            if (p.Has("rotation")) beam.Angle = p.Num("rotation", 0) * Math.PI / 180; // radians, on top of z_axis
            ModifyHandlers.ApplyCommon(beam, p);
            return Objects.Details(beam);
        }

        /// <summary>Advance Steel silently falls back to a dummy section for unknown names; treat that as an error.</summary>
        internal static void EnsureProfileKnown(Beam beam, string requested)
        {
            if (string.IsNullOrEmpty(beam.ProfSectionName))
                throw new McpException($"Advance Steel does not know the profile '{requested}'. " +
                                       "Use pasb_search_profiles and pass the returned 'profile' string.");
        }

        /// <summary>Web up (local z towards world Z) for horizontal/sloped beams, +X for vertical columns.</summary>
        private static Vector3d DefaultZ(Vector3d axis)
        {
            Vector3d a = Geo.Clone(axis).Normalize();
            if (Math.Abs(a.z) > 0.995) return new Vector3d(1, 0, 0);
            Vector3d up = new Vector3d(0, 0, 1);
            Vector3d z = up - a * a.DotProduct(up);
            return z.Normalize();
        }

        private static Vector3d DefaultPolyZ(List<Point3d> points)
        {
            try { return points.Count >= 3 ? Geo.PolygonNormal(points) : DefaultZ(points[1] - points[0]); }
            catch (McpException) { return DefaultZ(points[1] - points[0]); }
        }

        internal static Beam.eRefAxis ParseRefAxis(string s)
        {
            string key = s.Trim().ToLowerInvariant().Replace("-", "_").Replace(" ", "_");
            return key switch
            {
                "center" or "centre" or "sys" or "system" or "middle" => Beam.eRefAxis.kSysSys,
                "upper_left" or "top_left" => Beam.eRefAxis.kUpperLeft,
                "upper_center" or "top_center" or "top" or "upper" => Beam.eRefAxis.kUpperSys,
                "upper_right" or "top_right" => Beam.eRefAxis.kUpperRight,
                "middle_left" or "mid_left" or "left" => Beam.eRefAxis.kMidLeft,
                "middle_right" or "mid_right" or "right" => Beam.eRefAxis.kMidRight,
                "lower_left" or "bottom_left" => Beam.eRefAxis.kLowerLeft,
                "lower_center" or "bottom_center" or "bottom" or "lower" => Beam.eRefAxis.kLowerSys,
                "lower_right" or "bottom_right" => Beam.eRefAxis.kLowerRight,
                "contour_center" or "centroid" => Beam.eRefAxis.kContourCenter,
                _ => Enum.TryParse(s.StartsWith("k") ? s : "k" + s, true, out Beam.eRefAxis v) ? v
                     : throw new McpException($"Unknown ref_axis '{s}'. Use center, upper_left, upper_center, upper_right, middle_left, middle_right, lower_left, lower_center, lower_right, contour_center."),
            };
        }

        // ---------------------------------------------------------------- plates

        public static JsonNode CreatePlate(Params p)
        {
            string shape = (p.Str("shape") ?? (p.Has("points") ? "polygon" : p.Has("radius") ? "circle" : "rectangle")).ToLowerInvariant();
            double thickness = p.Num("thickness", 10);
            if (thickness <= 0) throw new McpException("thickness must be > 0 (mm).");
            Plate plate;

            if (shape == "polygon")
            {
                List<Point3d> points = p.Points("points");
                if (points.Count < 3) throw new McpException("A polygon plate needs at least 3 points.");
                Vector3d normal = p.VecOpt("normal") ?? Geo.PolygonNormal(points);
                var (x, y) = Geo.Frame(normal, points[1] - points[0]);
                plate = new Plate(new Plane(points[0], x, y), points.ToArray(), thickness);
            }
            else
            {
                Point3d center = p.Point("center");
                Vector3d normal = p.VecOpt("normal") ?? new Vector3d(0, 0, 1);
                var (x, y) = Geo.Frame(normal, p.VecOpt("x_direction"));
                var plane = new Plane(center, x, y);
                plate = shape switch
                {
                    "circle" => new Plate(plane, center, p.RequireNum("radius")),
                    "rectangle" => new Plate(plane, center, p.RequireNum("length"), p.RequireNum("width")),
                    _ => throw new McpException("shape must be rectangle, polygon or circle."),
                };
                plate.Thickness = thickness;
            }

            if (p.Has("portioning")) plate.Portioning = p.Num("portioning", 0);
            plate.WriteToDb();
            ModifyHandlers.ApplyCommon(plate, p);
            return Objects.Details(plate);
        }

        // ---------------------------------------------------------------- bolts / anchors

        public static JsonNode CreateBolts(Params p) => CreateFasteners(p, anchors: false);

        public static JsonNode CreateAnchors(Params p) => CreateFasteners(p, anchors: true);

        private static JsonNode CreateFasteners(Params p, bool anchors)
        {
            string pattern = (p.Str("pattern") ?? "rectangular").ToLowerInvariant();
            Point3d origin = p.Point(p.Has("center") ? "center" : "origin");
            Vector3d normal = p.VecOpt("normal") ?? new Vector3d(0, 0, 1);
            var (x, y) = Geo.Frame(normal, p.VecOpt("x_direction"));
            AtomicElement.eAssemblyLocation location = Objects.ParseLocation(p.Str("location") ?? "site");

            ScrewBoltPattern bolts;
            if (anchors)
            {
                var a = new AnchorPattern(origin, x, y);
                a.Nx = p.Int("nx", 2);
                a.Ny = p.Int("ny", 2);
                a.Dx = p.Num("dx", 150);
                a.Dy = p.Num("dy", 150);
                bolts = a;
            }
            else if (pattern == "circle")
            {
                var c = new CircleScrewBoltPattern(origin, x, y);
                c.NumberOfScrews = p.Int("count", 4);
                c.Radius = p.Num("radius", 60);
                bolts = c;
            }
            else
            {
                CountableScrewBoltPattern r = pattern switch
                {
                    "rectangular" or "center" or "rect" => new InfinitMidScrewBoltPattern(origin, x, y),
                    "corner" => new InfinitRectScrewBoltPattern(origin, x, y),
                    _ => throw new McpException("pattern must be rectangular (centred on 'center'), corner (starts at 'center') or circle."),
                };
                r.Nx = p.Int("nx", 2);
                r.Ny = p.Int("ny", 2);
                r.Dx = p.Num("dx", 70);
                r.Dy = p.Num("dy", 70);
                bolts = r;
            }

            if (p.Has("standard")) bolts.Standard = p.Str("standard");
            if (p.Has("grade")) bolts.Grade = p.Str("grade");
            if (p.Has("diameter")) bolts.ScrewDiameter = p.Num("diameter", 16);
            if (p.Has("bolt_assembly")) bolts.BoltAssembly = p.Str("bolt_assembly");
            if (p.Has("hole_tolerance")) bolts.HoleTolerance = p.Num("hole_tolerance", 2);
            bolts.AssemblyLocation = location;
            bolts.WriteToDb();

            if (p.Has("connect"))
                bolts.Connect(Objects.GetMany(p.StrList("connect")).ToArray(), location);
            ModifyHandlers.ApplyCommon(bolts, p);
            return Objects.Details(bolts);
        }

        // ---------------------------------------------------------------- welds

        public static JsonNode CreateWeld(Params p)
        {
            List<FilerObject> parts = Objects.GetMany(p.StrList("connect"));
            AtomicElement.eAssemblyLocation location = Objects.ParseLocation(p.Str("location") ?? "shop");
            Vector3d normal = p.VecOpt("normal") ?? new Vector3d(0, 0, 1);
            WeldPattern weld;

            if (p.Has("points"))
            {
                List<Point3d> points = p.Points("points");
                if (points.Count < 2) throw new McpException("A weld line needs at least 2 points (or use 'point' for a weld point).");
                var (x, y) = Geo.Frame(normal, points[1] - points[0]);
                var line = new WeldLine(points.ToArray(), x, y);
                if (p.Has("closed")) line.IsClosed = p.Bool("closed", false);
                weld = line;
            }
            else
            {
                Point3d origin = p.Point(p.Has("point") ? "point" : "center");
                var (x, y) = Geo.Frame(normal, p.VecOpt("x_direction"));
                weld = new WeldPoint(origin, x, y);
            }

            weld.AssemblyLocation = location;
            weld.WriteToDb();
            weld.Connect(parts.ToArray(), location);
            weld.SetWeldType(WeldPattern.eSeamPosition.kUpper, ParseWeldType(p.Str("weld_type") ?? "fillet"));
            weld.SetSeamThickness(WeldPattern.eSeamPosition.kUpper, p.Num("thickness", 4));
            if (p.Has("lower_weld_type"))
                weld.SetWeldType(WeldPattern.eSeamPosition.kLower, ParseWeldType(p.Str("lower_weld_type")));
            if (p.Has("lower_thickness"))
                weld.SetSeamThickness(WeldPattern.eSeamPosition.kLower, p.Num("lower_thickness", 4));
            ModifyHandlers.ApplyCommon(weld, p);
            return Objects.Details(weld);
        }

        internal static WeldPattern.eWeldType ParseWeldType(string s)
        {
            string key = s.Trim().ToLowerInvariant().Replace("-", "_").Replace(" ", "_");
            return key switch
            {
                "fillet" or "kutni" or "t" or "t_weld" => WeldPattern.eWeldType.kTWeld,
                "double_fillet" => WeldPattern.eWeldType.kDoubleFilletWeld,
                "butt" or "square" or "square_butt" or "i" => WeldPattern.eWeldType.kIWeld,
                "v" or "single_v" => WeldPattern.eWeldType.kVWeld,
                "x" or "double_v" => WeldPattern.eWeldType.kXWeld,
                "bevel" or "single_bevel" or "hv" => WeldPattern.eWeldType.kHVWeld,
                "k" or "double_bevel" => WeldPattern.eWeldType.kKWeld,
                "y" => WeldPattern.eWeldType.kYWeld,
                "hy" => WeldPattern.eWeldType.kHYWeld,
                "u" => WeldPattern.eWeldType.kUWeld,
                "j" or "hu" => WeldPattern.eWeldType.kHUWeld,
                "plug" or "slot" or "perforation" => WeldPattern.eWeldType.kPerforationWeld,
                "spot" => WeldPattern.eWeldType.kSpotWeld,
                "seam" => WeldPattern.eWeldType.kSeamWeld,
                "flange" or "flange_butt" => WeldPattern.eWeldType.kFlangeButtWelding,
                _ => Enum.TryParse(s.StartsWith("k") ? s : "k" + s, true, out WeldPattern.eWeldType v) ? v
                     : throw new McpException($"Unknown weld_type '{s}'. Use fillet, double_fillet, butt, v, x, bevel, k, y, hy, u, j, plug, spot, seam."),
            };
        }
    }
}
