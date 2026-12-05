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
using AcId = Autodesk.AutoCAD.DatabaseServices.ObjectId;
using AsId = Autodesk.AdvanceSteel.CADLink.Database.ObjectId;
using OT = Autodesk.AdvanceSteel.CADAccess.FilerObject.eObjectType;

namespace Pasb.Diagnostics.AdvanceSteel.Edicao
{
    /// <summary>Finding Advance Steel objects and turning them into JSON.</summary>
    internal static class Objects
    {
        /// <summary>Internal profile names look like "HEA  DIN18800-1#@§@#HEA200" (catalogue TypeNameText + this + SectionName).</summary>
        public const string ProfileSeparator = "#@§@#";

        /// <summary>Present in every internal profile name (older names may lack the trailing '#').</summary>
        public const string ProfileMarker = "#@§@";

        /// <summary>Real, countable parts (what a BOM would contain).</summary>
        public static readonly string[] Physical = { "beam", "plate", "bolts", "anchors", "weld", "special_part", "connector" };

        public static readonly string[] AllCategories =
            { "beam", "plate", "bolts", "anchors", "weld", "special_part", "connector", "concrete", "feature", "joint", "grid", "user_point" };

        private static readonly Dictionary<string, OT[]> CategoryBases = new()
        {
            ["beam"] = new[] { OT.kBeam },
            ["plate"] = new[] { OT.kPlateBase },
            ["bolts"] = new[] { OT.kBoltPattern },
            ["anchors"] = new[] { OT.kAnchorPattern },
            ["weld"] = new[] { OT.kWeldPattern },
            ["special_part"] = new[] { OT.kSpecialPart },
            ["connector"] = new[] { OT.kConnector },
            ["concrete"] = new[] { OT.kWall, OT.kSlab, OT.kFootingIsolated, OT.kConcreteBeam, OT.kConcreteBentBeam },
            ["feature"] = new[] { OT.kFeatureObject },
            ["joint"] = new[] { OT.kUserAutoConstructionObject, OT.kUserDefinedConnectionInstance },
            ["grid"] = new[] { OT.kGrid },
            ["user_point"] = new[] { OT.kUserDefinedPoint },
        };

        public static string TypeName(FilerObject o)
        {
            try { return o.Type().ToString().TrimStart('k'); } catch (Exception) { return o.GetType().Name; }
        }

        public static string Category(FilerObject o)
        {
            // Concrete walls/slabs derive from PlateBase and concrete beams from Beam: keep them out of steel lists.
            if (o.IsKindOf(OT.kWall) || o.IsKindOf(OT.kSlab) || o.IsKindOf(OT.kFootingIsolated) ||
                o.IsKindOf(OT.kConcreteBeam) || o.IsKindOf(OT.kConcreteBentBeam)) return "concrete";
            if (o.IsKindOf(OT.kBeam)) return "beam";
            if (o.IsKindOf(OT.kPlateBase)) return "plate";
            if (o.IsKindOf(OT.kAnchorPattern)) return "anchors";
            if (o.IsKindOf(OT.kBoltPattern)) return "bolts";
            if (o.IsKindOf(OT.kWeldPattern)) return "weld";
            if (o.IsKindOf(OT.kSpecialPart)) return "special_part";
            if (o.IsKindOf(OT.kConnector)) return "connector";
            if (o.IsKindOf(OT.kFeatureObject)) return "feature";
            if (o.IsKindOf(OT.kUserAutoConstructionObject) || o.IsKindOf(OT.kUserDefinedConnectionInstance)) return "joint";
            if (o.IsKindOf(OT.kGrid)) return "grid";
            if (o.IsKindOf(OT.kUserDefinedPoint)) return "user_point";
            return "other";
        }

