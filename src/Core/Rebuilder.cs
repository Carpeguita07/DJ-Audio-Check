using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace DJAudioCheck.Core;

/// <summary>Zona a reconstruir: desde <paramref name="StartHz"/> solo donde haga falta, y desde <paramref name="FullHz"/> siempre.</summary>
public readonly record struct RebuildRange(double StartHz, double FullHz);

/// <summary>
/// Reconstruye los agudos que una compresión se llevó, con la red neuronal Apollo (Kai Li y Yi Luo, CC BY-SA 4.0).
/// Por debajo del corte se conserva el sonido de la canción tal cual; solo lo que falta por encima lo pone la red (ver docs/RECONSTRUCCION.md).
/// Una instancia procesa una canción cada vez.
/// </summary>
public sealed class Rebuilder(string modelFolder) : IDisposable
{
    /// <summary>Marca que se graba en el comentario de cada archivo creado, para no confundirlo nunca con un original.</summary>
    public const string Tag = "Agudos reconstruidos con IA por DJ Audio Check";
    public const int MaxMinutes = 20;
    const int Rate = 44100;
    /// <summary>Tamaño fijo de entrada del modelo y contexto que se descarta a cada lado. La red solo mira 56 tramas de 441 a cada lado: con 60 no hay costuras.</summary>
    const int Block = 4 * Rate, Pad = 60 * 441, Step = Block - 2 * Pad;

    /// <summary>
    /// Zona que conviene reconstruir, o <c>default</c> si no hay corte que reparar. Un MP3 puede llegar muy dañado desde 16 kHz aunque corte más arriba
    /// (esa última banda no tiene ajuste propio de volumen), pero no siempre: ahí se decide momento a momento (<see cref="Gate"/>).
    /// </summary>
    public static RebuildRange Plan(Measurements m, Judgement j)
    {
        if (j.Verdict == Verdict.Error || m.Info.Rebuilt || m.Silent || j.CutoffHz is < 3000 or >= 19850) return default;
        double full = j.CutoffHz - 350;
        if (!m.Info.IsMp3 && m.Mp3.Score < Judge.TraceSure) return new(full, full);
        // A 128 o menos, el último tramo antes del corte ya llega lleno de huecos: se rehace entero.
        if (j.CutoffHz < 17150) { double s = Math.Min(j.CutoffHz - 900, 14500); return new(s, s); }
        return new(15600, full);
    }

    /// <summary>Una pieza que tarde más que esto, en segundos, se acerca demasiado a los 2 s con los que Windows reinicia la gráfica.</summary>
    const double MaxPiece = 1.2;
    Network? _net; bool _gpu, _retry, _noGpu; int _failures;
    readonly float[] _in = new float[Block];

    /// <summary>Dónde se está calculando: «tarjeta gráfica» o «procesador».</summary>
    public string Device { get; private set; } = "";

