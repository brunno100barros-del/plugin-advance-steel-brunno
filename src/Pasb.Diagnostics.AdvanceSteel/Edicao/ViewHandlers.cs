// Portado do AdvancedSteelMCP (https://github.com/Shame625/AdvancedSteelMCP), licença MIT. Ver THIRD-PARTY-NOTICES.md.
#nullable disable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Autodesk.AdvanceSteel.CADAccess;
using Autodesk.AdvanceSteel.ConstructionTypes;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcDb = Autodesk.AutoCAD.DatabaseServices;
using AcDoc = Autodesk.AutoCAD.ApplicationServices.Document;
using AcEd = Autodesk.AutoCAD.EditorInput;
using AcGe = Autodesk.AutoCAD.Geometry;
using AcId = Autodesk.AutoCAD.DatabaseServices.ObjectId;
using AsExtents = Autodesk.AdvanceSteel.Geometry.Extents;

namespace Pasb.Diagnostics.AdvanceSteel.Edicao
{
    internal static class ViewHandlers
    {
        private static readonly Dictionary<string, AcGe.Vector3d> Directions = new(StringComparer.OrdinalIgnoreCase)
        {
            ["top"] = new AcGe.Vector3d(0, 0, 1),
            ["bottom"] = new AcGe.Vector3d(0, 0, -1),
            ["front"] = new AcGe.Vector3d(0, -1, 0),
            ["back"] = new AcGe.Vector3d(0, 1, 0),
            ["left"] = new AcGe.Vector3d(-1, 0, 0),
            ["right"] = new AcGe.Vector3d(1, 0, 0),
            ["sw_iso"] = new AcGe.Vector3d(-1, -1, 1),
            ["se_iso"] = new AcGe.Vector3d(1, -1, 1),
            ["ne_iso"] = new AcGe.Vector3d(1, 1, 1),
            ["nw_iso"] = new AcGe.Vector3d(-1, 1, 1),
        };

        private static readonly Dictionary<string, string> VisualStyles = new(StringComparer.OrdinalIgnoreCase)
        {
            ["2d_wireframe"] = "_2", ["wireframe"] = "_W", ["hidden"] = "_H", ["realistic"] = "_R",
            ["conceptual"] = "_C", ["shaded"] = "_S", ["shaded_edges"] = "_E", ["xray"] = "_X",
        };

        public static JsonNode SelectObjects(Params p)
        {
            List<FilerObject> objects = Objects.GetMany(p.StrList("handles"));
            AcId[] ids = objects.Select(Objects.CadId).ToArray();
            AcEd.Editor ed = As.Doc.Editor;
            ed.SetImpliedSelection(ids);
            if (p.Bool("zoom", true)) ZoomToObjects(ed, objects);
            return new JsonObject { ["selected"] = ids.Length };
        }

        public static JsonNode SetView(Params p)
        {
            ApplyView(p);
            return new JsonObject { ["view"] = p.Str("direction") ?? "unchanged", ["zoom"] = p.Str("zoom") ?? "extents" };
        }

