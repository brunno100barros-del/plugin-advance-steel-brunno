using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pasb.Steel
{
    /// <summary>
    /// The contract the Loader calls (on the AutoCAD main thread). Each method declares where it runs
    /// (command/application/none) and what Advance Steel access it needs (none/read/write); write requests
    /// run inside one DocumentAccess, so a failure rolls back everything that request changed.
    /// </summary>
    public static class Entry
    {
        private sealed record Handler(string Mode, Access Access, Func<Params, JsonNode> Run);

        private static readonly Dictionary<string, Handler> Handlers = new(StringComparer.OrdinalIgnoreCase);

        private static readonly JsonSerializerOptions Output = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        static Entry()
        {
            // query
            Add("status", "application", Access.Read, QueryHandlers.Status);
            Add("list_objects", "application", Access.Read, QueryHandlers.ListObjects);
            Add("get_objects", "application", Access.Read, QueryHandlers.GetObjects);
            Add("get_selection", "application", Access.Read, QueryHandlers.GetSelection);
            Add("model_summary", "application", Access.Read, QueryHandlers.ModelSummary);
            Add("bill_of_materials", "application", Access.Read, QueryHandlers.BillOfMaterials);
            // create
            Add("create_beam", "command", Access.Write, CreateHandlers.CreateBeam);
            Add("create_plate", "command", Access.Write, CreateHandlers.CreatePlate);
            Add("create_bolts", "command", Access.Write, CreateHandlers.CreateBolts);
            Add("create_anchors", "command", Access.Write, CreateHandlers.CreateAnchors);
            Add("create_weld", "command", Access.Write, CreateHandlers.CreateWeld);
            // modify
            Add("set_properties", "command", Access.Write, ModifyHandlers.SetProperties);
            Add("transform_objects", "command", Access.Write, ModifyHandlers.Transform);
            Add("copy_objects", "command", Access.None, ModifyHandlers.Copy);
            Add("delete_objects", "command", Access.Write, ModifyHandlers.Delete);
            Add("add_beam_feature", "command", Access.Write, ModifyHandlers.AddBeamFeature);
            Add("run_numbering", "command", Access.None, ModifyHandlers.RunNumbering);
            // view / interaction
            Add("select_objects", "application", Access.Read, ViewHandlers.SelectObjects);
            Add("set_view", "application", Access.Read, ViewHandlers.SetView);
            Add("capture_view", "application", Access.None, ViewHandlers.CaptureView);
            Add("send_command", "application", Access.None, ViewHandlers.SendCommand);
            // detail sheets (the drawing .dwg): read the views, add native Advance Steel dimensions
            Add("read_sheet_view", "application", Access.Read, SheetHandlers.ReadSheetView);
            Add("dimension_sheet", "command", Access.None, SheetHandlers.DimensionSheet);
            // Advance Steel databases (profiles, materials, bolts...)
            Add("list_databases", "none", Access.None, DatabaseHandlers.ListDatabases);
            Add("db_query", "none", Access.None, DatabaseHandlers.Query);
            Add("search_profiles", "none", Access.None, DatabaseHandlers.SearchProfiles);
            // escape hatch
            Add("run_csharp", "command", Access.None, ScriptHandlers.RunCSharp);
            Add("api_help", "none", Access.None, ScriptHandlers.ApiHelp);
        }

        private static void Add(string name, string mode, Access access, Func<Params, JsonNode> run) =>
            Handlers[name] = new Handler(mode, access, run);

        public static string Mode(string method) => Handlers.TryGetValue(method, out Handler h) ? h.Mode : "none";

        public static string Invoke(string method, string paramsJson)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                if (!Handlers.TryGetValue(method, out Handler handler))
                    throw new McpException($"Unknown method '{method}'. Known: {string.Join(", ", Handlers.Keys.OrderBy(k => k))}");
                var p = new Params(paramsJson);
                JsonNode result = As.Run(handler.Access, () => handler.Run(p));
                if (handler.Access == Access.Write || handler.Mode == "command") As.RefreshGraphics();
                return new JsonObject { ["ok"] = true, ["result"] = result, ["ms"] = clock.ElapsedMilliseconds }.ToJsonString(Output);
            }
            catch (Exception ex)
            {
                return Error(ex).ToJsonString(Output);
            }
        }

        internal static JsonObject Error(Exception ex)
        {
            while (ex is TargetInvocationException { InnerException: not null } || ex is AggregateException { InnerException: not null })
                ex = ex.InnerException;
            string message = ex.Message;
            if (ex is Autodesk.AdvanceSteel.Exceptions.ASAPIException)
                message = $"Advance Steel API error (code 0x{ex.HResult:X8}): {ex.Message}";
            var error = new JsonObject { ["ok"] = false, ["error"] = message, ["type"] = ex.GetType().Name };
            if (ex is not McpException)
                error["detail"] = ex.StackTrace?.Split('\n').Take(8).Aggregate("", (a, b) => a + b.Trim() + "\n");
            return error;
        }
    }
}