    /// <summary>Crea la versión reconstruida en <paramref name="output"/> a 44,1 kHz. El original no se modifica.</summary>
    /// <remarks>El formato lo da la extensión: .mp3 (320 kbps), .wav, .flac o .aiff (24 bits).</remarks>
    /// <param name="range">Lo que devuelve <see cref="Plan"/>.</param>
    public void Run(string input, RebuildRange range, string output, IProgress<double>? progress, CancellationToken ct)
    {
        if (range.StartHz is < 2000 or > 20000 || range.FullHz < range.StartHz || range.FullHz > 20000) throw new ArgumentOutOfRangeException(nameof(range));
        // 1. Canción entera en memoria, a 44,1 kHz y en coma flotante.
        var ch = new List<List<float[]>>(); int channels = 0; long total = 0;
        var (info, _) = Decoder.Decode(input, i => channels = i.Channels, pcm =>
        {
            ct.ThrowIfCancellationRequested();
            int n = pcm.Length / channels; total += n;
            if (total > MaxMinutes * 60L * Rate) throw new DecodeException($"Dura más de {MaxMinutes} minutos.");
            if (ch.Count == 0) for (int c = 0; c < channels; c++) ch.Add([]);
            for (int c = 0; c < channels; c++) { var b = new float[n]; for (int k = 0; k < n; k++) b[k] = pcm[k * channels + c]; ch[c].Add(b); }
        }, ct, ["-af", $"aresample={Rate},aformat=channel_layouts=mono|stereo"]);
        if (total == 0) throw new DecodeException("El archivo no contiene audio.");
        var x = ch.Select(l => { var a = new float[total]; int p = 0; foreach (var b in l) { b.CopyTo(a, p); p += b.Length; } return a; }).ToArray(); ch.Clear();
        float peak = x.Max(a => a.Max(MathF.Abs)); if (peak < 1e-5f) throw new DecodeException("Está en silencio.");
        bool mono = channels == 2 && x[0].AsSpan().SequenceEqual(x[1]);

        // 2. La red, por trozos que se solapan. Si en la canción anterior falló la gráfica, se le da otra oportunidad.
        if (_retry) { _retry = false; Release(); }
        int work = mono ? 1 : channels; double steps = work * Math.Ceiling((double)total / Step), done = 0;
        var y = new float[channels][];
        for (int c = 0; c < work; c++)
        {
            y[c] = new float[total];
            for (long s = 0; s < total; s += Step)
            {
                ct.ThrowIfCancellationRequested();
                Array.Clear(_in); long from = Math.Max(0, s - Pad), to = Math.Min(total, s - Pad + Block); float max = 0;
                for (long k = from; k < to; k++) { float v = x[c][k] / peak; _in[k - s + Pad] = v; max = Math.Max(max, MathF.Abs(v)); }
                if (max > 1e-5f)
                {
                    var o = Infer(ct); int n = (int)Math.Min(Step, total - s);
                    for (int k = 0; k < n; k++) y[c][s + k] = o[Pad + k] * peak;
                }
                progress?.Report(++done / steps * 0.97);
            }
            // 3. De la red solo se toma lo que hay por encima del corte.
            Blend(x[c], y[c], range);
        }
        if (mono) y[1] = y[0];

        // 4. Si los agudos nuevos hacen pasar algún pico del máximo, se baja todo por igual: recortarlo ensuciaría.
        // El MP3 mueve un poco los picos al comprimir, así que necesita más margen.
        float top = y.Max(a => a.Max(MathF.Abs)), limit = Path.GetExtension(output).Equals(".mp3", StringComparison.OrdinalIgnoreCase) ? 0.95f : 0.99f, gain = top > limit ? limit / top : 1;
        Write(input, output, y, gain, info, ct);
        progress?.Report(1);
    }

    /// <summary>
    /// y = x + (y − x) por encima del corte, con un filtro de fase lineal: lo de abajo queda idéntico al original.
    /// Entre <c>StartHz</c> y <c>FullHz</c> se mezcla según lo dañada que esté esa zona en cada momento.
    /// </summary>
    static void Blend(float[] x, float[] y, RebuildRange range)
    {
        const int Half = 512; float[] hs = LowPass(range.StartHz, Half), hf = LowPass(range.FullHz, Half);
        var gate = range.FullHz - range.StartHz < 1200 ? null : Gate(x, y, 16100, range.FullHz - 50);
        var d = new float[x.Length + 2 * Half]; for (int i = 0; i < x.Length; i++) d[i + Half] = y[i] - x[i];
        Parallel.For(0, (x.Length + 65535) / 65536, b =>
        {
            for (int i = b * 65536; i < Math.Min(x.Length, (b + 1) * 65536); i++)
            {
                float g = 1; if (gate != null) { int q = Math.DivRem(i, Hop, out int r); g = gate[q] + (gate[q + 1] - gate[q]) * r / Hop; }
                float low = (g > 0 ? g * Dot(hs, d, i) : 0) + (g < 1 ? (1 - g) * Dot(hf, d, i) : 0);
                y[i] = x[i] + d[i + Half] - low;
            }
        });
    }

    static float Dot(float[] h, float[] d, int at)
    {
        int w = Vector<float>.Count, k = 0; var acc = Vector<float>.Zero; for (; k <= h.Length - w; k += w) acc += new Vector<float>(h, k) * new Vector<float>(d, at + k);
        float s = Vector.Sum(acc); for (; k < h.Length; k++) s += h[k] * d[at + k]; return s;
    }

    static float[] LowPass(double hz, int half)
    {
        var h = new double[2 * half + 1];
        for (int i = -half; i <= half; i++)
        {
            double w = 2 * hz / Rate, s = i == 0 ? w : Math.Sin(Math.PI * w * i) / (Math.PI * i), u = (double)i / half;
            h[i + half] = s * (0.35875 + 0.48829 * Math.Cos(Math.PI * u) + 0.14128 * Math.Cos(2 * Math.PI * u) + 0.01168 * Math.Cos(3 * Math.PI * u));
        }
        double sum = h.Sum(); return [.. h.Select(v => (float)(v / sum))];
    }

    const int Hop = 512;

