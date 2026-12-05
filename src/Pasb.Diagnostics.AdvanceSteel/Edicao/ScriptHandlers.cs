// Portado do AdvancedSteelMCP (https://github.com/Shame625/AdvancedSteelMCP), licença MIT. Ver THIRD-PARTY-NOTICES.md.
#nullable disable
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using Autodesk.AdvanceSteel.CADAccess;
using Autodesk.AdvanceSteel.Geometry;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcGe = Autodesk.AutoCAD.Geometry;
using AsId = Autodesk.AdvanceSteel.CADLink.Database.ObjectId;

namespace Pasb.Diagnostics.AdvanceSteel.Edicao
{
    /// <summary>What a run_csharp script sees as <c>ctx</c>.</summary>
    public sealed class ScriptContext
    {
        public List<string> Output { get; } = new();

        public Autodesk.AutoCAD.ApplicationServices.Document Doc => AcApp.DocumentManager.MdiActiveDocument;

        public Autodesk.AutoCAD.EditorInput.Editor Ed => Doc.Editor;

        public void Log(object value) => Output.Add(value is string s ? s : ScriptHandlers.ToJson(value)?.ToJsonString() ?? "null");

        /// <summary>Advance Steel object by handle (throws if missing).</summary>
        public FilerObject Get(string handle) => Objects.Get(handle);

        /// <summary>Model objects; categories: beam, plate, bolts, anchors, weld, special_part, connector, feature, joint, grid, user_point.</summary>
        public List<FilerObject> All(params string[] categories) =>
            Objects.All(categories.Length == 0 ? Objects.Physical : Objects.NormalizeCategories(categories)).ToList();

        public Point3d P(double x, double y, double z = 0) => new Point3d(x, y, z);

        public Vector3d V(double x, double y, double z) => new Vector3d(x, y, z);

        public string Describe(FilerObject o) => Objects.Details(o).ToJsonString();

        public string Profile(string nameOrFull, string sectionType = null) => Profiles.Resolve(nameOrFull, sectionType);
    }

    internal static class ScriptHandlers
    {
        private const string Prologue = @"using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Autodesk.AdvanceSteel.CADAccess;
using Autodesk.AdvanceSteel.ConstructionTypes;
using Autodesk.AdvanceSteel.DocumentManagement;
using Autodesk.AdvanceSteel.Geometry;
using Autodesk.AdvanceSteel.Modelling;
using Autodesk.AdvanceSteel.Profiles;
using AsObjectId = Autodesk.AdvanceSteel.CADLink.Database.ObjectId;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcDb = Autodesk.AutoCAD.DatabaseServices;
using AcEd = Autodesk.AutoCAD.EditorInput;
using AcGe = Autodesk.AutoCAD.Geometry;
using Pasb.Diagnostics.AdvanceSteel.Edicao;
public static class McpScript
{
    public static object Run(ScriptContext ctx)
    {
#line 1
";

        private const string Epilogue = @"
#line hidden
        return null;
    }
}
";

        private static List<MetadataReference> _references;
        private static int _referencedAssemblyCount;

