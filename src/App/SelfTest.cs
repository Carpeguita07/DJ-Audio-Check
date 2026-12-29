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
            Shot(w, Path.Combine(dir, "0-vacia.png"));
            var sw = System.Diagnostics.Stopwatch.StartNew(); double worst = 0;
            w.AddPaths(args[2..]); await Task.Delay(300);
            var tick = System.Diagnostics.Stopwatch.StartNew(); bool mid = false;
            while (w.Tracks.Count == 0 || w.Busy)
            {
                tick.Restart(); await Task.Delay(50); worst = Math.Max(worst, tick.Elapsed.TotalMilliseconds - 50);
                if (!mid && sw.Elapsed.TotalSeconds > 2) { mid = true; Shot(w, Path.Combine(dir, "1-analizando.png")); }
            }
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
            File.WriteAllLines(Path.Combine(dir, "resumen.txt"), [$"{w.Tracks.Count} canciones en {secs:F1} s; mayor parón de la ventana: {worst:F0} ms; memoria {Environment.WorkingSet >> 20} MB",
                .. w.Tracks.Select(t => $"{t.VerdictText}\t{t.Name}\t{t.Declared}\t{t.RealQuality}\t{t.Reason}")]);
            Application.Current.Shutdown(0);
        }
        catch (Exception e) { File.WriteAllText(Path.Combine(dir, "resumen.txt"), "ERROR " + e); Application.Current.Shutdown(1); }
    }

    static void Shot(Window w, string file)
    {
        w.UpdateLayout(); var c = (FrameworkElement)w.Content; int W = (int)(c.ActualWidth + c.Margin.Left * 2), H = (int)(c.ActualHeight + c.Margin.Top * 2);
        var v = new DrawingVisual(); using (var d = v.RenderOpen()) { d.DrawRectangle(w.Background, null, new(0, 0, W, H)); d.DrawRectangle(new VisualBrush(c) { Stretch = Stretch.None }, null, new(0, 0, W, H)); }
        var b = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32); b.Render(v);
        var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using var f = File.Create(file); e.Save(f);
    }
}