        public static List<string> NormalizeCategories(IEnumerable<string> requested)
        {
            var result = new List<string>();
            foreach (string raw in requested)
            {
                string c = raw.Trim().ToLowerInvariant().TrimEnd('s');
                c = c switch
                {
                    "all" => "all",
                    "beam" or "profile" or "column" => "beam",
                    "plate" => "plate",
                    "bolt" => "bolts",
                    "anchor" => "anchors",
                    "weld" => "weld",
                    "special_part" or "specialpart" => "special_part",
                    "connector" or "shear_stud" or "stud" => "connector",
                    "concrete" or "beton" or "concrete_wall" or "wall" or "slab" or "footing" => "concrete",
                    "feature" => "feature",
                    "joint" or "connection" => "joint",
                    "grid" => "grid",
                    "user_point" or "point" => "user_point",
                    "physical" or "part" => "physical",
                    _ => throw new McpException($"Unknown object type '{raw}'. Use: {string.Join(", ", AllCategories)}, physical, all."),
                };
                if (c == "all") result.AddRange(AllCategories);
                else if (c == "physical") result.AddRange(Physical);
                else result.Add(c);
            }
            return result.Distinct().ToList();
        }

        /// <summary>All model objects of the given categories (default: physical parts).</summary>
        public static IEnumerable<FilerObject> All(IEnumerable<string> categories = null)
        {
            List<string> cats = categories == null ? Physical.ToList() : categories.ToList();
            var filter = new ClassTypeFilter();
            filter.RejectAllFirst();
            foreach (string c in cats)
                foreach (OT t in CategoryBases[c])
                    filter.AppendAcceptedBaseClass(t);

            DatabaseManager.GetModelObjectIds(out AsId[] ids, filter);
            foreach (AsId id in ids ?? Array.Empty<AsId>())
            {
                FilerObject o;
                try { o = DatabaseManager.Open(id); }
                catch (Exception) { continue; }
                if (o != null && cats.Contains(Category(o)))
                    yield return o;
            }
        }

        public static FilerObject Get(string handle)
        {
            if (string.IsNullOrWhiteSpace(handle)) throw new McpException("Empty object handle.");
            FilerObject o = null;
            try { o = FilerObject.GetFilerObjectByHandle(handle.Trim()); } catch (Exception) { }
            if (o == null)
            {
                // Maybe the handle of the AutoCAD entity that represents the object.
                try
                {
                    AsId cadId = Autodesk.AdvanceSteel.DocumentManagement.CADDocumentManager.GetCurrentDwg().GetObjectId(handle.Trim());
                    AsId filerId = DatabaseManager.GetFilerObjectId(cadId);
                    if (filerId != null && !filerId.IsNull()) o = DatabaseManager.Open(filerId);
                }
                catch (Exception) { }
            }
            return o ?? throw new McpException($"No Advance Steel object with handle '{handle}'. Use pasb_list_objects to find handles.");
        }

        public static List<FilerObject> GetMany(IEnumerable<string> handles)
        {
            List<FilerObject> list = handles.Select(Get).ToList();
            if (list.Count == 0) throw new McpException("No object handles given.");
            return list;
        }

        public static T Require<T>(FilerObject o, string what) where T : class =>
            o as T ?? throw new McpException($"Object {o.Handle} is a {TypeName(o)}, not a {what}.");

        /// <summary>AutoCAD entity id that displays the object (for selection, zoom, COPY...).</summary>
        public static AcId CadId(FilerObject o)
        {
            AsId repr = null;
            try { repr = DatabaseManager.GetReprId(o); } catch (Exception) { }
            if (repr == null || repr.IsNull()) repr = o.GetObjectId();
            return new AcId(repr.AsOldId());
        }

        /// <summary>Advance Steel object behind an AutoCAD entity, or null.</summary>
        public static FilerObject FromCad(AcId id)
        {
            try
            {
                AsId filerId = DatabaseManager.GetFilerObjectId(new AsId(id.OldIdPtr));
                if (filerId == null || filerId.IsNull()) return null;
                return DatabaseManager.Open(filerId);
            }
            catch (Exception) { return null; }
        }

        public static string FullProfileName(Beam b) => b.ProfName;

