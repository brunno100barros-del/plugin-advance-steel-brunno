// Portado do AdvancedSteelMCP (https://github.com/Shame625/AdvancedSteelMCP), licença MIT. Ver THIRD-PARTY-NOTICES.md.
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Autodesk.AdvanceSteel.CADAccess;
using Autodesk.AdvanceSteel.ConstructionTypes;
using Autodesk.AdvanceSteel.DocumentManagement;
using Autodesk.AdvanceSteel.Geometry;
using Autodesk.AdvanceSteel.Modelling;
using Autodesk.AdvanceSteel.Services;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcEd = Autodesk.AutoCAD.EditorInput;
using AcGe = Autodesk.AutoCAD.Geometry;
using AcId = Autodesk.AutoCAD.DatabaseServices.ObjectId;
using AsId = Autodesk.AdvanceSteel.CADLink.Database.ObjectId;

namespace Pasb.Diagnostics.AdvanceSteel.Edicao
{
    internal static class ModifyHandlers
    {
        /// <summary>Properties any create_* call may also set.</summary>
        private static readonly string[] CommonKeys =
        {
            "material", "coating", "role", "name", "assembly", "note", "item_number", "layer", "user_attributes",
            "sp_prefix", "mp_prefix", "is_main_part",
        };

        /// <summary>Applies the common properties present in p; any failure aborts (and rolls back) the request.</summary>
        public static void ApplyCommon(FilerObject o, Params p)
        {
            var errors = new List<string>();
            foreach (string key in CommonKeys.Where(p.Has))
            {
                try
                {
                    if (!ApplyOne(o, key, p)) errors.Add($"{key}: not applicable to {Objects.TypeName(o)}");
                }
                catch (Exception ex) { errors.Add($"{key}: {ex.Message}"); }
            }
            if (errors.Count > 0)
                throw new McpException("Nothing was created because some properties could not be set: " + string.Join("; ", errors));
        }

        public static JsonNode SetProperties(Params p)
        {
            List<FilerObject> objects = Objects.GetMany(p.StrList("handles"));
            Params props = p.Obj("properties") ?? throw new McpException("Missing 'properties' object, e.g. {\"material\": \"S355J2\"}.");
            var results = new JsonArray();
            foreach (FilerObject o in objects)
            {
                var changed = new List<string>();
                var skipped = new List<string>();
                foreach (string key in props.Keys)
                {
                    if (key == "section_type") continue; // consumed together with "profile"
                    try
                    {
                        if (ApplyOne(o, key, props)) changed.Add(key);
                        else skipped.Add(key);
                    }
                    catch (Exception ex)
                    {
                        throw new McpException($"Object {o.Handle} ({Objects.TypeName(o)}), property '{key}': {ex.Message} - nothing was changed.");
                    }
                }
                results.Add(new JsonObject
                {
                    ["handle"] = o.Handle,
                    ["type"] = Objects.TypeName(o),
                    ["changed"] = Json.Strings(changed),
                    ["not_applicable"] = skipped.Count > 0 ? Json.Strings(skipped) : null,
                });
            }
            return new JsonObject { ["results"] = results };
        }

