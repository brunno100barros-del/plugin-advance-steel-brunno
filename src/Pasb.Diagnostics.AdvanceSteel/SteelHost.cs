using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Autodesk.AutoCAD.ApplicationServices;
using Pasb.Bridge;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace Pasb.Diagnostics.AdvanceSteel;

/// <summary>
/// Carrega o Pasb.Steel.dll (ferramentas advsteel_* do Conector IA) a partir dos bytes, num contexto colecionável:
/// o Roslyn usado por advsteel_run_csharp vem da pasta do AutoCAD e não conflita com o que o Advance Steel já carregou,
/// e a DLL pode ser trocada e recarregada (advsteel_reload_plugin) sem reiniciar o Advance Steel.
/// Contrato (Pasb.Steel.Entry): string Invoke(string method, string paramsJson) e string Mode(string method).
/// </summary>
internal static class SteelHost
{
    private static SteelLoadContext? _context;
    private static Func<string, string, string>? _invoke;
    private static Func<string, string>? _mode;

    public static string SteelPath => Path.Combine(Path.GetDirectoryName(typeof(SteelHost).Assembly.Location) ?? "", "Pasb.Steel.dll");
    public static string? LoadError { get; private set; }
    public static string? LoadedVersion { get; private set; }
    public static bool IsLoaded => _invoke != null;

    public static void EnsureLoaded()
    {
        if (_invoke == null) Load();
        if (_invoke == null) throw new BridgeException("As ferramentas de modelagem (Pasb.Steel.dll) não carregaram: " + (LoadError ?? "erro desconhecido"));
    }

    private static void Load()
    {
        LoadError = null;
        try
        {
            if (!File.Exists(SteelPath)) throw new FileNotFoundException("arquivo não encontrado", SteelPath);
            var context = new SteelLoadContext();
            Assembly asm;
            using (var image = new MemoryStream(File.ReadAllBytes(SteelPath)))
                asm = context.LoadFromStream(image);
            // Os scripts de advsteel_run_csharp precisam dos metadados do Pasb.Steel (carregado de bytes, sem Location).
            AppContext.SetData("Pasb.Steel.Path", SteelPath);
            Type entry = asm.GetType("Pasb.Steel.Entry", throwOnError: true)!;
            _invoke = (Func<string, string, string>)Delegate.CreateDelegate(typeof(Func<string, string, string>),
                entry.GetMethod("Invoke", BindingFlags.Public | BindingFlags.Static)!);
            _mode = (Func<string, string>)Delegate.CreateDelegate(typeof(Func<string, string>),
                entry.GetMethod("Mode", BindingFlags.Public | BindingFlags.Static)!);
            _context = context;
            LoadedVersion = asm.GetName().Version + " (" + File.GetLastWriteTime(SteelPath).ToString("yyyy-MM-dd HH:mm:ss") + ")";
        }
        catch (Exception ex)
        {
            _invoke = null; _mode = null;
            LoadError = ex.GetType().Name + ": " + ex.Message;
        }
    }

    /// <summary>Descarrega e carrega de novo (thread principal).</summary>
    public static JsonNode Reload()
    {
        SteelLoadContext? old = _context;
        _invoke = null; _mode = null; _context = null;
        old?.Unload();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Load();
        if (!IsLoaded) throw new BridgeException("Falha ao recarregar o Pasb.Steel.dll: " + LoadError);
        return new JsonObject { ["reloaded"] = true, ["steel_version"] = LoadedVersion };
    }

    /// <summary>
    /// Executa um método do Pasb.Steel na thread principal (chamado dentro de BeginInvoke) e completa <paramref name="done"/>
    /// com o envelope JSON. "command" roda no contexto de comando (um passo de desfazer); "application" e "none" direto.
    /// </summary>
    public static void Dispatch(string method, string paramsJson, TaskCompletionSource<string> done)
    {
        EnsureLoaded();
        DocumentCollection docs = AcApp.DocumentManager;
        string mode = _mode!(method);
        if (mode != "none")
        {
            Document? doc = docs.MdiActiveDocument;
            if (doc == null) { done.TrySetResult(Error("Nenhum desenho aberto no Advance Steel.")); return; }
            string busy = doc.CommandInProgress;
            if (!string.IsNullOrEmpty(busy))
            {
                done.TrySetResult(Error($"O Advance Steel está ocupado com o comando '{busy}'. Termine-o ou aperte Esc e tente de novo."));
                return;
            }
        }

        if (mode == "command" && docs.IsApplicationContext)
        {
            DocumentCollection.ExecutionResult pending;
            try
            {
                pending = docs.ExecuteInCommandContextAsync(_ =>
                {
                    done.TrySetResult(_invoke!(method, paramsJson));
                    return Task.CompletedTask;
                }, null);
            }
            catch (Exception)
            {
                // Sem contexto de comando disponível: roda no contexto de aplicação (o Pasb.Steel trava o documento).
                done.TrySetResult(_invoke!(method, paramsJson));
                return;
            }

            void Finish()
            {
                try { pending.GetResult(); }
                catch (Exception ex) { done.TrySetResult(Error(ex.GetType().Name + ": " + ex.Message)); }
                done.TrySetResult(Error("O Advance Steel não executou o pedido."));
            }

            if (pending.IsCompleted) Finish();
            else pending.OnCompleted(Finish);
            return;
        }

        done.TrySetResult(_invoke!(method, paramsJson));
    }

    /// <summary>Converte o envelope {"ok":..,"result"|"error"} em resultado ou BridgeException.</summary>
    public static JsonNode? Unwrap(string envelope)
    {
        JsonObject o = JsonNode.Parse(envelope) as JsonObject ?? throw new BridgeException("Resposta inválida do Pasb.Steel.");
        // Solta o nó do envelope: um JsonNode com pai não pode entrar na resposta da ponte.
        if (o["ok"]?.GetValue<bool>() == true) { JsonNode? r = o["result"]; o.Remove("result"); return r; }
        string msg = o["error"]?.GetValue<string>() ?? "Erro desconhecido.";
        if (o["detail"]?.GetValue<string>() is { Length: > 0 } detail) msg += "\n" + detail;
        throw new BridgeException(msg);
    }

    private static string Error(string message) => new JsonObject { ["ok"] = false, ["error"] = message }.ToJsonString();

    private sealed class SteelLoadContext : AssemblyLoadContext
    {
        private static readonly string AcadDirectory = Path.GetDirectoryName(Environment.ProcessPath) ?? "";

        public SteelLoadContext() : base("Pasb.Steel", isCollectible: true) { }

        protected override Assembly? Load(AssemblyName name)
        {
            // O Advance Steel traz um Roslyn mais antigo em ADVS\: usa a cópia do AutoCAD, só dentro deste contexto.
            if (name.Name != null && name.Name.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal))
            {
                string path = Path.Combine(AcadDirectory, name.Name + ".dll");
                if (File.Exists(path)) return LoadFromAssemblyPath(path);
            }
            // AutoCAD, Advance Steel e .NET vêm do contexto padrão (mesmo comportamento do AdvancedSteelMCP original).
            return Default.Assemblies.FirstOrDefault(a => a.GetName().Name == name.Name);
        }
    }
}