        /// <summary>Direction / zoom / visual style; must run with the document locked (Access.Read).</summary>
        private static void ApplyView(Params p)
        {
            AcDoc doc = As.Doc;
            AcEd.Editor ed = doc.Editor;
            if (p.Has("direction"))
            {
                AcGe.Vector3d dir;
                if (Directions.TryGetValue(p.Str("direction").Replace(" ", "_"), out AcGe.Vector3d preset)) dir = preset;
                else
                {
                    var v = p.VecOpt("direction");
                    dir = new AcGe.Vector3d(v.x, v.y, v.z);
                }
                using AcDb.ViewTableRecord view = ed.GetCurrentView();
                view.ViewDirection = dir;
                view.ViewTwist = 0;
                ed.SetCurrentView(view);
            }

            string zoom = p.Str("zoom") ?? "extents";
            if (p.Has("zoom_handles"))
                ZoomToObjects(ed, Objects.GetMany(p.StrList("zoom_handles")));
            else if (p.Obj("zoom_box") is Params box)
            {
                Autodesk.AdvanceSteel.Geometry.Point3d a = box.Point("min"), b = box.Point("max");
                ZoomWindow(ed, new AcGe.Point3d(Math.Min(a.x, b.x), Math.Min(a.y, b.y), Math.Min(a.z, b.z)),
                               new AcGe.Point3d(Math.Max(a.x, b.x), Math.Max(a.y, b.y), Math.Max(a.z, b.z)), 1.05);
            }
            else if (zoom == "extents")
            {
                List<FilerObject> all = Objects.All(Objects.Physical).ToList();
                if (all.Count > 0) ZoomToObjects(ed, all);
                else
                {
                    // No steel yet (e.g. only a scan and lines): fit everything in the drawing.
                    doc.Database.UpdateExt(true);
                    if (doc.Database.Extmax.X > doc.Database.Extmin.X)
                        ZoomWindow(ed, doc.Database.Extmin, doc.Database.Extmax);
                }
            }

            if (p.Has("direction") || p.Has("zoom_box"))
                ApplyClipping(ed, p.Bool("clip_to_box", false) ? p.Obj("zoom_box") : null);

            if (p.Has("visual_style"))
            {
                if (!VisualStyles.TryGetValue(p.Str("visual_style"), out string option))
                    throw new McpException("visual_style must be one of: " + string.Join(", ", VisualStyles.Keys));
                doc.SendStringToExecute($"_.VSCURRENT {option} ", true, false, false);
            }
        }

        /// <summary>
        /// Front/back clipping to the depth of the box along the view direction (a section, e.g. through a
        /// point cloud); null box switches clipping off.
        /// </summary>
        private static void ApplyClipping(AcEd.Editor ed, Params box)
        {
            using AcDb.ViewTableRecord view = ed.GetCurrentView();
            if (box == null)
            {
                if (!view.FrontClipEnabled && !view.BackClipEnabled) return;
                view.FrontClipEnabled = false;
                view.BackClipEnabled = false;
            }
            else
            {
                Autodesk.AdvanceSteel.Geometry.Point3d a = box.Point("min"), b = box.Point("max");
                AcGe.Vector3d d = view.ViewDirection.GetNormal();
                double near = double.MinValue, far = double.MaxValue;
                foreach (double x in new[] { a.x, b.x })
                    foreach (double y in new[] { a.y, b.y })
                        foreach (double z in new[] { a.z, b.z })
                        {
                            double s = (new AcGe.Point3d(x, y, z) - view.Target).DotProduct(d);
                            near = Math.Max(near, s);
                            far = Math.Min(far, s);
                        }
                view.FrontClipAtEye = false;
                view.FrontClipEnabled = true;
                view.FrontClipDistance = near;
                view.BackClipEnabled = true;
                view.BackClipDistance = far;
            }
            ed.SetCurrentView(view);
        }

        private static void ZoomToObjects(AcEd.Editor ed, IEnumerable<FilerObject> objects)
        {
            var corners = new List<AcGe.Point3d>();
            foreach (FilerObject o in objects)
            {
                if (o is not ConstructionElement ce) continue;
                try
                {
                    AsExtents e = ce.GeomExtents;
                    if (!e.IsValid) continue;
                    corners.Add(new AcGe.Point3d(e.MinPoint.x, e.MinPoint.y, e.MinPoint.z));
                    corners.Add(new AcGe.Point3d(e.MaxPoint.x, e.MaxPoint.y, e.MaxPoint.z));
                }
                catch (Exception) { }
            }
            if (corners.Count == 0) return;
            ZoomWindow(ed,
                new AcGe.Point3d(corners.Min(c => c.X), corners.Min(c => c.Y), corners.Min(c => c.Z)),
                new AcGe.Point3d(corners.Max(c => c.X), corners.Max(c => c.Y), corners.Max(c => c.Z)));
        }

