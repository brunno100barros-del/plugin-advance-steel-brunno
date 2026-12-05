// Portado do AdvancedSteelMCP (https://github.com/Shame625/AdvancedSteelMCP), licença MIT. Ver THIRD-PARTY-NOTICES.md.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using Autodesk.AdvanceSteel.DocumentManagement;
using Autodesk.AdvanceSteel.Geometry;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcDoc = Autodesk.AutoCAD.ApplicationServices.Document;

namespace Pasb.Diagnostics.AdvanceSteel.Edicao
{
    /// <summary>An error meant for the caller (shown without a stack trace).</summary>
    internal sealed class McpException : Exception
    {
        public McpException(string message) : base(message) { }
    }

    internal enum Access { None, Read, Write }

    /// <summary>Typed access to the JSON parameters of a request.</summary>
    internal sealed class Params
    {
        private readonly JsonObject _o;

        public Params(string json)
        {
            _o = string.IsNullOrWhiteSpace(json) ? new JsonObject() : JsonNode.Parse(json) as JsonObject ?? new JsonObject();
        }

        public Params(JsonObject o) => _o = o ?? new JsonObject();

        public IEnumerable<string> Keys => _o.Select(kv => kv.Key).ToList();

        public bool Has(string key) => _o.TryGetPropertyValue(key, out JsonNode n) && n != null;

        public JsonNode Node(string key) => _o.TryGetPropertyValue(key, out JsonNode n) ? n : null;

        public Params Obj(string key) => Node(key) is JsonObject o ? new Params(o) : null;

        public string Str(string key, string def = null)
        {
            JsonNode n = Node(key);
            if (n == null) return def;
            if (n is JsonValue v)
                return v.TryGetValue(out string s) ? s : v.ToJsonString().Trim('"');
            return n.ToJsonString();
        }

        public string RequireStr(string key) =>
            string.IsNullOrWhiteSpace(Str(key)) ? throw new McpException($"Missing required parameter '{key}'.") : Str(key);

        public double? NumOpt(string key)
        {
            JsonNode n = Node(key);
            if (n == null) return null;
            if (n is JsonValue v)
            {
                if (v.TryGetValue(out double d)) return d;
                if (v.TryGetValue(out string s) &&
                    double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
            }
            throw new McpException($"Parameter '{key}' must be a number.");
        }

        public double Num(string key, double def) => NumOpt(key) ?? def;

        public double RequireNum(string key) => NumOpt(key) ?? throw new McpException($"Missing required number '{key}'.");

        public int Int(string key, int def) => (int)Math.Round(Num(key, def));

        public bool Bool(string key, bool def)
        {
            if (Node(key) is not JsonValue v) return def;
            if (v.TryGetValue(out bool b)) return b;
            if (v.TryGetValue(out double d)) return d != 0;
            if (v.TryGetValue(out string s)) return s.Trim().ToLowerInvariant() is "true" or "1" or "yes" or "da";
            return def;
        }

        public List<string> StrList(string key)
        {
            JsonNode n = Node(key);
            if (n == null) return new List<string>();
            if (n is JsonArray a)
                return a.Where(x => x != null)
                        .Select(x => x is JsonValue v && v.TryGetValue(out string s) ? s : x.ToJsonString().Trim('"'))
                        .Where(s => s.Length > 0).ToList();
            return Str(key).Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        }

        public Point3d PointOpt(string key) => Node(key) is JsonNode n ? Geo.ParsePoint(n, key) : null;

        public Point3d Point(string key) =>
            PointOpt(key) ?? throw new McpException($"Missing point '{key}' (use [x, y, z] in mm).");

        public Vector3d VecOpt(string key) => Node(key) is JsonNode n ? Geo.ParseVector(n, key) : null;

        public List<Point3d> Points(string key)
        {
            if (Node(key) is not JsonArray a || a.Count == 0)
                throw new McpException($"Missing '{key}': expected a list of points [[x, y, z], ...].");
            return a.Select((x, i) => Geo.ParsePoint(x, $"{key}[{i}]")).ToList();
        }
    }

    internal static class Geo
    {
        public static Point3d ParsePoint(JsonNode n, string what)
        {
            double[] c = Coords(n, what);
            return new Point3d(c[0], c[1], c.Length > 2 ? c[2] : 0);
        }

        public static Vector3d ParseVector(JsonNode n, string what)
        {
            if (n is JsonValue s && s.TryGetValue(out string axis))
            {
                switch (axis.Trim().ToLowerInvariant())
                {
                    case "x": case "+x": return new Vector3d(1, 0, 0);
                    case "-x": return new Vector3d(-1, 0, 0);
                    case "y": case "+y": return new Vector3d(0, 1, 0);
                    case "-y": return new Vector3d(0, -1, 0);
                    case "z": case "+z": return new Vector3d(0, 0, 1);
                    case "-z": return new Vector3d(0, 0, -1);
                }
            }
            double[] c = Coords(n, what);
            var v = new Vector3d(c[0], c[1], c.Length > 2 ? c[2] : 0);
            if (v.GetLength() < 1e-9) throw new McpException($"'{what}' must not be a zero vector.");
            return v.Normalize();
        }