        /// <summary>Beam/plate weights come from the API in grams.</summary>
        public static double Kg(double grams) => grams / 1000.0;

        // ---------------------------------------------------------------- descriptions

        public static JsonObject Summary(FilerObject o) => Describe(o, detailed: false);

        public static JsonObject Details(FilerObject o) => Describe(o, detailed: true);

        private static JsonObject Describe(FilerObject o, bool detailed)
        {
            var j = new JsonObject { ["handle"] = o.Handle, ["type"] = TypeName(o), ["category"] = Category(o) };
            Json.Try(j, "layer", () => o.Layer);

            if (o is ConstructionElement ce)
                Json.Try(j, "role", () => ce.Role);

            if (o is AtomicElement ae)
            {
                Json.Try(j, "name", () => Blank(ae.Denotation));
                Json.Try(j, "material", () => Blank(ae.Material));
                if (detailed || o is not BoltPattern)
                    Json.Try(j, "coating", () => Blank(ae.Coating));
                Json.Try(j, "assembly", () => Blank(ae.Assembly));
                Json.Try(j, "sp_number", () => Blank(ae.GetSinglePartPositionNumber()));
                Json.Try(j, "mp_number", () => Blank(ae.GetMainPartPositionNumber()));
                if (detailed)
                {
                    Json.Try(j, "note", () => Blank(ae.Note));
                    Json.Try(j, "item_number", () => Blank(ae.ItemNumber));
                    Json.Try(j, "is_main_part", () => ae.IsMainPart);
                    Json.Try(j, "sp_prefix", () => Blank(ae.SinglePartPrefix));
                    Json.Try(j, "mp_prefix", () => Blank(ae.MainPartPrefix));
                    Json.Try(j, "volume_mm3", () => Geo.R(ae.Volume, 0));
                    Json.Try(j, "user_attributes", () => UserAttributes(ae));
                    Json.Try(j, "features", () => Json.Array(ae.GetFeatures(false).Select(FeatureRef)));
                }
            }

            switch (o)
            {
                case Beam b: DescribeBeam(b, j, detailed); break;
                case PlateBase p: DescribePlate(p, j, detailed); break;
                case ScrewBoltPattern s: DescribeBolts(s, j, detailed); break;
                case WeldPattern w: DescribeWeld(w, j, detailed); break;
                case SpecialPart sp:
                    Json.Try(j, "block", () => sp.BlockName);
                    Json.Try(j, "weight_kg", () => Geo.R(sp.Weight));
                    break;
                case FeatureObject f when detailed:
                    Json.Try(j, "feature_type", () => f.GetType().Name);
                    break;
                case PassiveConstructionObject pc:
                    Json.Try(j, "inputs", () => Json.Strings(pc.Drivers.Select(HandleOf)));
                    Json.Try(j, "created_objects", () => Json.Strings(pc.Drivens.Select(HandleOf)));
                    if (o is UserAutoConstructionObject uaco)
                        Json.Try(j, "joint_name", () => Blank(uaco.PrimaryJointName) ?? Blank(uaco.NSAModuleName));
                    break;
            }

            if (detailed && o is ConstructionElement ce2)
            {
                Json.Try(j, "center", () => Geo.J(ce2.CenterPoint));
                Json.Try(j, "extents", () =>
                {
                    Extents e = ce2.GeomExtents;
                    return new JsonObject { ["min"] = Geo.J(e.MinPoint), ["max"] = Geo.J(e.MaxPoint) };
                });
            }
            return j;
        }