        /// <summary>Fits a WCS box into the current view (all 8 corners projected to display coordinates).</summary>
        private static void ZoomWindow(AcEd.Editor ed, AcGe.Point3d min, AcGe.Point3d max, double margin = 1.15)
        {
            using AcDb.ViewTableRecord view = ed.GetCurrentView();
            AcGe.Matrix3d worldToEye =
                (AcGe.Matrix3d.Rotation(-view.ViewTwist, view.ViewDirection, view.Target) *
                 AcGe.Matrix3d.Displacement(view.Target - AcGe.Point3d.Origin) *
                 AcGe.Matrix3d.PlaneToWorld(view.ViewDirection)).Inverse();

            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (double x in new[] { min.X, max.X })
                foreach (double y in new[] { min.Y, max.Y })
                    foreach (double z in new[] { min.Z, max.Z })
                    {
                        AcGe.Point3d q = new AcGe.Point3d(x, y, z).TransformBy(worldToEye);
                        minX = Math.Min(minX, q.X); maxX = Math.Max(maxX, q.X);
                        minY = Math.Min(minY, q.Y); maxY = Math.Max(maxY, q.Y);
                    }

            double width = Math.Max((maxX - minX) * margin, 100);
            double height = Math.Max((maxY - minY) * margin, 100);
            double aspect = view.Width / view.Height;
            if (width / height > aspect) height = width / aspect;
            else width = height * aspect;
            view.CenterPoint = new AcGe.Point2d((minX + maxX) / 2, (minY + maxY) / 2);
            view.Width = width;
            view.Height = height;
            ed.SetCurrentView(view);
        }

        public static JsonNode CaptureView(Params p)
        {
            if (p.Has("direction") || p.Has("zoom") || p.Has("zoom_handles") || p.Has("zoom_box") || p.Has("visual_style") || p.Has("clip_to_box"))
                As.Run(Access.Read, () => { ApplyView(p); return 0; });

            int width = Math.Clamp(p.Int("width", 1280), 200, 3840);
            int height = Math.Clamp(p.Int("height", 800), 200, 2160);
            AcDoc doc = As.Doc;
            try { doc.Editor.UpdateScreen(); } catch (Exception) { }

            // The viewport snapshot shows what the user sees (point clouds, visual style); the preview
            // renderer is the fallback but draws only ordinary entities.
            Bitmap captured = ViewportSnapshot(doc);
            string source = "viewport";
            if (captured == null)
            {
                captured = Autodesk.AutoCAD.ApplicationServices.DocumentExtension.CapturePreviewImage(doc, (uint)width, (uint)height);
                source = "preview (point clouds not shown)";
            }
            if (captured == null) throw new McpException("Advance Steel returned no image (is the model space visible?).");
            using Bitmap image = captured.Width > width
                ? new Bitmap(captured, width, Math.Max(1, (int)Math.Round(captured.Height * (double)width / captured.Width)))
                : captured;
            if (!ReferenceEquals(image, captured)) captured.Dispose();
            using var png = new MemoryStream();
            image.Save(png, ImageFormat.Png);

            string path = p.Str("save_to");
            if (!string.IsNullOrWhiteSpace(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                File.WriteAllBytes(path, png.ToArray());
            }
            return new JsonObject
            {
                ["width"] = image.Width,
                ["height"] = image.Height,
                ["source"] = source,
                ["png_base64"] = Convert.ToBase64String(png.ToArray()),
                ["saved_to"] = path,
            };
        }

        private static Bitmap ViewportSnapshot(AcDoc doc)
        {
            try
            {
                int viewport = Convert.ToInt32(AcApp.GetSystemVariable("CVPORT"));
                var view = doc.GraphicsManager.GetCurrentAcGsView(viewport);
                if (view == null) return null;
                System.Windows.Size size = doc.Window.DeviceIndependentSize;
                return view.GetSnapshot(new Rectangle(0, 0, (int)size.Width, (int)size.Height));
            }
            catch (Exception) { return null; }
        }

        public static JsonNode SendCommand(Params p)
        {
            string command = p.RequireStr("command");
            if (!command.EndsWith(" ") && !command.EndsWith("\n")) command += "\n";
            As.Doc.SendStringToExecute(command, true, false, p.Bool("echo", true));
            return new JsonObject
            {
                ["queued"] = command.TrimEnd(),
                ["note"] = "The command runs after this call returns. Commands that open dialogs wait for the user.",
            };
        }
    }
}