    /// <summary>
    /// Cuánto fiarse de la red en la zona dudosa, cada 512 muestras: 0 si la canción conserva ahí su energía (a menos de 2 dB de lo que propone la red)
    /// y 1 si le faltan más de 6 dB. Umbrales elegidos midiendo contra originales.
    /// </summary>
    static float[] Gate(float[] x, float[] y, double lo, double hi)
    {
        const int N = 2048; int frames = x.Length / Hop + 2, a = (int)Math.Ceiling(lo * N / Rate), b = (int)(hi * N / Rate); var fft = new Fft(N); var raw = new float[frames];
        var win = new float[N]; for (int i = 0; i < N; i++) win[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / N));
        Parallel.For(0, frames, () => (new float[N], new float[N]), (f, _, buf) =>
        {
            // Las dos señales en una sola transformada: una en la parte real y otra en la imaginaria.
            var (re, im) = buf; var order = fft.Order; int s = f * Hop - N / 2;
            for (int i = 0; i < N; i++) { int k = s + i, o = order[i]; bool ok = k >= 0 && k < x.Length; re[o] = ok ? x[k] * win[i] : 0; im[o] = ok ? y[k] * win[i] : 0; }
            fft.RunReordered(re, im); double ex = 0, ey = 0;
            for (int k = a; k < b; k++)
            {
                double r1 = re[k], i1 = im[k], r2 = re[N - k], i2 = im[N - k];
                ex += (r1 + r2) * (r1 + r2) + (i1 - i2) * (i1 - i2); ey += (i1 + i2) * (i1 + i2) + (r2 - r1) * (r2 - r1);
            }
            double floor = 4e-7 * (b - a); raw[f] = (float)Math.Clamp((10 * Math.Log10((ey + floor) / (ex + floor)) - 2) / 4, 0, 1); return buf;
        }, _ => { });
        // Suavizado de unos 50 ms para que la mezcla no se oiga cambiar.
        const int R = 4; var w = new float[2 * R + 1]; for (int i = -R; i <= R; i++) w[i + R] = (float)(0.5 + 0.5 * Math.Cos(Math.PI * i / (R + 1))); float sum = w.Sum();
        var g = new float[frames]; for (int f = 0; f < frames; f++) { float v = 0; for (int i = -R; i <= R; i++) v += w[i + R] * raw[Math.Clamp(f + i, 0, frames - 1)]; g[f] = Math.Clamp(v / sum, 0, 1); }
        return g;
    }

    // ---------- Red neuronal ----------

    float[] Infer(CancellationToken ct)
    {
        if (_net == null) Open();
        try { return _net!.Run(_in, ct); }
        catch (Exception e) when (_gpu && !ct.IsCancellationRequested && IsGpuFailure(e))
        {
            // La tarjeta gráfica ha fallado (memoria ocupada por otro programa, controlador...): esta canción sigue con el procesador.
            Release(); Use(OpenCpu(), false); GpuFailed();
            return _net!.Run(_in, ct);
        }
    }

    static bool IsGpuFailure(Exception e) => e is OnnxRuntimeException or InvalidDataException;

    /// <summary>Un fallo suelto se perdona y se prueba otra vez en la canción siguiente. Al segundo se deja la gráfica en paz: cada fallo puede hacer parpadear la pantalla.</summary>
    void GpuFailed() { if (++_failures < 2) _retry = true; else _noGpu = true; }

    void Use(Network n, bool gpu) { _net = n; _gpu = gpu; Device = gpu ? "tarjeta gráfica" : "procesador"; }

    /// <summary>Suelta la memoria (también la de la tarjeta gráfica). Se vuelve a preparar sola si hace falta.</summary>
    public void Release() { _net?.Dispose(); _net = null; _gpu = false; }

    /// <summary>Elige lo más rápido. Algunas gráficas integradas son más lentas que el procesador, así que si va justa se comparan.</summary>
    void Open()
    {
        if (!File.Exists(Path.Combine(modelFolder, "entra.onnx"))) throw new FileNotFoundException("Falta el modelo de reconstrucción. Vuelve a instalar el programa.");
        OrtEnv.Instance().DisableTelemetryEvents();     // nada sale del ordenador
        var gpu = _noGpu || Environment.GetEnvironmentVariable("DJAC_SIN_GPU") == "1" ? null : OpenGpu();
        if (gpu != null)
        {
            try
            {
                gpu.Run(_in, default); double g = Time(gpu);           // la primera vuelta incluye la preparación
                if (gpu.Slowest < MaxPiece)
                {
                    if (g < 2) { Use(gpu, true); return; }
                    var cpu = OpenCpu(); cpu.Run(_in, default);
                    if (Time(cpu) >= g) { cpu.Dispose(); Use(gpu, true); return; }
                    gpu.Dispose(); Use(cpu, false); return;
                }
                _noGpu = true; gpu.Dispose();
            }
            catch (Exception e) when (IsGpuFailure(e)) { GpuFailed(); gpu.Dispose(); }
        }
        Use(OpenCpu(), false);
    }

    double Time(Network n) { var t = Stopwatch.StartNew(); n.Run(_in, default); return t.Elapsed.TotalSeconds; }

    Network OpenCpu() { using var o = new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_FATAL }; return new(modelFolder, o); }

    Network? OpenGpu()
    {
        // DirectML funciona con cualquier tarjeta con DirectX 12. Primero la más potente; si eso no se admite, la principal.
        foreach (var add in (Action<SessionOptions>[])[o => o.AppendExecutionProvider("DML", new() { ["performance_preference"] = "high_performance" }), o => o.AppendExecutionProvider_DML(0)])
            try
            {
                using var o = new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_FATAL, EnableMemoryPattern = false, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
                add(o); return new(modelFolder, o);
            }
            catch (Exception e) when (e is OnnxRuntimeException or DllNotFoundException or EntryPointNotFoundException or ArgumentException or NotSupportedException) { }
        return null;
    }

    // ---------- Guardar ----------

    static void Write(string input, string output, float[][] y, float gain, SourceInfo info, CancellationToken ct)
    {
        string part = output + ".parcial";
        try
        {
            // El WAV no admite portada; lo demás, sí.
            var (cover, format) = Path.GetExtension(output).ToLowerInvariant() switch
            {
                ".mp3" => (true, (string[])["-c:a", "libmp3lame", "-b:a", "320k", "-compression_level", "0", "-id3v2_version", "3", "-f", "mp3"]),
                ".flac" => (true, ["-c:a", "flac", "-sample_fmt", "s32", "-bits_per_raw_sample", "24", "-f", "flac"]),
                ".wav" => (false, ["-c:a", "pcm_s24le", "-f", "wav"]),
                ".aiff" => (true, ["-c:a", "pcm_s24be", "-write_id3v2", "1", "-f", "aiff"]),
                var x => throw new ArgumentException("Formato no admitido: " + x)
            };
            cover &= info.HasCover;
            string? error = Encode(input, part, y, gain, info, cover, format, ct);
            if (error != null && cover) error = Encode(input, part, y, gain, info, false, format, ct);     // portada en un formato raro: se guarda sin ella
            if (error != null) throw new IOException("No se pudo guardar: " + error);
            File.Move(part, output);
        }
        finally { try { File.Delete(part); } catch { } }
    }

    static string? Encode(string input, string part, float[][] y, float gain, SourceInfo info, bool cover, string[] format, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(Decoder.FfmpegPath) { RedirectStandardInput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardErrorEncoding = System.Text.Encoding.UTF8 };
        string[] a = ["-hide_banner", "-v", "error", "-y", "-f", "f32le", "-ar", Rate.ToString(CultureInfo.InvariantCulture), "-ac", y.Length.ToString(), "-i", "pipe:0", "-i", "file:" + input, "-map", "0:a",
            .. cover ? (string[])["-map", "1:v:0", "-c:v", "copy", "-disposition:v:0", "attached_pic"] : [], "-map_metadata", info.Container == "ogg" ? "1:s:a:0" : "1",
            "-metadata", "comment=" + Tag, .. format, "file:" + part];
        foreach (var s in a) psi.ArgumentList.Add(s);
        using var p = Process.Start(psi) ?? throw new IOException("No se pudo iniciar ffmpeg.");
        var err = p.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            using var o = p.StandardInput.BaseStream; int c = y.Length; var b = new float[65536 * c];
            for (int s = 0; s < y[0].Length; s += 65536)
            {
                ct.ThrowIfCancellationRequested(); int n = Math.Min(65536, y[0].Length - s);
                for (int j = 0; j < c; j++) for (int k = 0; k < n; k++) b[k * c + j] = y[j][s + k] * gain;
                o.Write(MemoryMarshal.AsBytes(b.AsSpan(0, n * c)));
            }
        }
        catch (IOException) { /* ffmpeg se ha cerrado: su mensaje dice por qué */ }
        catch (OperationCanceledException) { try { p.Kill(); } catch { } p.WaitForExit(); throw; }
        p.WaitForExit();
        return p.ExitCode == 0 ? null : err.Result.Trim() is { Length: > 0 } t ? t.Split('\n')[^1].Trim() : "error desconocido";
    }

    public void Dispose() => Release();
}
