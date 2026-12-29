using System.Numerics;

namespace DJAudioCheck.Core;

/// <summary>Un escalón en el espectro: dónde cae, cuánto y cómo de vertical es.</summary>
public readonly record struct Edge(double Hz, double Drop, double Before, double After, double Width);

/// <summary>Acumula el espectro de toda la canción, por niveles de volumen y por tramos de tiempo.</summary>
public sealed class SpectrumAccumulator
{
    const int LevelStep = 3, Levels = 50, BandBins = 4;
    public readonly int N, SampleRate;
    readonly int _group;
    readonly Fft _fft;
    readonly float[] _win, _re, _im, _pow, _grp;
    readonly float[]?[] _byLevel = new float[Levels][];
    readonly int[] _count = new int[Levels];
    readonly List<float[]> _groups = [];
    int _inGroup;

    static readonly Dictionary<int, (Fft, float[])> Tables = [];

    public SpectrumAccumulator(int sampleRate)
    {
        SampleRate = sampleRate;
        N = SizeFor(sampleRate);
        lock (Tables)
        {
            if (!Tables.TryGetValue(N, out var t))
            {
                var w = new float[N];
                for (int i = 0; i < N; i++) w[i] = (float)((0.5 - 0.5 * Math.Cos(2 * Math.PI * (i + .5) / N)) * 4 / N);
                Tables[N] = t = (new Fft(N), w);
            }
            (_fft, _win) = t;
        }
        _re = new float[N]; _im = new float[N]; _pow = new float[N / 2]; _grp = new float[N / 2 / BandBins];
        _group = Math.Max(1, (int)(0.75 * sampleRate / N));
    }

    public static int SizeFor(int sampleRate) => sampleRate > 100000 ? 16384 : sampleRate > 50000 ? 8192 : 4096;

    public double BinHz => (double)SampleRate / N;
    public int Blocks { get; private set; }

    /// <summary>Añade un bloque de N muestras. Los dos canales van en una sola FFT (uno real y otro imaginario).</summary>
    public void Add(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        var ord = _fft.Order;
        for (int i = 0; i < N; i++) { int k = ord[i]; float w = _win[i]; _re[k] = left[i] * w; _im[k] = right[i] * w; }
        _fft.RunReordered(_re, _im);
        double e = 0; int from = Math.Max(1, (int)(200 / BinHz));
        for (int k = 1; k < N / 2; k++)
        {
            float a = _re[k], b = _im[k], c = _re[N - k], d = _im[N - k];
            float p = (a * a + b * b + c * c + d * d) * 0.25f;
            _pow[k] = p;
            if (k >= from) e += p;
        }
        Blocks++;
        for (int k = 0; k < _pow.Length; k++) _grp[k / BandBins] += _pow[k];
        if (++_inGroup == _group) FlushGroup();
        if (e < 1e-10) return;       // silencio
        int lv = Math.Clamp((int)((10 * Math.Log10(e) + 120) / LevelStep), 0, Levels - 1);
        FastMath.MulAdd(_pow, 1f, _byLevel[lv] ??= new float[N / 2]);
        _count[lv]++;
    }

    void FlushGroup()
    {
        var g = new float[_grp.Length];
        for (int i = 0; i < g.Length; i++) g[i] = _grp[i] / (_inGroup * BandBins);
        _groups.Add(g); Array.Clear(_grp); _inGroup = 0;
    }

    /// <summary>Espectro medio (dB) del 70 % más fuerte de la canción.</summary>
    public double[] LoudMean()
    {
        int total = _count.Sum(), need = Math.Max(1, (int)(total * 0.7)), used = 0;
        var s = new double[N / 2];
        for (int l = Levels - 1; l >= 0 && used < need; l--)
        {
            if (_byLevel[l] is not { } a) continue;
            for (int k = 0; k < s.Length; k++) s[k] += a[k];
            used += _count[l];
        }
        for (int k = 0; k < s.Length; k++) s[k] = 10 * Math.Log10(s[k] / Math.Max(1, used) + 1e-20);
        return s;
    }

    /// <summary>Percentil del nivel de cada frecuencia a lo largo de la canción (dB, en bandas de 4 líneas).</summary>
    public double[] Percentile(double q)
    {
        if (_groups.Count == 0 && _inGroup > 0) FlushGroup();
        var r = new double[_grp.Length]; var c = new float[_groups.Count];
        if (c.Length == 0) return r;
        for (int b = 0; b < r.Length; b++)
        {
            for (int g = 0; g < c.Length; g++) c[g] = _groups[g][b];
            Array.Sort(c);
            r[b] = 10 * Math.Log10(c[(int)(q * (c.Length - 1))] + 1e-20);
        }
        return r;
    }

    public double PercentileBandHz => BinHz * BandBins;

    /// <summary>Busca el escalón más pronunciado entre dos frecuencias.</summary>
    public static Edge FindEdge(double[] db, double binHz, double fromHz, double toHz)
    {
        int n = db.Length, w = Math.Max(4, (int)(400 / binHz)), h = w / 2;
        var cum = new double[n + 1];
        for (int i = 0; i < n; i++) cum[i + 1] = cum[i] + db[i];
        double Mean(int a, int b) { a = Math.Clamp(a, 0, n - 1); b = Math.Clamp(b, a + 1, n); return (cum[b] - cum[a]) / (b - a); }
        int best = -1; double bd = double.MinValue;
        int lo = Math.Max(w, (int)(fromHz / binHz)), hi = Math.Min(n - h - 2, (int)(toHz / binHz));
        for (int i = lo; i < hi; i++)
        {
            double d = Mean(i - w, i - h) - Mean(i + h, i + w);
            if (d > bd) { bd = d; best = i; }
        }
        if (best < 0) return default;
        double pre = Mean(best - w, best - h), post = Mean(best + h, best + w);
        // Anchura: del 20 % al 80 % de la caída.
        double a20 = pre - .2 * bd, a80 = pre - .8 * bd; int s = Math.Max(1, (int)(45 / binHz));
        int i0 = best - w, i1;
        while (i0 < best + w && Mean(i0 - s / 2, i0 + s / 2 + 1) > a20) i0++;
        i1 = i0; while (i1 < best + w && Mean(i1 - s / 2, i1 + s / 2 + 1) > a80) i1++;
        // El corte es el punto medio de la caída, más estable que el centro de la ventana.
        double a50 = pre - .5 * bd; int im = i0; while (im < best + w && Mean(im - s / 2, im + s / 2 + 1) > a50) im++;
        double after = Mean(best + w, n - Math.Max(2, (int)(200 / binHz)));
        return new(im * binHz, bd, pre, best + w >= n - 2 * (int)(200 / binHz) ? post : after, (i1 - i0) * binHz);
    }
}
