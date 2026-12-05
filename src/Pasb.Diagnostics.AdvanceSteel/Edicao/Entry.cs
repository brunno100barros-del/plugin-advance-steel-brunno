// Portado do AdvancedSteelMCP (https://github.com/Shame625/AdvancedSteelMCP), licença MIT. Ver THIRD-PARTY-NOTICES.md.
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;

namespace Pasb.Diagnostics.AdvanceSteel.Edicao
{
    /// <summary>
    /// Ferramentas de edição do Conector IA. Cada método diz onde roda (command/application/none) e que acesso
    /// ao Advance Steel precisa (none/read/write). Pedidos de escrita rodam dentro de um DocumentAccess:
    /// se algo falhar, tudo o que aquele pedido alterou é desfeito.
    /// O nome do método é o da ferramenta MCP sem o prefixo "pasb_" (ex.: pasb_create_beam -> create_beam).
    /// </summary>
    public static class Entry
    {
        private sealed record Handler(string Mode, Access Access, Func<Params, JsonNode> Run);

        private static readonly Dictionary<string, Handler> Handlers = new(StringComparer.OrdinalIgnoreCase);

        static Entry()
        {
            // consulta
            Add("status", "application", Access.Read, QueryHandlers.Status);
            Add("list_objects", "application", Access.Read, QueryHandlers.ListObjects);
            Add("get_objects", "application", Access.Read, QueryHandlers.GetObjects);
            Add("get_selection", "application", Access.Read, QueryHandlers.GetSelection);
            Add("model_summary", "application", Access.Read, QueryHandlers.ModelSummary);
            Add("bill_of_materials", "application", Access.Read, QueryHandlers.BillOfMaterials);
            // criação
            Add("create_beam", "command", Access.Write, CreateHandlers.CreateBeam);
            Add("create_plate", "command", Access.Write, CreateHandlers.CreatePlate);
            Add("create_bolts", "command", Access.Write, CreateHandlers.CreateBolts);
            Add("create_anchors", "command", Access.Write, CreateHandlers.CreateAnchors);
            Add("create_weld", "command", Access.Write, CreateHandlers.CreateWeld);
            // alteração
            Add("set_properties", "command", Access.Write, ModifyHandlers.SetProperties);
            Add("transform_objects", "command", Access.Write, ModifyHandlers.Transform);
            Add("copy_objects", "command", Access.None, ModifyHandlers.Copy);
            Add("delete_objects", "command", Access.Write, ModifyHandlers.Delete);
            Add("add_beam_feature", "command", Access.Write, ModifyHandlers.AddBeamFeature);
            Add("run_numbering", "command", Access.None, ModifyHandlers.RunNumbering);
            // vista / interação
            Add("select_objects", "application", Access.Read, ViewHandlers.SelectObjects);
            Add("set_view", "application", Access.Read, ViewHandlers.SetView);
            Add("capture_view", "application", Access.None, ViewHandlers.CaptureView);
            Add("send_command", "application", Access.None, ViewHandlers.SendCommand);
            // catálogos do Advance Steel (perfis, materiais, parafusos...)
            Add("list_databases", "none", Access.None, DatabaseHandlers.ListDatabases);
            Add("db_query", "none", Access.None, DatabaseHandlers.Query);
            Add("search_profiles", "none", Access.None, DatabaseHandlers.SearchProfiles);
            // API completa
            Add("run_csharp", "command", Access.None, ScriptHandlers.RunCSharp);
            Add("api_help", "none", Access.None, ScriptHandlers.ApiHelp);
        }

        private static void Add(string name, string mode, Access access, Func<Params, JsonNode> run) =>
            Handlers[name] = new Handler(mode, access, run);

        public static bool Exists(string method) => Handlers.ContainsKey(method);

        /// <summary>command, application ou none.</summary>
        public static string Mode(string method) => Handlers.TryGetValue(method, out Handler h) ? h.Mode : "none";

        /// <summary>Executa na thread principal. Erros viram <see cref="EditException"/> com a mensagem para o usuário.</summary>
        public static JsonNode Invoke(string method, JsonObject parameters)
        {
            if (!Handlers.TryGetValue(method, out Handler handler))
                throw new EditException($"Ferramenta de edição desconhecida: '{method}'.");
            try
            {
                var p = new Params(parameters ?? new JsonObject());
                JsonNode result = As.Run(handler.Access, () => handler.Run(p));
                if (handler.Access == Access.Write || handler.Mode == "command") As.RefreshGraphics();
                return result;
            }
            catch (Exception ex)
            {
                throw new EditException(Message(ex));
            }
        }

        internal static string Message(Exception ex)
        {
            while (ex is TargetInvocationException { InnerException: not null } || ex is AggregateException { InnerException: not null })
                ex = ex.InnerException;
            if (ex is McpException) return ex.Message;
            if (ex is Autodesk.AdvanceSteel.Exceptions.ASAPIException)
                return $"Erro da API do Advance Steel (código 0x{ex.HResult:X8}): {ex.Message}";
            string where = ex.StackTrace?.Split('\n').Take(4).Aggregate("", (a, b) => a + b.Trim() + "\n") ?? "";
            return $"{ex.GetType().Name}: {ex.Message}\n{where}".TrimEnd();
        }
    }

    /// <summary>Erro de uma ferramenta de edição, com mensagem pronta para o assistente.</summary>
    public sealed class EditException : Exception
    {
        public EditException(string message) : base(message) { }
    }
}
