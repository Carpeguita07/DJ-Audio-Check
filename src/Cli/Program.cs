using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using DJAudioCheck.Core;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = System.Text.Encoding.UTF8;
int threads = Environment.ProcessorCount; string? ff = null, model = null, outDir = null; var files = new List<string>();
for (int i = 0; i < args.Length; i++)
    if (args[i] == "-j") threads = int.Parse(args[++i]);
    else if (args[i] == "-ffmpeg") ff = args[++i];
    else if (args[i] == "-reconstruir") { model = args[++i]; outDir = args[++i]; }     // -reconstruir CARPETA_MODELO CARPETA_SALIDA archivos...
    else if (Directory.Exists(args[i])) files.AddRange(Directory.EnumerateFiles(args[i], "*", SearchOption.AllDirectories));
    else files.Add(args[i]);
if (ff != null) Decoder.FfmpegPath = ff;
if (model != null)
{
    using var rb = new Rebuilder(model); Directory.CreateDirectory(outDir!);
    foreach (var f in files)
    {
        var m0 = Analyzer.Measure(f); var j0 = Judge.Decide(m0); var range = Rebuilder.Plan(m0, j0); if (range.StartHz == 0) { Console.WriteLine($"{Path.GetFileName(f)};sin corte que reconstruir;{j0.CutoffHz:F0};{j0.Verdict}"); continue; }
        string o = Path.Combine(outDir!, Path.GetFileName(f) + ".aiff"); File.Delete(o); var t = Stopwatch.StartNew(); rb.Run(f, range, o, null, default); double s = t.Elapsed.TotalSeconds;
        var m1 = Analyzer.Measure(o); var j1 = Judge.Decide(m1); Console.WriteLine($"{Path.GetFileName(f)};{j0.Verdict};{j0.CutoffHz:F0};{s:F1} s;{rb.Device};{j1.RealQuality};{m1.Info.Rebuilt};corte despues {m1.High.Hz:F0}/{m1.High.Drop:F0} dB;pico {m1.Peak:F1}");
    }
    return;
}
var res = new ConcurrentDictionary<string, string>(); var sw = Stopwatch.StartNew();
Parallel.ForEach(Partitioner.Create(files, EnumerablePartitionerOptions.NoBuffering), new ParallelOptions { MaxDegreeOfParallelism = threads }, f =>
{
    try
    {
        var m = Analyzer.Measure(f);
        var j = Judge.Decide(m);
        string E(Edge e) => $"{e.Hz:F0};{e.Drop:F1};{e.Before:F0};{e.After:F0};{e.Width:F0}";
        res[f] = $"{m.Info.Codec};{m.Info.Kbps};{(m.Info.Vbr ? "VBR" : "CBR")};{(m.Info.Lame ? "LAME" : "")}/{m.Info.LowpassHz}/U{m.Ultra.Hz:F0}:{m.Ultra.Drop:F0};{m.Info.SampleRate};{m.Duration:F1};{E(m.Mean)};{E(m.High)};{m.Mp3.Offset};{m.Mp3.Score:F1}:{m.Mp3.Depth:F4};{m.Aac.Offset};{m.Aac.Score:F1};{m.Peak:F1};{m.ClippedPercent:F3};{m.Mono};{m.PaddedTo24};{m.DecodeErrors};{j.Verdict};{j.Confidence};{j.RealQuality}";
    }
    catch (Exception e) { res[f] = "ERROR;" + e.Message; }
});
Console.WriteLine("archivo;codec;kbps;modo;encoder;hz;dur;eHz;eDrop;ePre;ePost;eW;hHz;hDrop;hPre;hPost;hW;mp3Off;mp3;aacOff;aac;pico;clip;mono;pad;errores;veredicto;confianza;calidad");
foreach (var f in files) Console.WriteLine($"{Path.GetFileName(f)};{res[f]}");
Console.Error.WriteLine($"{files.Count} archivos en {sw.Elapsed.TotalSeconds:F1} s · CPU propia {Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds:F1} s · GC {GC.CollectionCount(2)} ({GC.GetTotalPauseDuration().TotalSeconds:F1} s)");