        private static void DescribeBeam(Beam b, JsonObject j, bool detailed)
        {
            Json.Try(j, "profile", () => b.ProfSectionName);
            Json.Try(j, "section_type", () => b.ProfSectionType);
            Json.Try(j, "start", () => Geo.J(b.GetPointAtStart()));
            Json.Try(j, "end", () => Geo.J(b.GetPointAtEnd()));
            Json.Try(j, "length_mm", () => Geo.R(b.GetLength(), 1));
            Json.Try(j, "weight_kg", () => Geo.R(Kg(b.GetWeight(1)), 2));
            if (b is BentBeamBase bent)
                Json.Try(j, "radius_mm", () => Geo.R(bent.SystemlineRadius, 1));
            if (b is PolyBeam pb && detailed)
                Json.Try(j, "polyline", () => Json.Array(pb.GetPolyline(true).Vertices.Select(v => (JsonNode)Geo.J(v))));
            if (!detailed) return;
            Json.Try(j, "profile_full", () => FullProfileName(b));
            Json.Try(j, "system_length_mm", () => Geo.R(b.SysLength, 1));
            Json.Try(j, "rotation_deg", () => Geo.R(b.Angle * 180 / Math.PI, 3));
            Json.Try(j, "ref_axis", () => b.RefAxis.ToString().TrimStart('k'));
            Json.Try(j, "weight_per_m_kg", () => Geo.R(b.GetWeightPerMeter(), 3));
            Json.Try(j, "paint_area_m2", () => Geo.R(b.GetPaintArea() / 1e6, 3));
            Json.Try(j, "local_z", () =>
            {
                b.PhysCSStart.GetCoordSystem(out Point3d _, out Vector3d _, out Vector3d _, out Vector3d z);
                return Geo.J(z);
            });
        }

        private static void DescribePlate(PlateBase p, JsonObject j, bool detailed)
        {
            Json.Try(j, "thickness_mm", () => Geo.R(p.Thickness, 2));
            Json.Try(j, "size_mm", () =>
            {
                p.GetPhysLengthAndWidth(out double length, out double width);
                return new JsonArray(Geo.R(length, 1), Geo.R(width, 1));
            });
            Json.Try(j, "weight_kg", () => Geo.R(Kg(p.GetWeight()), 2));
            if (!detailed) return;
            Json.Try(j, "normal", () => Geo.J(p.PlateNormal));
            Json.Try(j, "area_m2", () => Geo.R(p.GetArea() / 1e6, 4));
            Json.Try(j, "portioning", () => Geo.R(p.Portioning, 3));
            Json.Try(j, "is_rectangular", () => p.IsRectangular());
            Json.Try(j, "contour", () =>
            {
                p.GetBaseContourPolygon(0, out Point3d[] pts);
                return Json.Array(pts.Select(v => (JsonNode)Geo.J(v)));
            });
        }

        private static void DescribeBolts(ScrewBoltPattern s, JsonObject j, bool detailed)
        {
            Json.Try(j, "standard", () => s.Standard);
            Json.Try(j, "grade", () => s.Grade);
            Json.Try(j, "diameter_mm", () => Geo.R(s.ScrewDiameter, 1));
            Json.Try(j, "length_mm", () => Geo.R(s.ScrewLength, 1));
            Json.Try(j, "bolt_assembly", () => s.BoltAssembly);
            Json.Try(j, "count", () => s.NumberOfScrews);
            Json.Try(j, "location", () => Location(s.AssemblyLocation));
            if (!detailed) return;
            Json.Try(j, "center", () => Geo.J(s.Center));
            Json.Try(j, "normal", () => Geo.J(s.Normal));
            Json.Try(j, "x_direction", () => Geo.J(s.XDirection));
            Json.Try(j, "hole_tolerance_mm", () => Geo.R(s.HoleTolerance, 2));
            Json.Try(j, "positions", () =>
            {
                s.GetMidpoints(out Point3d[] pts);
                return Json.Array(pts.Select(v => (JsonNode)Geo.J(v)));
            });
            if (s is CountableScrewBoltPattern c)
            {
                Json.Try(j, "nx", () => c.Nx);
                Json.Try(j, "ny", () => c.Ny);
                Json.Try(j, "dx_mm", () => Geo.R(c.Dx, 1));
                Json.Try(j, "dy_mm", () => Geo.R(c.Dy, 1));
            }
            if (s is CircleScrewBoltPattern circle)
                Json.Try(j, "radius_mm", () => Geo.R(circle.Radius, 1));
            if (s is AnchorPattern a)
                Json.Try(j, "anchor_type", () => a.AnchorType.ToString().TrimStart('k'));
        }

