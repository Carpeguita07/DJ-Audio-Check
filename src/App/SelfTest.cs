using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DJAudioCheck.Core;

namespace DJAudioCheck;

/// <summary>
/// Prueba de la ventana sin manos: «DJ Audio Check.exe» --probar CARPETA_SALIDA ARCHIVO_O_CARPETA...
/// Analiza, guarda capturas de la ventana y de las pruebas, y un resumen en resumen.txt.
/// </summary>
static class SelfTest
{
    public static async void Run(MainWindow w, string[] args)
    {
        string dir = args[1]; Directory.CreateDirectory(dir);
        try
        {
            await CoverTest(w, dir);
            if (args[2] == "--parar") { await StopTest(w, dir, args[3..]); return; }
            if (args[2] == "--reconstruir") { await RebuildTest(w, dir, args[3..]); return; }
            if (args[2] == "--mover") { await MoveTest(w, dir, args[3..]); return; }
            var sw = System.Diagnostics.Stopwatch.StartNew(); double worst = 0;
            w.AddPaths(args[2..]); await Task.Delay(300);
            var tick = System.Diagnostics.Stopwatch.StartNew(); bool mid = false;
            while (w.Tracks.Count == 0 || w.Busy)
            {
                tick.Restart(); await Task.Delay(50); worst = Math.Max(worst, tick.Elapsed.TotalMilliseconds - 50);
                if (!mid && sw.Elapsed.TotalSeconds > 2) { mid = true; Shot(w, Path.Combine(dir, "1-analizando.png")); }
            }
            if (w.CoverShown || w.CoverAnimated) throw new Exception("La portada sigue activa con canciones en la lista");
            double secs = sw.Elapsed.TotalSeconds;
            int k = 2;
            foreach (var v in Enum.GetValues<Verdict>())
                if (w.Tracks.FirstOrDefault(t => t.Verdict == v) is { } t)
                {
                    w.Select(t); await Task.Delay(150);
                    for (int i = 0; i < 100 && v != Verdict.Error && !w.PictureReady; i++) await Task.Delay(50);
                    await Task.Delay(100); Shot(w, Path.Combine(dir, $"{k++}-{v}.png"));
                    if (v == Verdict.Fake) await w.SaveReport(t, Path.Combine(dir, "prueba.png"));
                }
            w.FilterReplace(); await Task.Delay(300); Shot(w, Path.Combine(dir, "filtro.png"));
            int expected = w.Tracks.Count(t => t.Club == ClubAdvice.ReplaceNow);
            if (w.Shown != expected) throw new Exception($"El filtro enseña {w.Shown} y debería enseñar {expected}");
            w.ResetFilters(); if (w.Shown != w.Tracks.Count) throw new Exception("Quitar filtros no enseña todas");
            var filters = w.TryFilters().ToList(); File.WriteAllLines(Path.Combine(dir, "filtros.txt"), filters.Select(f => $"{(f.Shown == f.Expected ? "BIEN " : "FALLO")} {f.Name}: {f.Shown}"));
            if (filters.Any(f => f.Shown != f.Expected)) throw new Exception("Algún filtro falla, ver filtros.txt");
            w.SetFilters(0, 2, "TÉMA 0"); await Task.Delay(200); Shot(w, Path.Combine(dir, "filtros.png")); w.ResetFilters();
            var list = w.OpenIssues(true); await Task.Delay(300); Save(list, (int)list.ActualWidth, (int)list.ActualHeight, Path.Combine(dir, "desplegable.png")); w.OpenIssues(false);
            var (oldW, oldH) = (w.Width, w.Height); (w.Width, w.Height) = (w.MinWidth, w.MinHeight); w.Select(w.Tracks[0]); await Task.Delay(1000); Shot(w, Path.Combine(dir, "minima.png")); (w.Width, w.Height) = (oldW, oldH);
            File.WriteAllLines(Path.Combine(dir, "resumen.txt"), [$"{w.Tracks.Count} canciones en {secs:F1} s; mayor parón de la ventana: {worst:F0} ms; memoria {Environment.WorkingSet >> 20} MB",
                .. w.Tracks.Select(t => $"{t.VerdictText}\t{t.ClubText}\t{t.Name}\t{t.Declared}\t{t.RealQuality}\t{t.Reason}\t{t.Kbps}\t{t.RealKbps}\t{t.Result?.Issues}")]);
            Application.Current.Shutdown(0);
        }
        catch (Exception e) { File.WriteAllText(Path.Combine(dir, "resumen.txt"), "ERROR " + e); Application.Current.Shutdown(1); }
    }

