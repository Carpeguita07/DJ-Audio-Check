using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace DJAudioCheck.Core;

/// <summary>Todas las mediciones de una canción. El veredicto se decide aparte, en <see cref="Judge"/>.</summary>
public sealed class Measurements
{
    public SourceInfo Info = new();
    public double Duration;
    public Edge Mean, High;                 // escalón en el espectro medio y en el de los momentos con más agudos
    public Edge Ultra;                      // solo en alta resolución: escalón donde acabaría un CD
    public TraceHit Mp3, Aac;               // huella de una compresión anterior (sin contar la del propio archivo)
    /// <summary>Huella MP3 en cada una de las 576 alineaciones, solo si hay algo que enseñar.</summary>
    public float[]? Mp3Curve;
    public double Peak;
    public double ClippedPercent;
    public bool Mono;
    public bool PaddedTo24;                 // archivo de 24 bits con solo 16 de contenido
    public int DecodeErrors;
    public bool Silent;
}

public static class Analyzer
{
    const int Granules = 40, Frames = 10, FirstSegments = 4;
    static readonly int SegLen = Math.Max(Mp3Trace.SamplesFor(Granules), AacTrace.SamplesFor(Frames));

    sealed class Segment { public long Start; public double Energy = -1; public float[] L = new float[SegLen], R = new float[SegLen]; }

    /// <summary>Recibe el audio por trozos y va acumulando todo lo que necesita el análisis.</summary>
    sealed class Stream(SourceInfo info)
    {
        readonly int _ch = info.Channels;
        public readonly SpectrumAccumulator Spec = new(info.SampleRate);
        readonly float[] _l = new float[Block(info.SampleRate)], _r = new float[Block(info.SampleRate)];
        int _fill, _clipRun, _sf;
        public long Total, Clipped;
        public double Diff, Level;
        public float Peak;
        public bool Only16 = true;
        // Trozos para la huella: el más fuerte de cada ventana de tiempo. Si hay demasiados, se funden de dos en dos.
        public readonly List<Segment> Segments = [];
        long _window = 15L * info.SampleRate; double _se; float[] _sl = new float[SegLen], _sr = new float[SegLen];

        static int Block(int rate) => SpectrumAccumulator.SizeFor(rate);

        public void Add(ReadOnlySpan<float> pcm)
        {
            while (pcm.Length >= _ch)
            {
                int n = Math.Min(pcm.Length / _ch, Math.Min(_l.Length - _fill, SegLen - _sf));
                var l = _l.AsSpan(_fill, n); var r = _r.AsSpan(_fill, n);
                Split(pcm, l, r);
                l.CopyTo(_sl.AsSpan(_sf)); r.CopyTo(_sr.AsSpan(_sf));
                Stats(l, r);
                Total += n; _fill += n; _sf += n; pcm = pcm[(n * _ch)..];
                if (_fill == _l.Length) { Spec.Add(_l, _r); _fill = 0; }
                if (_sf == SegLen) CloseSegment();
            }
        }

        public void Finish()
        {
            if (_fill <= _l.Length / 2 && Spec.Blocks > 0) return;
            Array.Clear(_l, _fill, _l.Length - _fill); Array.Clear(_r, _fill, _r.Length - _fill);
            Spec.Add(_l, _r);
        }

        void Split(ReadOnlySpan<float> x, Span<float> l, Span<float> r)
        {
            if (_ch == 1) { x[..l.Length].CopyTo(l); l.CopyTo(r); return; }
            int i = 0, n = l.Length;
            if (_ch == 2 && Avx.IsSupported)
            {
                ref float s = ref MemoryMarshal.GetReference(x);
                for (; i <= n - 8; i += 8)
                {
                    var a = Vector256.LoadUnsafe(ref s, (nuint)(2 * i)); var b = Vector256.LoadUnsafe(ref s, (nuint)(2 * i + 8));
                    var p = Avx.Permute2x128(a, b, 0x20); var q = Avx.Permute2x128(a, b, 0x31);
                    Avx.Shuffle(p, q, 0x88).CopyTo(l[i..]); Avx.Shuffle(p, q, 0xDD).CopyTo(r[i..]);
                }
            }
            for (; i < n; i++) { l[i] = x[i * _ch]; r[i] = x[i * _ch + 1]; }
        }

        void Stats(ReadOnlySpan<float> l, ReadOnlySpan<float> r)
        {
            int w = Vector<float>.Count, i = 0, n = l.Length;
            var max = Vector<float>.Zero; var sum = Vector<float>.Zero; var dif = Vector<float>.Zero; var sq = Vector<float>.Zero;
            for (; i <= n - w; i += w)
            {
                var a = new Vector<float>(l[i..]); var b = new Vector<float>(r[i..]);
                var aa = Vector.Abs(a); var ab = Vector.Abs(b);
                max = Vector.Max(max, Vector.Max(aa, ab)); sum += aa + ab; dif += Vector.Abs(a - b); sq += a * a + b * b;
            }
            float m = 0; for (int k = 0; k < w; k++) m = Math.Max(m, max[k]);
            double lv = Vector.Sum(sum), df = Vector.Sum(dif), en = Vector.Sum(sq);
            for (; i < n; i++)
            {
                float a = l[i], b = r[i];
                m = Math.Max(m, Math.Max(Math.Abs(a), Math.Abs(b))); lv += Math.Abs(a) + Math.Abs(b); df += Math.Abs(a - b); en += a * a + b * b;
            }
            Level += lv; Diff += df; _se += en; Peak = Math.Max(Peak, m);
            if (m >= ClipLevel)
                for (i = 0; i < n; i++)
                {
                    if (Math.Max(Math.Abs(l[i]), Math.Abs(r[i])) >= ClipLevel) { if (++_clipRun >= 3) Clipped += _clipRun == 3 ? 3 : 1; }
                    else _clipRun = 0;
                }
            else _clipRun = 0;
            if (Only16) foreach (float v in l) { float s = v * 32768f; if (s != MathF.Round(s)) { Only16 = false; break; } }
        }