        /// <summary>Sets one property. Returns false when the property does not apply to this kind of object.</summary>
        internal static bool ApplyOne(FilerObject o, string key, Params p)
        {
            switch (key.ToLowerInvariant())
            {
                case "layer": o.Layer = p.RequireStr(key); return true;
                case "role":
                    return With<ConstructionElement>(o, ce =>
                    {
                        string role = DatabaseHandlers.ResolveKey("ModelRole", "model role", p.Str(key) ?? "-");
                        ce.Role = role;
                        if (!string.Equals(ce.Role, role, StringComparison.OrdinalIgnoreCase))
                            throw new McpException($"Advance Steel did not accept role '{role}'.");
                    });
                case "material":
                    return With<AtomicElement>(o, ae =>
                    {
                        string material = DatabaseHandlers.ResolveKey("Material", "material", p.RequireStr(key));
                        ae.Material = material;
                        if (!string.Equals(ae.Material, material, StringComparison.OrdinalIgnoreCase))
                            throw new McpException($"Advance Steel did not accept material '{material}'.");
                    });
                case "coating":
                    return With<AtomicElement>(o, ae => ae.Coating = DatabaseHandlers.ResolveKey("Coating", "coating", p.Str(key) ?? "-"));
                case "name": case "denotation": return With<AtomicElement>(o, ae => ae.Denotation = p.Str(key) ?? "");
                case "assembly": return With<AtomicElement>(o, ae => ae.Assembly = p.Str(key) ?? "");
                case "note": return With<AtomicElement>(o, ae => ae.Note = p.Str(key) ?? "");
                case "item_number": return With<AtomicElement>(o, ae => ae.ItemNumber = p.Str(key) ?? "");
                case "sp_prefix": return With<AtomicElement>(o, ae => ae.SinglePartPrefix = p.Str(key) ?? "");
                case "mp_prefix": return With<AtomicElement>(o, ae => ae.MainPartPrefix = p.Str(key) ?? "");
                case "sp_number": return With<AtomicElement>(o, ae => ae.SinglePartNumber = p.Str(key) ?? "");
                case "mp_number": return With<AtomicElement>(o, ae => ae.MainPartNumber = p.Str(key) ?? "");
                case "is_main_part": return With<AtomicElement>(o, ae => ae.IsMainPart = p.Bool(key, true));
                case "explicit_quantity": return With<AtomicElement>(o, ae => ae.ExplicitQuantity = p.Int(key, 1));
                case "user_attributes":
                    return With<AtomicElement>(o, ae =>
                    {
                        Params attrs = p.Obj(key) ?? throw new McpException("user_attributes must be an object like {\"1\": \"text\"}.");
                        foreach (string k in attrs.Keys)
                        {
                            if (!int.TryParse(k, out int n) || n < 1 || n > Objects.UserAttributeCount)
                                throw new McpException($"User attribute numbers go from 1 to {Objects.UserAttributeCount}; got '{k}'.");
                            ae.SetUserAttribute(n - 1 + Objects.UserAttributeBase, attrs.Str(k) ?? "");
                        }
                    });

                // beams
                case "profile":
                    return With<Beam>(o, b =>
                    {
                        string full = Profiles.Resolve(p.RequireStr(key), p.Str("section_type"));
                        var (type, name) = Profiles.Split(full);
                        int rc = b.ChangeProfile(type, name);
                        if (b.ProfSectionName != name)
                            throw new McpException($"Advance Steel refused profile '{type} / {name}' (code {rc}). Use pasb_search_profiles.");
                    });
                case "rotation": return With<Beam>(o, b => b.Angle = p.RequireNum(key) * Math.PI / 180);
                case "ref_axis": return With<Beam>(o, b => b.RefAxis = CreateHandlers.ParseRefAxis(p.RequireStr(key)));
                case "start": return With<Beam>(o, b => { if (!b.SetSysStart(p.Point(key))) throw new McpException("start point rejected."); });
                case "end": return With<Beam>(o, b => { if (!b.SetSysEnd(p.Point(key))) throw new McpException("end point rejected."); });

                // plates and welds
                case "thickness":
                    if (o is PlateBase plate) { plate.Thickness = p.RequireNum(key); return true; }
                    return With<WeldPattern>(o, w => w.SetSeamThickness(WeldPattern.eSeamPosition.kUpper, p.RequireNum(key)));
                case "portioning": return With<PlateBase>(o, pl => pl.Portioning = p.RequireNum(key));
                case "weld_type": return With<WeldPattern>(o, w => w.SetWeldType(WeldPattern.eSeamPosition.kUpper, CreateHandlers.ParseWeldType(p.RequireStr(key))));

                // bolts and anchors
                case "standard": return With<ScrewBoltPattern>(o, s => s.Standard = p.RequireStr(key));
                case "grade": return With<ScrewBoltPattern>(o, s => s.Grade = p.RequireStr(key));
                case "diameter": return With<ScrewBoltPattern>(o, s => s.ScrewDiameter = p.RequireNum(key));
                case "bolt_assembly": return With<ScrewBoltPattern>(o, s => s.BoltAssembly = p.RequireStr(key));
                case "hole_tolerance": return With<ScrewBoltPattern>(o, s => s.HoleTolerance = p.RequireNum(key));
                case "nx": return With<CountableScrewBoltPattern>(o, s => s.Nx = p.Int(key, 1));
                case "ny": return With<CountableScrewBoltPattern>(o, s => s.Ny = p.Int(key, 1));
                case "dx": return With<CountableScrewBoltPattern>(o, s => s.Dx = p.RequireNum(key));
                case "dy": return With<CountableScrewBoltPattern>(o, s => s.Dy = p.RequireNum(key));
                case "count": return With<CircleScrewBoltPattern>(o, s => s.NumberOfScrews = p.Int(key, 4));
                case "radius": return With<CircleScrewBoltPattern>(o, s => s.Radius = p.RequireNum(key));
                case "location":
                    if (o is ScrewBoltPattern sb) { sb.AssemblyLocation = Objects.ParseLocation(p.Str(key)); return true; }
                    return With<WeldPattern>(o, w => w.AssemblyLocation = Objects.ParseLocation(p.Str(key)));

                default:
                    throw new McpException($"Unknown property '{key}'.");
            }
        }