        public static JsonNode RunCSharp(Params p)
        {
            string code = p.RequireStr("code");
            bool dryRun = p.Bool("dry_run", false);
            string usings = string.Concat(p.StrList("usings").Select(u => u.TrimStart().StartsWith("using ") ? u + "\n" : $"using {u};\n"));
            string source = usings + Prologue + code + Epilogue;

            SyntaxTree tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest), path: "script.cs");
            CSharpCompilation compilation = CSharpCompilation.Create(
                "McpScript_" + Guid.NewGuid().ToString("N"), new[] { tree }, References(),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release,
                                             allowUnsafe: true, platform: Platform.X64));

            using var image = new MemoryStream();
            var emitted = compilation.Emit(image);
            if (!emitted.Success)
            {
                IEnumerable<string> errors = emitted.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error).Take(15)
                    .Select(d => $"line {d.Location.GetMappedLineSpan().StartLinePosition.Line + 1}: {d.GetMessage()}");
                throw new McpException("C# compilation failed:\n" + string.Join("\n", errors));
            }

            image.Position = 0;
            var context = new ScriptLoadContext();
            var ctx = new ScriptContext();
            try
            {
                MethodInfo run = context.LoadFromStream(image).GetType("McpScript").GetMethod("Run");
                JsonNode result = As.RunWithRollback(dryRun, () =>
                {
                    try { return ToJson(run.Invoke(null, new object[] { ctx })); }
                    catch (TargetInvocationException ex) when (ex.InnerException != null)
                    {
                        string log = ctx.Output.Count > 0 ? "\nOutput before the error:\n" + string.Join("\n", ctx.Output) : "";
                        throw new McpException($"Script failed (all its changes were rolled back): {ex.InnerException.GetType().Name}: " +
                                               ex.InnerException.Message + "\n" + FirstScriptFrame(ex.InnerException) + log);
                    }
                });
                if (!dryRun) As.RefreshGraphics();
                return new JsonObject { ["result"] = result, ["output"] = Json.Strings(ctx.Output), ["dry_run"] = dryRun };
            }
            finally
            {
                context.Unload();
            }
        }

        private static string FirstScriptFrame(Exception ex) =>
            ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("script.cs"))?.Trim() ?? "";

        /// <summary>Everything loaded in Advance Steel (AutoCAD, Advance Steel, framework) plus the Core itself.</summary>
        private static List<MetadataReference> References()
        {
            // AppDomain-wide: Advance Steel loads its managed API with LoadFile, i.e. outside the default context.
            Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
            if (_references != null && _referencedAssemblyCount == loaded.Length) return _references;

            var refs = new Dictionary<string, MetadataReference>(StringComparer.OrdinalIgnoreCase);
            void AddFile(string name, string path)
            {
                if (refs.ContainsKey(name) || string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                try { refs[name] = MetadataReference.CreateFromFile(path); } catch (Exception) { }
            }

            string framework = Path.GetDirectoryName(typeof(object).Assembly.Location);
            foreach (string facade in new[] { "netstandard", "mscorlib", "System.Runtime", "System.Collections", "System.Linq", "System.Core", "System" })
                AddFile(facade, Path.Combine(framework, facade + ".dll"));
            foreach (Assembly a in loaded)
                if (!a.IsDynamic) AddFile(a.GetName().Name, a.Location);
            // The whole Advance Steel managed API, even parts nothing has loaded yet.
            string advs = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? "", "ADVS");
            if (Directory.Exists(advs))
                foreach (string file in Directory.GetFiles(advs, "AS*Mgd.dll").Append(Path.Combine(advs, "ASNetRuntime.dll")))
                    AddFile(Path.GetFileNameWithoutExtension(file), file);
            AddFile(typeof(ScriptContext).Assembly.GetName().Name, typeof(ScriptContext).Assembly.Location);

            _references = refs.Values.ToList();
            _referencedAssemblyCount = loaded.Length;
            return _references;
        }

        private sealed class ScriptLoadContext : AssemblyLoadContext
        {
            public ScriptLoadContext() : base("Pasb.Script", isCollectible: true) { }

            protected override Assembly Load(AssemblyName name) =>
                name.Name == typeof(ScriptContext).Assembly.GetName().Name ? typeof(ScriptContext).Assembly : null;
        }

        /// <summary>Best-effort conversion of script results to JSON.</summary>
        internal static JsonNode ToJson(object value, int depth = 0)
        {
            switch (value)
            {
                case null: return null;
                case JsonNode node: return node;
                case string s: return s;
                case bool b: return b;
                case byte or short or int or long or uint or ushort: return Convert.ToInt64(value);
                case float or double or decimal: return Geo.R(Convert.ToDouble(value), 6);
                case Enum e: return e.ToString();
                case FilerObject o: return Objects.Summary(o);
                case Point3d pt: return Geo.J(pt);
                case Vector3d v: return Geo.J(v);
                case AsId id: return id.IsNull() ? null : id.Handle;
                case AcGe.Point3d ap: return new JsonArray(Geo.R(ap.X), Geo.R(ap.Y), Geo.R(ap.Z));
                case AcGe.Vector3d av: return new JsonArray(Geo.R(av.X, 6), Geo.R(av.Y, 6), Geo.R(av.Z, 6));
                case IDictionary dict when depth < 5:
                {
                    var o = new JsonObject();
                    foreach (DictionaryEntry kv in dict) o[kv.Key.ToString() ?? ""] = ToJson(kv.Value, depth + 1);
                    return o;
                }
                case IEnumerable items when depth < 5:
                {
                    var a = new JsonArray();
                    foreach (object item in items)
                    {
                        if (a.Count >= 2000) { a.Add("...truncated at 2000 items"); break; }
                        a.Add(ToJson(item, depth + 1));
                    }
                    return a;
                }
                default:
                    return depth < 5 && IsPlainData(value.GetType()) ? Members(value, depth) : value.ToString();
            }
        }

        /// <summary>Anonymous objects, tuples and records a script returns (not API objects with native pointers).</summary>
        private static bool IsPlainData(Type t) =>
            t.Name.Contains("AnonymousType") || t.FullName?.StartsWith("System.ValueTuple") == true ||
            t.Assembly.GetName().Name?.StartsWith("McpScript_") == true;

        private static JsonObject Members(object value, int depth)
        {
            var o = new JsonObject();
            Type t = value.GetType();
            foreach (PropertyInfo prop in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (prop.GetIndexParameters().Length > 0 || prop.PropertyType.IsPointer) continue;
                try { o[prop.Name] = ToJson(prop.GetValue(value), depth + 1); }
                catch (Exception ex) { o[prop.Name] = "<" + (ex.InnerException ?? ex).Message + ">"; }
            }
            foreach (FieldInfo field in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (field.FieldType.IsPointer) continue;
                o[field.Name] = ToJson(field.GetValue(value), depth + 1);
            }
            return o;
        }

        // ---------------------------------------------------------------- API discovery

        public static JsonNode ApiHelp(Params p)
        {
            string query = p.RequireStr("type").Trim();
            string memberFilter = p.Str("member");
            IEnumerable<Type> types = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsDynamic && a.GetName().Name is string n &&
                            (n.StartsWith("AS", StringComparison.Ordinal) || n.StartsWith("ac", StringComparison.OrdinalIgnoreCase) ||
                             n.StartsWith("DotNetRoots", StringComparison.Ordinal)))
                .SelectMany(a => { try { return a.GetExportedTypes(); } catch (Exception) { return Type.EmptyTypes; } });

            List<Type> exact = types.Where(t => t.FullName == query || t.Name.Equals(query, StringComparison.OrdinalIgnoreCase)).Take(5).ToList();
            if (exact.Count == 0)
            {
                List<string> similar = types.Where(t => t.FullName?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                                            .Select(t => t.FullName).Distinct().OrderBy(n => n).Take(60).ToList();
                return new JsonObject { ["matches"] = Json.Strings(similar), ["hint"] = "Call again with one of these full names." };
            }
            return new JsonObject { ["types"] = Json.Array(exact.Select(t => (JsonNode)DescribeType(t, memberFilter))) };
        }

        private static JsonObject DescribeType(Type t, string memberFilter)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            bool Keep(string name) => string.IsNullOrEmpty(memberFilter) || name.IndexOf(memberFilter, StringComparison.OrdinalIgnoreCase) >= 0;
            string Name(Type x) => x == null ? "void" : x.IsGenericType
                ? x.Name.Split('`')[0] + "<" + string.Join(",", x.GetGenericArguments().Select(Name)) + ">"
                : x.IsNested ? Name(x.DeclaringType) + "." + x.Name : x.Name;
            string Params(ParameterInfo[] ps) => string.Join(", ", ps.Select(pi =>
                (pi.IsOut ? "out " : pi.ParameterType.IsByRef ? "ref " : "") +
                Name(pi.ParameterType.IsByRef ? pi.ParameterType.GetElementType() : pi.ParameterType) + " " + pi.Name));

            var j = new JsonObject
            {
                ["type"] = t.FullName,
                ["kind"] = t.IsEnum ? "enum" : t.IsInterface ? "interface" : t.IsValueType ? "struct" : "class",
                ["base"] = t.BaseType != null && t.BaseType != typeof(object) ? t.BaseType.FullName : null,
            };
            if (t.IsEnum)
            {
                j["values"] = Json.Strings(Enum.GetNames(t).Select(n => $"{n} = {Convert.ToInt64(Enum.Parse(t, n))}"));
                return j;
            }
            j["constructors"] = Json.Strings(t.GetConstructors().Select(c => $"new {t.Name}({Params(c.GetParameters())})"));
            j["properties"] = Json.Strings(t.GetProperties(flags).Where(pr => Keep(pr.Name)).Select(pr =>
                $"{Name(pr.PropertyType)} {pr.Name} {{{(pr.CanRead ? " get;" : "")}{(pr.CanWrite && pr.GetSetMethod() != null ? " set;" : "")} }}"));
            j["methods"] = Json.Strings(t.GetMethods(flags).Where(m => !m.IsSpecialName && Keep(m.Name)).Select(m =>
                $"{(m.IsStatic ? "static " : "")}{Name(m.ReturnType)} {m.Name}({Params(m.GetParameters())})").Distinct());
            j["nested_types"] = Json.Strings(t.GetNestedTypes().Select(n => n.FullName));
            j["note"] = "Members are those declared on this type; see 'base' for inherited ones.";
            return j;
        }
    }
}