    /// <summary>La ventana se abre maximizada con la portada, que no debe gastar apenas procesador. Después la deja en su tamaño normal.</summary>
    static async Task CoverTest(MainWindow w, string dir)
    {
        await Task.Delay(500);
        if (w.WindowState != WindowState.Maximized || !w.CoverShown) throw new Exception("No arranca maximizada con la portada");
        Shot(w, Path.Combine(dir, "0-portada.png"));
        var p = System.Diagnostics.Process.GetCurrentProcess(); var cpu = p.TotalProcessorTime; var sw = System.Diagnostics.Stopwatch.StartNew();
        await Task.Delay(3000); p.Refresh();
        File.WriteAllText(Path.Combine(dir, "portada.txt"), $"{w.ActualWidth:F0}x{w.ActualHeight:F0}, animada: {w.CoverAnimated}, un núcleo al {(p.TotalProcessorTime - cpu) / sw.Elapsed * 100:F0} %, nivel gráfico {RenderCapability.Tier >> 16}");
        w.WindowState = WindowState.Normal; await Task.Delay(300); Shot(w, Path.Combine(dir, "0-portada-normal.png"));
        var (oldW, oldH) = (w.Width, w.Height); (w.Width, w.Height) = (w.MinWidth, w.MinHeight); await Task.Delay(300); Shot(w, Path.Combine(dir, "0-portada-minima.png")); (w.Width, w.Height) = (oldW, oldH);
        await Task.Delay(300);
    }

    /// <summary>--probar SALIDA --parar ARCHIVOS...: pausa, sigue, detiene a medias y vuelve a añadir. Necesita canciones sin analizar.</summary>
    static async Task StopTest(MainWindow w, string dir, string[] files)
    {
        var log = new List<string>();
        void Check(string what, bool ok) => log.Add((ok ? "BIEN  " : "FALLO ") + what);
        w.AddPaths(files); while (w.Pending == 0) await Task.Delay(20);
        int total = w.Pending; await Task.Delay(1500);
        w.PressPause(); await Task.Delay(3000); int a = w.Pending; await Task.Delay(1500);
        Check($"en pausa no avanza ({a} pendientes de {total})", w.Pending == a && a > 0);
        w.PressPause(); for (int i = 0; i < 100 && w.Pending == a; i++) await Task.Delay(50);
        Check($"al seguir avanza ({w.Pending} pendientes)", w.Pending < a && w.Pending > 0);
        w.PressStop(); await Task.Delay(1000); int left = w.Tracks.Count;
        Check($"al detener quedan solo las {left} analizadas", !w.Busy && left > 0 && left < total && w.Tracks.All(t => t.Result != null));
        w.AddPaths(files); await Task.Delay(300); while (w.Busy) await Task.Delay(50);
        Check($"al volver a añadir se completan las {total}", w.Tracks.Count == total && w.Tracks.All(t => t.Result is { Verdict: not Verdict.Error }));
        var m = w.OpenMenu(); await Task.Delay(300);
        Save(m, (int)m.ActualWidth, (int)m.ActualHeight, Path.Combine(dir, "menu.png")); m.IsOpen = false;
        File.WriteAllLines(Path.Combine(dir, "resumen.txt"), log);
        Application.Current.Shutdown(log.All(l => l.StartsWith("BIEN")) ? 0 : 1);
    }

    /// <summary>--probar SALIDA --mover ARCHIVOS...: copia los archivos a SALIDA y aparta las copias falsas. Los originales no se tocan.</summary>
    static async Task MoveTest(MainWindow w, string dir, string[] files)
    {
        var log = new List<string>();
        void Check(string what, bool ok) => log.Add((ok ? "BIEN  " : "FALLO ") + what);
        dir = Path.GetFullPath(dir); string from = Path.Combine(dir, "musica"), to = Path.Combine(dir, "falsas"); Directory.CreateDirectory(from); Directory.CreateDirectory(to);
        foreach (var f in files) File.Copy(f, Path.Combine(from, Path.GetFileName(f)), true);
        w.AddPaths([from]); await Task.Delay(300); while (w.Tracks.Count == 0 || w.Busy) await Task.Delay(50);
        var fakes = w.Tracks.Where(t => t.Verdict == Verdict.Fake).ToList(); int rest = w.Tracks.Count - fakes.Count;
        File.WriteAllText(Path.Combine(to, fakes[0].Name), "ya estaba");
        string first = fakes[0].Name; var (ok, errors) = w.MoveTo(fakes, to);
        Check($"mueve las {fakes.Count} falsas sin errores", ok == fakes.Count && errors.Count == 0 && fakes.Count > 0);
        Check("no sobrescribe el que ya estaba", File.ReadAllText(Path.Combine(to, first)) == "ya estaba" && Directory.GetFiles(to).Length == fakes.Count + 1);
        Check($"deja en su sitio las otras {rest}", Directory.GetFiles(from).Length == rest);
        Check("la lista apunta al sitio nuevo", fakes.All(t => File.Exists(t.Path) && t.Folder == to));
        File.WriteAllText(Path.Combine(dir, "informe.csv"), w.Report(), new System.Text.UTF8Encoding(true));
        File.WriteAllLines(Path.Combine(dir, "resumen.txt"), log);
        Application.Current.Shutdown(log.All(l => l.StartsWith("BIEN")) ? 0 : 1);
    }