        private static bool With<TObj>(FilerObject o, Action<TObj> apply) where TObj : class
        {
            if (o is not TObj typed) return false;
            apply(typed);
            return true;
        }

        // ---------------------------------------------------------------- geometry edits

        public static JsonNode Transform(Params p)
        {
            List<FilerObject> objects = Objects.GetMany(p.StrList("handles"));
            Matrix3d matrix;
            string description;
            if (p.Has("move"))
            {
                Point3d d = p.Point("move");
                matrix = Matrix3d.GetTranslation(new Vector3d(d.x, d.y, d.z));
                description = $"moved by [{d.x}, {d.y}, {d.z}] mm";
            }
            else if (p.Obj("rotate") is Params r)
            {
                double degrees = r.RequireNum("angle");
                Vector3d axis = r.VecOpt("axis") ?? new Vector3d(0, 0, 1);
                Point3d center = r.PointOpt("center") ?? new Point3d(0, 0, 0);
                matrix = Matrix3d.GetRotation(degrees * Math.PI / 180, axis, center);
                description = $"rotated {degrees} deg";
            }
            else if (p.Obj("mirror") is Params m)
            {
                Point3d point = m.Point("point");
                Vector3d normal = m.VecOpt("normal") ?? new Vector3d(1, 0, 0);
                matrix = Matrix3d.GetMirroring(new Plane(point, normal));
                description = "mirrored";
            }
            else throw new McpException("Give one of: move [dx,dy,dz] | rotate {angle, axis, center} | mirror {point, normal}.");

            var done = new List<string>();
            foreach (FilerObject o in objects)
            {
                if (o is not ConstructionElement ce) throw new McpException($"{o.Handle} ({Objects.TypeName(o)}) cannot be transformed.");
                ce.TransformBy(matrix);
                done.Add(o.Handle);
            }
            return new JsonObject { ["transformed"] = Json.Strings(done), ["operation"] = description };
        }

        /// <summary>
        /// Copies with AutoCAD's COPY command (handles joints, features, bolts the way users expect).
        /// Runs without an open Advance Steel transaction because the command opens its own.
        /// </summary>
        public static JsonNode Copy(Params p)
        {
            List<string> handles = p.StrList("handles");
            Point3d d = p.Point("displacement");
            int count = Math.Clamp(p.Int("count", 1), 1, 200);

            AcId[] ids = null;
            HashSet<string> before = null;
            As.Run(Access.Read, () =>
            {
                ids = Objects.GetMany(handles).Select(Objects.CadId).ToArray();
                before = Objects.All(Objects.AllCategories).Select(o => o.Handle).ToHashSet();
                return 0;
            });

            if (AcApp.DocumentManager.IsApplicationContext)
                throw new McpException("copy_objects must run in command context (internal error).");

            AcEd.Editor ed = As.Doc.Editor;
            AcGe.Matrix3d toUcs = ed.CurrentUserCoordinateSystem.Inverse();
            AcGe.Point3d basePoint = AcGe.Point3d.Origin.TransformBy(toUcs);
            // Advance Steel ends a multiple COPY after the first point, so make one single-mode COPY per copy.
            object copyMode = AcApp.GetSystemVariable("COPYMODE");
            AcApp.SetSystemVariable("COPYMODE", (short)1);
            try
            {
                for (int i = 1; i <= count; i++)
                    ed.Command("_.COPY", AcEd.SelectionSet.FromObjectIds(ids), "", basePoint,
                               new AcGe.Point3d(d.x * i, d.y * i, d.z * i).TransformBy(toUcs));
            }
            finally
            {
                AcApp.SetSystemVariable("COPYMODE", copyMode);
            }

            return As.Run(Access.Read, () => (JsonNode)new JsonObject
            {
                ["copies"] = count,
                ["created"] = Json.Array(Objects.All(Objects.AllCategories)
                    .Where(o => !before.Contains(o.Handle)).Select(o => (JsonNode)Objects.Summary(o))),
            });
        }

