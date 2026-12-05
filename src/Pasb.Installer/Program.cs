using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Xml;

namespace Pasb.Installer;

/// <summary>
/// PASB-Instalador-&lt;versão&gt;.exe: instala o plugin a partir do pacote embutido, com o mesmo resultado do Instalar-PASB.ps1
/// (pasta PASB-Diagnostics.bundle em %APPDATA%\Autodesk\ApplicationPlugins, só do usuário atual, sem administrador).
/// - Recusa instalar com o Advance Steel aberto (oferece tentar de novo).
/// - Se o servidor do Conector IA (Pasb.Mcp) estiver em uso, mantém Contents\Mcp, como o instalador em PowerShell.
/// - Não altera nenhum outro plugin nem configuração do AutoCAD.
/// - Ligações nativas (Contraventamento em X e Sistema antidobra): se não estiverem registradas ou forem de outra versão,
///   oferece registrar na hora, rodando o Register-NativeJoints.ps1 do bundle (o Windows pede administrador só para copiar a DLL
///   para a pasta do Advance Steel; antes de alterar os bancos, o script faz backup deles).
/// </summary>
internal static class Program
{
    private const string Title = "PASB — Instalador";

    [STAThread]
    private static int Main()
    {
        ApplicationConfiguration.Initialize();
        try
        {
            using Stream? payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("PASB.payload.zip");
            if (payload is null) { Error("Este instalador foi gerado sem o pacote do plugin. Gere de novo com bundle\\Build-Release.ps1."); return 2; }
            using var zip = new ZipArchive(payload, ZipArchiveMode.Read);

            // Pacote: PASB-<versão>/PASB-Diagnostics.bundle/...
            ZipArchiveEntry? contents = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').EndsWith("PASB-Diagnostics.bundle/PackageContents.xml", StringComparison.OrdinalIgnoreCase));
            if (contents is null) { Error("Pacote do plugin incompleto (PackageContents.xml não encontrado)."); return 2; }
            string prefix = contents.FullName.Replace('\\', '/')[..^"PackageContents.xml".Length];
            string version = ReadVersion(contents);

            string target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Autodesk", "ApplicationPlugins", "PASB-Diagnostics.bundle");
            string? installed = File.Exists(Path.Combine(target, "PackageContents.xml")) ? TryReadVersion(Path.Combine(target, "PackageContents.xml")) : null;

            string question = $"Instalar o PASB {version} (Coordix · BIMOFFICE) no Advance Steel 2027?\n\n" +
                              (installed is null ? "" : $"Versão instalada agora: {installed} (será substituída; as configurações são mantidas).\n\n") +
                              $"Destino (só para o usuário {Environment.UserName}, sem administrador):\n{target}";
            if (MessageBox.Show(question, Title, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return 1;

            while (Process.GetProcessesByName("acad").Length > 0)
            {
                if (MessageBox.Show("O AutoCAD / Advance Steel está aberto.\n\nSalve o trabalho, feche o programa e clique em Repetir.",
                        Title, MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning) != DialogResult.Retry) return 1;
            }

            bool mcpInUse = Process.GetProcessesByName("Pasb.Mcp").Length > 0 && File.Exists(Path.Combine(target, "Contents", "Mcp", "Pasb.Mcp.exe"));
            Install(zip, prefix, target, keepMcp: mcpInUse);

            string joints = RegisterJointsIfNeeded(target);
            string connector = RegisterConnectorIfWanted(target);

            string done = $"PASB {version} instalado.\n\n" + joints + connector +
                          "Abra o Advance Steel 2027. No aviso de segurança do PASB, clique em \"Sempre carregar\".\n" +
                          "A aba PASB aparece na faixa de opções logo depois que o programa termina de abrir." +
                          (mcpInUse ? "\n\nO servidor do Conector IA estava em uso pelo Claude Code e foi mantido. Feche o Claude Code e instale de novo para atualizá-lo." : "");
            MessageBox.Show(done, Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        catch (Exception ex)
        {
            Error("A instalação falhou:\n" + ex.Message + "\n\nNada foi alterado no Advance Steel. Se o problema continuar, use o pacote .zip (INSTALACAO.md).");
            return 3;
        }
    }

    /// <summary>Copia o bundle. Sem o Conector IA em uso: apaga a pasta antiga inteira. Em uso: mantém Contents\Mcp.</summary>
    private static void Install(ZipArchive zip, string prefix, string target, bool keepMcp)
    {
        string mcpDir = Path.Combine(target, "Contents", "Mcp");
        if (Directory.Exists(target))
        {
            if (!keepMcp) Directory.Delete(target, recursive: true);
            else
            {
                foreach (string f in Directory.GetFiles(target)) File.Delete(f);
                foreach (string d in Directory.GetDirectories(target))
                {
                    if (string.Equals(Path.GetFileName(d), "Contents", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (string f in Directory.GetFiles(d)) File.Delete(f);
                        foreach (string sub in Directory.GetDirectories(d))
                            if (!string.Equals(sub.TrimEnd('\\'), mcpDir, StringComparison.OrdinalIgnoreCase)) Directory.Delete(sub, true);
                    }
                    else Directory.Delete(d, true);
                }
            }
        }
        Directory.CreateDirectory(target);
        string fullTarget = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
        foreach (ZipArchiveEntry e in zip.Entries)
        {
            string name = e.FullName.Replace('\\', '/');
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            string rel = name[prefix.Length..];
            if (rel.Length == 0) continue;
            string dest = Path.GetFullPath(Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!dest.StartsWith(fullTarget, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Caminho inválido no pacote: " + name);
            if (keepMcp && dest.StartsWith(mcpDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            if (name.EndsWith('/')) { Directory.CreateDirectory(dest); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            e.ExtractToFile(dest, overwrite: true);
        }
    }

    // ------------------------------------------------------------------ ligações nativas

    private const string AdvsFolder = @"C:\Program Files\Autodesk\AutoCAD 2027\ADVS";

    /// <summary>
    /// Registra as ligações nativas quando faltam ou estão desatualizadas (DLL na pasta do Advance Steel diferente da do plugin).
    /// Sem elas, o botão Contraventamento em X usa a versão simples (antiga) e o Sistema antidobra não funciona.
    /// Devolve uma linha para a mensagem final.
    /// </summary>
    private static string RegisterJointsIfNeeded(string target)
    {
        string bundled = Path.Combine(target, "Contents", "Joints", "PasbJoints.dll");
        string script = Path.Combine(target, "Contents", "Joints", "Register-NativeJoints.ps1");
        if (!File.Exists(bundled) || !File.Exists(script) || !Directory.Exists(AdvsFolder)) return "";
        string installed = Path.Combine(AdvsFolder, "PasbJoints.dll");
        bool missing = !File.Exists(installed);
        if (!missing && SameFile(installed, bundled)) return "Ligações nativas (Contraventamento em X e Sistema antidobra): já registradas.\n\n";

        string q = (missing
                ? "As ligações nativas do PASB (Contraventamento em X estilo steelXbim e Sistema antidobra) não estão registradas neste computador."
                : "As ligações nativas do PASB registradas no Advance Steel são de outra versão.") +
            "\n\nRegistrar agora? O Windows vai pedir permissão de administrador para copiar a PasbJoints.dll para a pasta do Advance Steel; " +
            "antes de alterar os bancos do Advance Steel, é feito backup deles em %LOCALAPPDATA%\\PASB\\backup-bancos." +
            "\n\nSem registrar, o Contraventamento em X usa a versão simples (antiga) e o Sistema antidobra não funciona.";
        if (MessageBox.Show(q, Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return "Ligações nativas NÃO registradas: para registrar depois, rode este instalador de novo.\n\n";

        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false };
        foreach (string a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command",
                     $"try {{ & '{script.Replace("'", "''")}'; $c = 0 }} catch {{ Write-Host $_ -ForegroundColor Red; $c = 1 }}; Write-Host ''; Read-Host 'Tecle ENTER para continuar' | Out-Null; exit $c" })
            psi.ArgumentList.Add(a);
        using Process? p = Process.Start(psi);
        p?.WaitForExit();
        bool ok = File.Exists(installed) && SameFile(installed, bundled) && p?.ExitCode == 0;
        return ok
            ? "Ligações nativas (Contraventamento em X e Sistema antidobra): registradas.\n\n"
            : "ATENÇÃO: o registro das ligações nativas não terminou (veja a janela do PowerShell). Rode este instalador de novo.\n\n";
    }

    // ------------------------------------------------------------------ Conector IA (Claude Code)

    /// <summary>
    /// Se o Claude Code é usado neste computador (~/.claude.json existe), oferece registrar o servidor "pasb"
    /// (o mesmo que Registrar-Conector-IA.cmd: só a entrada pasb, com cópia de segurança). Já registrado apontando para
    /// este bundle: não pergunta. Devolve uma linha para a mensagem final.
    /// </summary>
    private static string RegisterConnectorIfWanted(string target)
    {
        string exe = Path.Combine(target, "Contents", "Mcp", "Pasb.Mcp.exe");
        string config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json");
        if (!File.Exists(exe) || !File.Exists(config)) return "";
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(config))?["mcpServers"]?["pasb"]?["command"]?.GetValue<string>() is string cmd
                && string.Equals(Path.GetFullPath(cmd), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase))
                return "Conector IA: já registrado no Claude Code (reinicie o Claude Code para ver as ferramentas novas).\n\n";
        }
        catch (Exception) { /* arquivo ilegível: o registro abaixo avisa sem alterar nada */ }

        const string q = "O Claude Code está instalado neste computador.\n\nRegistrar o Conector IA do PASB nele? Com isso o Claude pode ler o modelo, " +
                         "exportar IFC e também criar, alterar e apagar peças no Advance Steel (só quando você ligar PASB > Conector IA).\n\n" +
                         "Só a entrada \"pasb\" da configuração do Claude Code é alterada, com cópia de segurança.";
        if (MessageBox.Show(q, Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return "Conector IA NÃO registrado: para registrar depois, rode Registrar-Conector-IA.cmd ou este instalador de novo.\n\n";

        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("--register");
        using Process? p = Process.Start(psi);
        string output = p?.StandardOutput.ReadToEnd().Trim() ?? "";
        string err = p?.StandardError.ReadToEnd().Trim() ?? "";
        p?.WaitForExit();
        return p?.ExitCode == 0
            ? "Conector IA: " + output + " Reinicie o Claude Code.\n\n"
            : "ATENÇÃO: o registro do Conector IA falhou: " + err + "\n\n";
    }

    private static bool SameFile(string a, string b)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        byte[] ha, hb;
        using (var fa = File.OpenRead(a)) ha = sha.ComputeHash(fa);
        using (var fb = File.OpenRead(b)) hb = sha.ComputeHash(fb);
        return ha.AsSpan().SequenceEqual(hb);
    }

    private static string ReadVersion(ZipArchiveEntry e)
    {
        using Stream s = e.Open();
        var doc = new XmlDocument();
        doc.Load(s);
        return doc.DocumentElement?.GetAttribute("AppVersion") is { Length: > 0 } v ? v : "?";
    }

    private static string? TryReadVersion(string path)
    {
        try
        {
            var doc = new XmlDocument();
            doc.Load(path);
            return doc.DocumentElement?.GetAttribute("AppVersion") is { Length: > 0 } v ? v : null;
        }
        catch (Exception) { return null; }
    }

    private static void Error(string m) => MessageBox.Show(m, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
}