        void CloseSegment()
        {
            long start = Total - SegLen; int idx = (int)(start / _window);
            while (Segments.Count <= idx) Segments.Add(new Segment());
            var s = Segments[idx];
            if (_se > s.Energy) { s.Energy = _se; s.Start = start; (s.L, _sl) = (_sl, s.L); (s.R, _sr) = (_sr, s.R); }
            _sf = 0; _se = 0;
            if (Segments.Count <= 16) return;
            for (int i = 0; i < Segments.Count; i += 2)
                Segments[i / 2] = i + 1 < Segments.Count && Segments[i + 1].Energy > Segments[i].Energy ? Segments[i + 1] : Segments[i];
            Segments.RemoveRange((Segments.Count + 1) / 2, Segments.Count - (Segments.Count + 1) / 2);
            _window *= 2;
        }
    }

    const float ClipLevel = 0.9995f;

    public static Measurements Measure(string path, CancellationToken ct = default)
    {
        var m = new Measurements(); Stream? s = null;
        var (info, errors) = Decoder.Decode(path, i => s = new Stream(i), pcm => { s!.Add(pcm); ct.ThrowIfCancellationRequested(); }, ct);
        if (s == null || s.Total == 0) throw new DecodeException("El archivo no contiene audio.");
        s.Finish();
        m.Info = info; m.DecodeErrors = errors; m.Duration = (double)s.Total / info.SampleRate;
        m.Peak = 20 * Math.Log10(s.Peak + 1e-9); m.ClippedPercent = 100.0 * s.Clipped / s.Total;
        m.Mono = info.Channels == 1 || s.Diff < s.Level * 1e-4;
        m.PaddedTo24 = s.Only16 && info.BitsPerSample >= 24 && info.IsLossless;
        m.Silent = s.Level / s.Total < 1e-5;
        if (m.Silent) return m;

        double top = info.SampleRate / 2.0;
        var loud = s.Spec.LoudMean();
        m.Mean = SpectrumAccumulator.FindEdge(loud, s.Spec.BinHz, 9000, top - 300);
        m.High = SpectrumAccumulator.FindEdge(s.Spec.Percentile(.95), s.Spec.PercentileBandHz, 9000, top - 300);
        if (info.SampleRate > 50000) m.Ultra = SpectrumAccumulator.FindEdge(loud, s.Spec.BinHz, 20800, 25200);
        Traces(m, s.Segments, ct);
        return m;
    }

    static void Traces(Measurements m, List<Segment> segs, CancellationToken ct)
    {
        var all = segs.Where(s => s.Energy > 1e-3).OrderByDescending(s => s.Energy).ToList();
        // La rejilla del propio archivo no cuenta como huella de otra compresión.
        int[] ownMp3 = m.Info.IsMp3 ? OwnMp3 : [], ownAac = m.Info.IsAac ? [0] : [];
        var mono = new float[SegLen];
        var c3 = new double[2][]; var cA = new double[2][];
        for (int c = 0; c < 2; c++) { c3[c] = new double[Mp3Trace.Grid]; cA[c] = new double[AacTrace.Grid]; }
        bool do3 = true, doA = true; int n3 = 0, nA = 0;
        for (int from = 0, count = FirstSegments; from < all.Count && (do3 || doA); from += count, count = all.Count)
        {
            foreach (var s in all.Skip(from).Take(count))
                for (int c = 0; c < (m.Mono ? 1 : 2); c++)
                {
                    ct.ThrowIfCancellationRequested();
                    float[] x = s.L;
                    if (c == 1) { for (int i = 0; i < SegLen; i++) mono[i] = (s.L[i] + s.R[i]) * .5f; x = mono; }
                    if (do3) Mp3Trace.Accumulate(x, s.Start, Granules, c3[c]);
                    if (doA) AacTrace.Accumulate(x, s.Start, Frames, AacTrace.Sine, cA[c]);
                }
            int added = Math.Min(count, all.Count - from);
            if (do3) m.Mp3 = Max(c3, ownMp3, n3 += added);
            if (doA) m.Aac = Max(cA, ownAac, nA += added);
            // Resultado claro: basta. Si queda en la zona de duda se añade el resto de trozos: una huella real crece, el ruido no.
            do3 &= m.Mp3.Score is > 4.8 and < 14; doA &= m.Aac.Score is > 7 and < 14;
        }
        if (m.Mp3.Score >= Judge.TraceHint) m.Mp3Curve = Curve(c3, ownMp3);
    }

    static float[] Curve(double[][] curves, int[] own)
    {
        float[] a = new float[Mp3Trace.Grid], b = new float[Mp3Trace.Grid];
        double sa = TraceStats.Best(curves[0], own, 24, a).Score, sb = curves[1][0] == 0 ? 0 : TraceStats.Best(curves[1], own, 24, b).Score;
        return sa >= sb ? a : b;
    }

    static TraceHit Max(double[][] curves, int[] own, int segments)
    {
        TraceHit a = TraceStats.Best(curves[0], own, 24), b = curves[1][0] == 0 ? default : TraceStats.Best(curves[1], own, 24);
        var h = a.Score >= b.Score ? a : b;
        return h with { Depth = h.Depth / segments };
    }

    /// <summary>Alineación de la rejilla de un MP3 descodificado sin recortar el retardo, y su eco a media trama.</summary>
    public static readonly int[] OwnMp3 = [1, 289];
}