        public static JsonNode Delete(Params p)
        {
            List<FilerObject> objects = Objects.GetMany(p.StrList("handles"));
            List<string> handles = objects.Select(o => o.Handle).ToList();
            DatabaseManager.Erase(handles);
            return new JsonObject { ["deleted"] = Json.Strings(handles) };
        }

        public static JsonNode AddBeamFeature(Params p)
        {
            Beam beam = Objects.Require<Beam>(Objects.Get(p.RequireStr("handle")), "beam");
            string kind = (p.Str("kind") ?? "shorten").ToLowerInvariant();
            switch (kind)
            {
                case "shorten":
                {
                    Beam.eEnd end = (p.Str("end") ?? "start").ToLowerInvariant() switch
                    {
                        "start" => Beam.eEnd.kStart,
                        "end" => Beam.eEnd.kEnd,
                        var e => throw new McpException($"end must be start or end, got '{e}'."),
                    };
                    var feature = new BeamShortening(end, p.RequireNum("length"));
                    if (p.Has("angle_y")) feature.AngleOnY = p.Num("angle_y", 0);
                    if (p.Has("angle_z")) feature.AngleOnZ = p.Num("angle_z", 0);
                    beam.AddFeature(feature);
                    if (string.IsNullOrEmpty(feature.Handle)) feature.WriteToDb();
                    return new JsonObject { ["feature"] = Objects.Summary(feature), ["beam"] = Objects.Details(beam) };
                }
                default:
                    throw new McpException("Supported kinds: shorten. For other cuts use pasb_run_csharp.");
            }
        }

        // ---------------------------------------------------------------- numbering

        public static JsonNode RunNumbering(Params p)
        {
            EqualPartsParameters saved = EqualPartsParameters.GetCurrentParameters();
            var run = new EqualPartsParameters(saved)
            {
                // Never let Advance Steel pop a modal dialog in the middle of a remote call.
                ShowWarningForTooManyObjects = false,
                ShowWarningForPreventDuplication = false,
                AllowUsingPickFirstSelection = false,
            };
            if (p.Has("sp_start")) run.SinglePartStartValue = p.Int("sp_start", 1);
            if (p.Has("sp_step")) run.SinglePartDelta = p.Int("sp_step", 1);
            if (p.Has("mp_start")) run.MainPartStartValue = p.Int("mp_start", 1);
            if (p.Has("mp_step")) run.MainPartDelta = p.Int("mp_step", 1);
            if (p.Has("reuse_numbers")) run.ReuseNumbers = p.Bool("reuse_numbers", true);
            if (p.Has("single_parts")) run.DetectSingleParts = p.Bool("single_parts", true);
            if (p.Has("main_parts")) run.DetectMainParts = p.Bool("main_parts", true);
            if (p.Has("sp_template")) run.SinglePartNumberTemplate = p.Str("sp_template");
            if (p.Has("mp_template")) run.MainPartNumberTemplate = p.Str("mp_template");

            ModelReport preliminary = null, single = null, main = null;
            As.Run(Access.Write, () =>
            {
                run.SetAsCurrent();
                try
                {
                    if (p.Has("handles"))
                    {
                        IEnumerable<AsId> ids = Objects.GetMany(p.StrList("handles")).Select(o => o.GetObjectId()).ToList();
                        EqualParts.RunEqualPartsDetection(ids, out preliminary, out single, out main);
                    }
                    else EqualParts.RunEqualPartsDetection(out preliminary, out single, out main);
                }
                finally
                {
                    saved.SetAsCurrent();
                }
                return 0;
            });

            // Numbering ends the transaction it ran in, so count in a fresh one.
            int numbered = 0, unnumbered = 0;
            As.Run(Access.Read, () =>
            {
                foreach (FilerObject o in Objects.All(new[] { "beam", "plate", "special_part" }))
                {
                    if (o is AtomicElement ae && Objects.Blank(ae.GetSinglePartPositionNumber()) != null) numbered++;
                    else unnumbered++;
                }
                return 0;
            });
            return new JsonObject
            {
                ["report_items"] = new JsonObject
                {
                    ["preliminary"] = preliminary?.NumItems,
                    ["single_parts"] = single?.NumItems,
                    ["main_parts"] = main?.NumItems,
                },
                ["parts_with_number"] = numbered,
                ["parts_without_number"] = unnumbered,
            };
        }
    }
}
