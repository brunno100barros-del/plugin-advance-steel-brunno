using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Pasb.IfcImport.Model;

namespace Pasb.Diagnostics.AdvanceSteel;

/// <summary>O leitor de IFC caiu (falha nativa do motor geométrico), sem mensagem própria.</summary>
internal sealed class EngineCrashException(int code) : Exception($"leitor de IFC: o motor geométrico parou de repente (código 0x{code:X8})");

/// <summary>Chama o Pasb.IfcImport.exe (xBIM, fora do AutoCAD) e lê as malhas que ele gera.</summary>
internal static class IfcEngine
{
    internal static string ExePath() =>
        Path.Combine(Path.GetDirectoryName(typeof(IfcEngine).Assembly.Location)!, "IfcImport", "Pasb.IfcImport.exe");

    /// <summary>Malhas dos elementos escolhidos; null se o usuário cancelou.</summary>
    internal static MeshPackage? Convert(string exe, ConvertRequest r, Action<int, string> progress, Func<bool> cancelled)
    {
        string req = TempFile(".json"), outp = TempFile(".pasbmesh");
        try
        {
            bool Run(string note)
            {
                File.WriteAllText(req, JsonSerializer.Serialize(r, ScanJson.Options), new UTF8Encoding(false));
                return RunEngine(exe, (pct, stage) => progress(pct * 70 / 100, stage + note), cancelled, pumpUi: true, "convert", req, outp);
            }
            bool finished;
            try { finished = Run(""); }
            catch (EngineCrashException) when (!r.SingleThread)
            {
                // O OpenCascade às vezes cai (0xC0000005) no modo paralelo em arquivos grandes; com uma thread, a mesma conversão termina.
                r.SingleThread = true;
                try { finished = Run(" (nova tentativa, mais lenta)"); } finally { r.SingleThread = false; }
            }
            if (!finished) return null;
            progress(70, "Lendo as malhas geradas");
            using var fs = File.OpenRead(outp);
            return MeshPackage.Read(fs);
        }
        finally { TryDelete(req); TryDelete(outp); }
    }

    /// <summary>
    /// Roda o Pasb.IfcImport.exe; repassa "PROGRESSO n etapa". Se <paramref name="cancelled"/> virar true, encerra o processo e devolve false.
    /// Com <paramref name="pumpUi"/> (thread do AutoCAD), mantém as janelas respondendo enquanto espera.
    /// </summary>
    internal static bool RunEngine(string exe, Action<int, string>? progress, Func<bool> cancelled, bool pumpUi, params string[] args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        using Process p = Process.Start(psi) ?? throw new InvalidOperationException("não foi possível iniciar o leitor de IFC");
        var err = new StringBuilder();
        var pending = new System.Collections.Concurrent.ConcurrentQueue<(int pct, string stage)>();
        p.OutputDataReceived += (_, e) =>
        {
            if (e.Data?.StartsWith("PROGRESSO ") != true) return;
            string rest = e.Data[10..];
            int sp = rest.IndexOf(' ');
            if (int.TryParse(sp < 0 ? rest : rest[..sp], out int v)) pending.Enqueue((v, sp < 0 ? "" : rest[(sp + 1)..]));
        };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (err) err.AppendLine(e.Data); };
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        while (!p.WaitForExit(pumpUi ? 50 : 150))
        {
            while (pending.TryDequeue(out var v)) progress?.Invoke(v.pct, v.stage);
            if (pumpUi) System.Windows.Forms.Application.DoEvents();
            if (cancelled())
            {
                try { p.Kill(entireProcessTree: true); } catch (System.Exception) { }
                return false;
            }
        }
        p.WaitForExit();
        while (pending.TryDequeue(out var v)) progress?.Invoke(v.pct, v.stage);
        if (cancelled()) return false;
        // 1 e 2 são erros informados pelo próprio leitor; qualquer outro código é queda do processo.
        if (p.ExitCode is not (0 or 1 or 2)) throw new EngineCrashException(p.ExitCode);
        if (p.ExitCode != 0)
        {
            string msg = string.Join(" ", err.ToString().Split('\n').Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.Contains("xbim InternalServices") && !l.Contains("XbimServices") && !l.StartsWith("//")));
            throw new InvalidOperationException("leitor de IFC: " + (msg.Length > 0 ? msg : "código " + p.ExitCode));
        }
        return true;
    }

    internal static string TempFile(string ext) => Path.Combine(Path.GetTempPath(), "pasb-import-" + Guid.NewGuid().ToString("N") + ext);
    internal static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch (System.Exception) { } }
}