    /// <summary>--probar SALIDA --reconstruir ARCHIVOS...: copia los archivos a SALIDA, cancela una reconstrucción a medias y luego las hace todas.</summary>
    static async Task RebuildTest(MainWindow w, string dir, string[] files)
    {
        var log = new List<string>();
        void Check(string what, bool ok) => log.Add((ok ? "BIEN  " : "FALLO ") + what);
        string from = Path.Combine(Path.GetFullPath(dir), "musica"), made = Path.Combine(from, "Reconstruidas"); Directory.CreateDirectory(from);
        foreach (var f in files) File.Copy(f, Path.Combine(from, Path.GetFileName(f)), true);
        string Hash() => string.Join(",", Directory.GetFiles(from).Order().Select(f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))));
        string before = Hash(); int original = files.Length;
        w.AddPaths([from]); await Task.Delay(300); while (w.Tracks.Count == 0 || w.Busy) await Task.Delay(50);
        var todo = w.Rebuildable; Check($"{todo.Count} de {original} se pueden reconstruir", todo.Count > 0);
        w.Select(todo[0]); await Task.Delay(1500); Shot(w, Path.Combine(dir, "ficha.png"));
        var m = w.OpenStores(); await Task.Delay(300); Save(m, (int)m.ActualWidth, (int)m.ActualHeight, Path.Combine(dir, "tiendas.png")); m.IsOpen = false;

        List<Job> Jobs(IEnumerable<Track> l) => [.. w.Saving.Plan(l).Where(j => !j.Done)];
        var run = w.Rebuild(Jobs(todo)); await Task.Delay(6000); w.PressCancelRebuild(); var (ok0, _) = await run;
        Check($"al cancelar no queda nada a medias ({ok0} terminadas)", !Directory.Exists(made) || Directory.GetFiles(made).Length == ok0);

        todo = [.. Jobs(w.Rebuildable).Select(j => j.Track)]; var sw = System.Diagnostics.Stopwatch.StartNew(); double worst = 0; bool mid = false;
        run = w.Rebuild(Jobs(todo));
        while (!run.IsCompleted)
        {
            var tick = System.Diagnostics.Stopwatch.StartNew(); await Task.Delay(50); worst = Math.Max(worst, tick.Elapsed.TotalMilliseconds - 50);
            if (!mid && sw.Elapsed.TotalSeconds > 12) { mid = true; Shot(w, Path.Combine(dir, "reconstruyendo.png")); }
        }
        var (ok, errors) = await run; double secs = sw.Elapsed.TotalSeconds; while (w.Busy) await Task.Delay(50);
        Check($"reconstruye {ok} de {todo.Count}: {todo.Sum(t => t.Duration):F0} s de música en {secs:F0} s con {w.RebuildDevice}; mayor parón {worst:F0} ms {string.Join(" | ", errors)}", ok == todo.Count && worst < 400);
        Check("los originales quedan intactos", Hash() == before);
        var news = w.Tracks.Where(t => t.Folder.EndsWith("Reconstruidas")).ToList();
        Check($"las {news.Count} nuevas están en la lista, marcadas como reconstruidas", news.Count == ok + ok0 && news.All(t => t.Result is { Issues: var i } && i.HasFlag(Issues.Rebuilt) && t.Club == ClubAdvice.Listen));
        Check("el botón ya no cuenta las hechas", (string)w.RebuildButton.Content == "Reconstruir con IA");
        Check("por defecto salen en MP3", news.All(t => t.Name.EndsWith(".mp3")));
        Check("no se ofrece reconstruir lo ya reconstruido", !w.Rebuildable.Any(news.Contains));
        await FolderTest(w, dir, from, Check);
        foreach (var (a, b) in new[] { ("01. Artista - Tema (Original Mix) (320 kbps).mp3", "Artista Tema (Original Mix)"), ("Artista_-_Tema [Official Video].m4a", "Artista Tema"), ("Blue Monday 320.mp3", "Blue Monday"), ("99 Luftballons.mp3", "99 Luftballons"), ("128.mp3", "128") }) Check($"busca «{MainWindow.SearchText(a)}»", MainWindow.SearchText(a) == b);
        if (news.Count > 0) { w.Select(news[0]); await Task.Delay(2500); Shot(w, Path.Combine(dir, "reconstruida.png")); (w.Width, w.Height) = (w.MinWidth, w.MinHeight); w.Select(todo[0]); await Task.Delay(1500); Shot(w, Path.Combine(dir, "minima.png")); }
        log.Add(w.RebuildStatus); log.AddRange(w.Tracks.Select(t => $"{t.VerdictText}\t{t.ClubText}\t{t.Name}\t{t.RealQuality}\t{t.CutoffText}"));
        File.WriteAllLines(Path.Combine(dir, "resumen.txt"), log);
        Application.Current.Shutdown(log.Any(l => l.StartsWith("FALLO")) ? 1 : 0);
    }

    /// <summary>La ventana de formato y carpeta, y guardar en una carpeta elegida sin confundir dos canciones que se llaman igual.</summary>
    static async Task FolderTest(MainWindow w, string dir, string from, Action<string, bool> check)
    {
        string chosen = Path.Combine(Path.GetFullPath(dir), "elegida"), other = Path.Combine(Path.GetFullPath(dir), "otro disco"); Directory.CreateDirectory(chosen); Directory.CreateDirectory(other);
        var first = w.Rebuildable[0]; File.Copy(first.Path, Path.Combine(other, first.Name), true);
        w.AddPaths([other]); await Task.Delay(300); while (w.Busy) await Task.Delay(50);
        var twins = w.Rebuildable.Where(t => t.Name == first.Name).ToList(); check("hay dos canciones con el mismo nombre", twins.Count == 2);

        var d = new RebuildDialog(w.Saving, w.Rebuildable) { Owner = w }; d.Show(); await Task.Delay(600); Shot(d, Path.Combine(dir, "formato.png"));
        check($"avisa de las ya hechas: {d.InfoText}", d.CanGo && d.Todo.Count == 1 && d.InfoText.Contains("ya estaba"));
        w.Saving.Folder = Path.Combine(dir, "no existe"); w.Saving.UseFolder = true; d.Refresh(); await Task.Delay(400); check("no deja seguir si falta la carpeta", !d.CanGo && d.InfoText.StartsWith("No encuentro"));
        w.Saving.Folder = chosen; d.Close();

        foreach (var f in SaveFormat.All)
        {
            w.Saving.Format = f.Ext; var jobs = w.Saving.Plan(twins); var (ok, errors) = await w.Rebuild(jobs);
            check($"{f.Name}: las dos en la carpeta elegida, con nombres distintos {string.Join(" | ", errors)}", ok == 2 && Directory.GetFiles(chosen, "*." + f.Ext).Length == 2 && w.Saving.Plan(twins).All(j => j.Done));
        }
        check("no queda nada a medias en la carpeta elegida", Directory.GetFiles(chosen).Length == 2 * SaveFormat.All.Length);
        while (w.Busy) await Task.Delay(50);
        check("todas salen marcadas", w.Tracks.Where(t => t.Folder == chosen).ToList() is { Count: 8 } l && l.All(t => t.Result!.Issues.HasFlag(Issues.Rebuilt)));
        var s = RebuildSettings.Load(); check("recuerda carpeta y formato", s.Folder == chosen && s.UseFolder && s.Format == SaveFormat.All[^1].Ext && s.Made.Count >= 8);
        d = new RebuildDialog(w.Saving, w.Rebuildable) { Owner = w }; d.Show(); await Task.Delay(600); Shot(d, Path.Combine(dir, "formato-carpeta.png")); d.Close();
    }

    static void Shot(Window w, string file)
    {
        w.UpdateLayout(); var c = (FrameworkElement)w.Content; int W = (int)(c.ActualWidth + c.Margin.Left * 2), H = (int)(c.ActualHeight + c.Margin.Top * 2);
        var v = new DrawingVisual(); using (var d = v.RenderOpen()) { d.DrawRectangle(w.Background, null, new(0, 0, W, H)); d.DrawRectangle(new VisualBrush(c) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new(0, 0, W, H) }, null, new(0, 0, W, H)); }
        Save(v, W, H, file);
    }

    static void Save(Visual v, int width, int height, string file)
    {
        var b = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); b.Render(v);
        var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using var f = File.Create(file); e.Save(f);
    }
}