        private static double[] Coords(JsonNode n, string what)
        {
            try
            {
                if (n is JsonArray a && (a.Count == 2 || a.Count == 3))
                    return a.Select(x => x.GetValue<double>()).ToArray();
                if (n is JsonObject o)
                    return new[] { o["x"].GetValue<double>(), o["y"].GetValue<double>(), o["z"]?.GetValue<double>() ?? 0 };
                if (n is JsonValue v && v.TryGetValue(out string s))
                {
                    double[] parts = s.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(t => double.Parse(t, CultureInfo.InvariantCulture)).ToArray();
                    if (parts.Length is 2 or 3) return parts;
                }
            }
            catch (Exception) { }
            throw new McpException($"'{what}' must be a point/vector like [x, y, z] (mm).");
        }

        public static Vector3d Clone(Vector3d v) => new Vector3d(v.x, v.y, v.z);

        /// <summary>Orthonormal x/y in the plane with the given normal, keeping the hint for x when possible.</summary>
        public static (Vector3d x, Vector3d y) Frame(Vector3d normal, Vector3d xHint)
        {
            Vector3d n = Clone(normal).Normalize();
            Vector3d hint = xHint != null ? Clone(xHint) : null;
            if (hint == null || hint.GetLength() < 1e-9 || Math.Abs(Clone(hint).Normalize().DotProduct(n)) > 0.999)
                hint = Math.Abs(n.z) < 0.9 ? new Vector3d(0, 0, 1).CrossProduct(n) : new Vector3d(1, 0, 0);
            Vector3d y = n.CrossProduct(hint).Normalize();
            Vector3d x = y.CrossProduct(n).Normalize();
            return (x, y);
        }

        /// <summary>Newell normal of a polygon (works for any vertex order, ignores collinear runs).</summary>
        public static Vector3d PolygonNormal(IList<Point3d> pts)
        {
            double nx = 0, ny = 0, nz = 0;
            for (int i = 0; i < pts.Count; i++)
            {
                Point3d a = pts[i], b = pts[(i + 1) % pts.Count];
                nx += (a.y - b.y) * (a.z + b.z);
                ny += (a.z - b.z) * (a.x + b.x);
                nz += (a.x - b.x) * (a.y + b.y);
            }
            var v = new Vector3d(nx, ny, nz);
            if (v.GetLength() < 1e-9) throw new McpException("Polygon points are collinear; cannot determine a plane.");
            return v.Normalize();
        }

        public static double R(double d, int digits = 3) => double.IsFinite(d) ? Math.Round(d, digits) : 0;

        public static JsonArray J(Point3d p) => p == null ? null : new JsonArray(R(p.x), R(p.y), R(p.z));

        public static JsonArray J(Vector3d v) => v == null ? null : new JsonArray(R(v.x, 6), R(v.y, 6), R(v.z, 6));
    }

    internal static class Json
    {
        /// <summary>Sets j[key] = getter(); swallows API errors so one bad property never kills a description.</summary>
        public static void Try(JsonObject j, string key, Func<JsonNode> getter)
        {
            try
            {
                JsonNode value = getter();
                if (value != null) j[key] = value;
            }
            catch (Exception) { }
        }

        public static JsonArray Array(IEnumerable<JsonNode> items)
        {
            var a = new JsonArray();
            foreach (JsonNode n in items) a.Add(n);
            return a;
        }

        public static JsonArray Strings(IEnumerable<string> items) => Array(items.Select(s => (JsonNode)s));
    }

    /// <summary>Document locking + Advance Steel transaction around every request.</summary>
    internal static class As
    {
        public static AcDoc Doc =>
            AcApp.DocumentManager.MdiActiveDocument ?? throw new McpException("No drawing is open in Advance Steel.");

        public static T Run<T>(Access access, Func<T> body)
        {
            if (access == Access.None) return body();
            AcDoc doc = Doc;
            using (doc.LockDocument())
            using (var transaction = new DocumentAccess(null, access == Access.Read))
            {
                T result = body();
                if (access == Access.Write) transaction.Commit();
                return result;
            }
        }

        /// <summary>Runs a write block that can be rolled back (used by scripts with dry_run).</summary>
        public static T RunWithRollback<T>(bool rollback, Func<T> body)
        {
            AcDoc doc = Doc;
            using (doc.LockDocument())
            using (var transaction = new DocumentAccess(null, false))
            {
                T result = body();
                if (rollback) transaction.DiscardAllChanges();
                else transaction.Commit();
                return result;
            }
        }

        public static void RefreshGraphics()
        {
            try { Autodesk.AdvanceSteel.Utils.Utils.EnsureGraphicsUpdate(); } catch (Exception) { }
            try { AcApp.DocumentManager.MdiActiveDocument?.Editor.UpdateScreen(); } catch (Exception) { }
        }
    }
}