        private static void DescribeWeld(WeldPattern w, JsonObject j, bool detailed)
        {
            Json.Try(j, "thickness_mm", () => Geo.R(w.GetSeamThickness(WeldPattern.eSeamPosition.kUpper), 2));
            Json.Try(j, "weld_type", () => w.GetWeldType(WeldPattern.eSeamPosition.kUpper).ToString().TrimStart('k'));
            Json.Try(j, "length_mm", () => Geo.R(w.Length, 1));
            Json.Try(j, "location", () => Location(w.AssemblyLocation));
            if (!detailed) return;
            Json.Try(j, "center", () => Geo.J(w.GetCenterPoint()));
            Json.Try(j, "is_closed", () => w.IsClosed);
            WeldPattern.eWeldType lower = default;
            try { lower = w.GetWeldType(WeldPattern.eSeamPosition.kLower); } catch (Exception) { }
            if (Enum.IsDefined(lower)) // 0 = no seam on the other side
            {
                j["lower_weld_type"] = lower.ToString().TrimStart('k');
                Json.Try(j, "lower_thickness_mm", () => Geo.R(w.GetSeamThickness(WeldPattern.eSeamPosition.kLower), 2));
            }
        }

        private static JsonNode UserAttributes(AtomicElement ae)
        {
            var attrs = new JsonObject();
            for (int i = 0; i < UserAttributeCount; i++)
            {
                string value = null;
                try { value = ae.GetUserAttribute(i + UserAttributeBase); } catch (Exception) { }
                if (!string.IsNullOrEmpty(value)) attrs[(i + 1).ToString()] = value;
            }
            return attrs;
        }

        /// <summary>Advance Steel shows "User attribute 1..10"; this is the API index of attribute 1.</summary>
        public const int UserAttributeBase = 0;
        public const int UserAttributeCount = 10;

        private static JsonNode FeatureRef(AsId id)
        {
            try
            {
                FilerObject f = DatabaseManager.Open(id);
                return new JsonObject { ["handle"] = f.Handle, ["type"] = TypeName(f) };
            }
            catch (Exception) { return null; }
        }

        private static string HandleOf(AsId id)
        {
            try { return DatabaseManager.Open(id)?.Handle; } catch (Exception) { return null; }
        }

        public static string Location(AtomicElement.eAssemblyLocation l) => l switch
        {
            AtomicElement.eAssemblyLocation.kOnSite => "site",
            AtomicElement.eAssemblyLocation.kInShop => "shop",
            AtomicElement.eAssemblyLocation.kSiteDrill => "site_drill",
            _ => l.ToString().TrimStart('k'),
        };

        public static AtomicElement.eAssemblyLocation ParseLocation(string s) => (s ?? "site").Trim().ToLowerInvariant() switch
        {
            "site" or "onsite" or "on_site" or "gradiliste" or "gradilište" => AtomicElement.eAssemblyLocation.kOnSite,
            "shop" or "inshop" or "in_shop" or "radiona" or "radionica" => AtomicElement.eAssemblyLocation.kInShop,
            "site_drill" or "sitedrill" => AtomicElement.eAssemblyLocation.kSiteDrill,
            _ => throw new McpException($"Unknown assembly location '{s}'. Use site, shop or site_drill."),
        };

        /// <summary>Null for empty values and Advance Steel's placeholders ("Not defined" part numbers, "-" = none).</summary>
        internal static string Blank(string s) =>
            string.IsNullOrWhiteSpace(s) || s == "-" || s.Equals("Not defined", StringComparison.OrdinalIgnoreCase) ? null : s;

        public static bool Matches(string value, string filter) =>
            string.IsNullOrEmpty(filter) || (value ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
