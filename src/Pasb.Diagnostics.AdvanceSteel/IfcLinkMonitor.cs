using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Autodesk.AutoCAD.DatabaseServices;
using Pasb.IfcImport.Model;
using LinkState = Pasb.IfcImport.Model.LinkState;
using Pasb.Ui;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using AcAppUi = Autodesk.AutoCAD.ApplicationServices.Application;
using AcDoc = Autodesk.AutoCAD.ApplicationServices.Document;

namespace Pasb.Diagnostics.AdvanceSteel;

/// <summary>
/// Vigia os IFCs vinculados do desenho ativo e avisa quando um deles muda (docs/IFC-LINK.md).
/// A cada poucos segundos confere tamanho e data em segundo plano; só lê o conteúdo se algo mudou e o arquivo parou de ser
/// gravado. Consulta periódica em vez de FileSystemWatcher porque unidades de rede nem sempre enviam os eventos.
/// Só lê: nenhuma atualização começa sem o clique do usuário.
/// </summary>
internal static class IfcLinkMonitor
{
    private const int IntervalMs = 3000;

    private sealed record Watched(string Id, string Name, string File, string Dwg, FileStamp? Linked);
    private sealed record Result(string Doc, IReadOnlyList<(Watched Link, LinkState State, FileStamp? Now, bool DwgMissing)> Items);

    private static System.Windows.Forms.Timer? _timer;
    private static List<Watched> _links = new();
    private static string _doc = "";
    private static Task<Result>? _check;
    private static IfcLinkToast? _toast;
    private static string _toastDoc = "";
    private static bool _viewOk = true;                         // vista ativa boa na última conferência
    private static string? _pending;                             // comando esperando o desenho ficar livre
    private static readonly HashSet<string> _notified = new(StringComparer.OrdinalIgnoreCase);
    // Última leitura de cada arquivo (acessado só pela tarefa de fundo, uma por vez).
    private static readonly Dictionary<string, FileStamp> _seen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>true enquanto um comando de vínculo está rodando: o aviso espera.</summary>
    internal static bool Busy { get; set; }

    internal static void Start()
    {
        if (_timer != null) return;
        _timer = new System.Windows.Forms.Timer { Interval = IntervalMs };
        _timer.Tick += (_, _) => { try { Tick(); } catch (System.Exception ex) { StartupLog.Write("Vigia de IFC: " + ex.Message); } };
        _timer.Start();
    }

    internal static void Stop() { _timer?.Dispose(); _timer = null; }

    private static void Tick()
    {
        if (Busy) return;
        AcDoc? doc = AcApp.DocumentManager.MdiActiveDocument;
        string name = doc?.Name ?? "";
        if (name != _doc) { _doc = name; _links = new(); PasbRibbon.SetLinkState(0); }
        if (_toast != null && _toastDoc != name) CloseToast();
        if (doc == null) return;

        bool free = doc.Editor.IsQuiescent;
        if (free && _pending is { } cmd) { _pending = null; doc.SendStringToExecute(cmd + " ", true, false, true); return; }
        if (free) _links = Read(doc.Database);
        if (free && _links.Count > 0)
        {
            bool good = ActiveView.Check(doc, "uso do desenho, depois do comando");
            if (!good && _viewOk) doc.Editor.WriteMessage($"\nPASB: ATENÇÃO: {ActiveView.Warning}.\n");
            _viewOk = good;
        }

        if (_check is { IsCompleted: true } done)
        {
            _check = null;
            if (done.IsCompletedSuccessfully && done.Result.Doc == name) Show(doc, done.Result);
        }
        if (_check == null && _links.Count > 0)
        {
            var links = _links;
            _check = Task.Run(() => new Result(name, links.Select(l => { var (s, now) = Check(l); return (l, s, now, !File.Exists(l.Dwg)); }).ToList()));
        }
        else if (_links.Count == 0) PasbRibbon.SetLinkState(0);
    }

    private static List<Watched> Read(Database db)
    {
        if (string.IsNullOrEmpty(db.Filename)) return new();
        string folder = IfcLinkStore.DrawingFolder(db);
        return IfcLinkStore.Load(db).Select(l => new Watched(l.Id, l.DisplayName, LinkRules.ResolveIfc(l, folder), IfcLinkStore.DwgPath(l, folder), l.Stamp)).ToList();
    }

    private static (LinkState, FileStamp?) Check(Watched l)
    {
        FileStamp? now = FileStamp.Stat(l.File);
        if (LinkRules.Compare(l.Linked, now) != LinkState.Checking) return (LinkRules.Compare(l.Linked, now), now);
        _seen.TryGetValue(l.File, out FileStamp? last);
        if (now!.SameStat(last))
        {
            // Mesmo tamanho e data em duas conferências seguidas: a gravação terminou.
            if (last!.Hash.Length == 0 && FileStamp.Read(l.File) is { } full) _seen[l.File] = last = full;
            return (LinkRules.Compare(l.Linked, last), last);
        }
        _seen[l.File] = now;
        return (LinkState.Checking, now);
    }

    private static void Show(AcDoc doc, Result r)
    {
        // Um vínculo pode ter sido atualizado ou removido depois que a conferência começou.
        var current = _links.ToDictionary(l => l.Id);
        var old = r.Items.Where(i => (i.State == LinkState.Outdated || i.DwgMissing && i.State != LinkState.Missing)
            && current.TryGetValue(i.Link.Id, out Watched? c) && c == i.Link).ToList();
        PasbRibbon.SetLinkState(old.Count);
        if (old.Count == 0) { CloseToast(); return; }
        string Key((Watched Link, LinkState State, FileStamp? Now, bool DwgMissing) i) => r.Doc + "|" + i.Link.Id + "|" + i.Now?.Hash + "|" + i.DwgMissing;
        if (!old.Any(i => !_notified.Contains(Key(i)))) return;   // já avisado: o botão da faixa continua marcado
        foreach (var i in old) _notified.Add(Key(i));

        CloseToast();
        doc.Editor.WriteMessage($"\nPASB: {IfcLinkToast.Title(old.Select(i => i.Link.Name).ToList())}: {string.Join(", ", old.Select(i => i.Link.Name))}. Use PASB > IFCs vinculados.\n");
        _toast = new IfcLinkToast(old.Select(i => i.Link.Name).ToList(), choice =>
        {
            _toast = null;
            if (choice == IfcLinkToastChoice.Later) return;
            // Nunca cancela o comando do usuário: espera o desenho ficar livre.
            _pending = choice == IfcLinkToastChoice.Update ? "PASB_ATUALIZAR_IFC" : "PASB_VINCULAR_IFC";
            if (!doc.Editor.IsQuiescent) doc.Editor.WriteMessage("\nPASB: o IFC será atualizado quando o comando atual terminar.\n");
        });
        _toastDoc = r.Doc;
        _toast.PlaceIn(MainWindowRect());
        AcAppUi.ShowModelessDialog(AcAppUi.MainWindow.Handle, _toast, false);
    }

    /// <summary>Retângulo da janela em pixels, limitado à área útil do monitor.</summary>
    private static Rectangle MainWindowRect()
    {
        GetWindowRect(AcAppUi.MainWindow.Handle, out RECT r);
        var rect = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        return Rectangle.Intersect(rect, System.Windows.Forms.Screen.FromHandle(AcAppUi.MainWindow.Handle).WorkingArea);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    internal static void CloseToast() { IfcLinkToast? t = _toast; _toast = null; t?.Close(); }
}
