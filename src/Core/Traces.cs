using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DJAudioCheck.Core;

/// <summary>Resultado de buscar la rejilla de un códec: posición y lo que sobresale del ruido.</summary>
/// <param name="Offset">Desplazamiento en muestras de la rejilla encontrada.</param>
/// <param name="Depth">Profundidad absoluta (en log2). No depende de la duración, por eso indica la calidad de la compresión anterior.</param>
/// <param name="Score">Cuántas desviaciones típicas (robustas) baja el mínimo. En audio limpio ronda 3.</param>
public readonly record struct TraceHit(int Offset, double Score, double Depth);

static class FastMath
{
    public static void MulAdd(ReadOnlySpan<float> x, float g, Span<float> acc)
    {
        int w = Vector<float>.Count, i = 0;
        var vg = new Vector<float>(g);
        for (; i <= x.Length - w; i += w)
            (new Vector<float>(acc[i..]) + new Vector<float>(x[i..]) * vg).CopyTo(acc[i..]);
        for (; i < x.Length; i++) acc[i] += x[i] * g;
    }
}

public static class TraceStats
{
    /// <summary>
    /// Busca el mínimo aislado más profundo. A cada punto se le resta la media de sus vecinos cercanos: una huella real
    /// es un pico de muy pocas muestras; los altibajos suaves que causa la propia música no cuentan.
    /// </summary>
    public static TraceHit Best(ReadOnlySpan<double> r, ReadOnlySpan<int> exclude = default, int guard = 0, float[]? curve = null)
    {
        const int Near = 7, Far = 22;
        int n = r.Length;
        var d = new double[n]; var ok = new bool[n];
        for (int i = 0; i < n; i++)
        {
            ok[i] = true;
            foreach (int e in exclude)
            {
                int q = Math.Abs(i - e) % n;
                if (Math.Min(q, n - q) <= guard) ok[i] = false;
            }
        }
        int best = -1; var vals = new List<double>(n);
        for (int i = 0; i < n; i++)
        {
            if (!ok[i]) continue;
            double s = 0; int c = 0;
            for (int k = Near; k <= Far; k++)
            {
                int a = (i + k) % n, b = (i - k + n) % n;
                if (ok[a]) { s += r[a]; c++; }
                if (ok[b]) { s += r[b]; c++; }
            }
            if (c == 0) continue;
            d[i] = r[i] - s / c; vals.Add(d[i]);
            if (best < 0 || d[i] < d[best]) best = i;
        }
        if (best < 0) return new(-1, 0, 0);
        double min = d[best], med = Median(vals);
        for (int i = 0; i < vals.Count; i++) vals[i] = Math.Abs(vals[i] - med);
        double sigma = 1.4826 * Median(vals) + 3e-4;
        if (curve != null) for (int i = 0; i < n; i++) curve[i] = ok[i] ? (float)((med - d[i]) / sigma) : 0;
        return new(best, (med - min) / sigma, med - min);
    }

    public static double Median(List<double> v)
    {
        if (v.Count == 0) return 0;
        v.Sort();
        return v[v.Count / 2];
    }
}

/// <summary>
/// Huella de MP3. Repite el análisis del códec (32 subbandas + MDCT de 18) en las 576 alineaciones posibles.
/// Si el audio pasó por un MP3, en una de ellas reaparecen los coeficientes que se redondearon a cero.
/// </summary>
public static class Mp3Trace
{
    public const int Grid = 576;
    const int BandLo = 3, BandHi = 20, Bands = BandHi - BandLo;
    static readonly float[] Window = BuildWindow();       // 512, orden temporal, con el signo del plegado
    static readonly float[] Cos = BuildCos();             // [banda, 32]
    static readonly float[] Mdct18 = BuildMdct();       // [18 líneas, 18]
    static readonly double[] Sin36 = [.. Enumerable.Range(0, 36).Select(i => Math.Sin(Math.PI / 36 * (i + .5)))];
    static readonly float[] Cs = new float[8], Ca = new float[8];

    static Mp3Trace()
    {
        double[] c = [-.6, -.535, -.33, -.185, -.095, -.041, -.0142, -.0037];
        for (int i = 0; i < 8; i++) { double q = Math.Sqrt(1 + c[i] * c[i]); Cs[i] = (float)(1 / q); Ca[i] = (float)(c[i] / q); }
    }

    /// <summary>Muestras necesarias para analizar g gránulos en todas las alineaciones.</summary>
    public static int SamplesFor(int g) => 32 * (18 * (g + 1) + 17) + 512;

    /// <summary>Suma en <paramref name="curve"/> (576) la energía logarítmica media de cada alineación.</summary>
    /// <param name="start">Posición absoluta del trozo en la canción, para poder sumar trozos distintos.</param>
    public static void Accumulate(ReadOnlySpan<float> x, long start, int granules, double[] curve)
    {
        int pos = 18 * granules, slots = pos + 18 + 17;
        var ws = _ws is { } old && old.Pos == pos ? old : _ws = new Workspace(pos, slots);
        float[] sub = ws.Sub, mdct = ws.Mdct, acc = ws.Acc, fold = ws.Fold;
        Span<float> y = stackalloc float[64], f = stackalloc float[32];
        for (int p = 0; p < 32; p++)
        {
            for (int t = 0; t < slots; t++)
            {
                var win = x.Slice(p + 32 * t, 512);
                y.Clear();
                for (int m = 0; m < 8; m++)
                {
                    var a = win.Slice(m * 64, 64); var h = Window.AsSpan(m * 64, 64);
                    for (int i = 0; i < 64; i += Vector<float>.Count)
                        (new Vector<float>(y[i..]) + new Vector<float>(a[i..]) * new Vector<float>(h[i..])).CopyTo(y[i..]);
                }
                // y está en orden temporal: y[63-j] corresponde a j. cos((2k+1)(j-16)pi/64) es simétrico en j=16.
                f[0] = y[63 - 16];
                for (int i = 1; i <= 16; i++) f[i] = y[63 - 16 - i] + y[63 - 16 + i];
                for (int i = 17; i < 32; i++) f[i] = y[63 - 16 - i] - y[63 - 80 + i];
                for (int b = 0; b < Bands; b++)
                    sub[b * slots + t] = Dot32(f, Cos.AsSpan(b * 32, 32));
            }
            // Solo se guardan dos bandas a la vez, para que todo quepa en la caché L2.
            Array.Clear(acc);
            int cur = 0, next = 18 * pos;
            Band(sub.AsSpan(0, slots), BandLo & 1, fold, mdct.AsSpan(cur, 18 * pos), pos);
            for (int b = 0; b < Bands; b++)
            {
                if (b + 1 < Bands)
                {
                    Band(sub.AsSpan((b + 1) * slots, slots), (b + 1 + BandLo) & 1, fold, mdct.AsSpan(next, 18 * pos), pos);
                    for (int i = 0; i < 8; i++)
                        Butterfly(mdct.AsSpan(cur + (17 - i) * pos, pos), mdct.AsSpan(next + i * pos, pos), Cs[i], Ca[i]);
                }
                AddLog2Rows(mdct.AsSpan(cur, 18 * pos), acc);
                (cur, next) = (next, cur);
            }
            for (int j = 0; j < 18; j++)
            {
                double sum = 0;
                for (int g = 0; g < granules; g++) sum += acc[j + 18 * g];
                curve[(int)((start + p + 32 * j) % Grid)] += sum / (granules * Bands * 18);
            }
        }
    }

    /// <summary>MDCT de una subbanda en todas las posiciones seguidas: las 18 alineaciones de todos los gránulos a la vez.</summary>
    static void Band(ReadOnlySpan<float> s, int odd, float[] fold, Span<float> o, int pos)
    {
        // Las 36 muestras se pliegan a 18 (simetría del coseno). En las bandas impares se cambia el signo de las muestras impares.
        for (int i = 0; i < 9; i++)
        {
            int even = (i & 1) == 0 ? 1 : 1 - 2 * odd, other = (i & 1) == 1 ? 1 : 1 - 2 * odd;
            Combine(s[i..], (float)Sin36[i] * even, s[(17 - i)..], -(float)Sin36[17 - i] * other, fold.AsSpan(i * pos, pos));
            Combine(s[(18 + i)..], (float)Sin36[18 + i] * even, s[(35 - i)..], (float)Sin36[35 - i] * other, fold.AsSpan((9 + i) * pos, pos));
        }
        for (int l = 0; l < 18; l++) Mix18(fold, pos, Mdct18, l * 18, o.Slice(l * pos, pos));
    }

    /// <summary>Suma en acc el log2 aproximado de las 18 filas.</summary>
    static void AddLog2Rows(ReadOnlySpan<float> x, Span<float> acc)
    {
        int w = Vector<float>.Count, n = acc.Length, i = 0;
        ref float r = ref MemoryMarshal.GetReference(x);
        var eps = new Vector<float>(1e-6f); var k = new Vector<float>(1f / (1 << 23)); var off = new Vector<float>(127f * 18);
        for (; i <= n - w; i += w)
        {
            var s = Vector<float>.Zero;
            for (int l = 0; l < 18; l++)
                s += Vector.ConvertToSingle(Vector.AsVectorInt32(Vector.Abs(Vector.LoadUnsafe(ref r, (nuint)(l * n + i))) + eps));
            (new Vector<float>(acc[i..]) + s * k - off).CopyTo(acc[i..]);
        }
        for (; i < n; i++)
            for (int l = 0; l < 18; l++) acc[i] += BitConverter.SingleToInt32Bits(MathF.Abs(x[l * n + i]) + 1e-6f) * (1f / (1 << 23)) - 127f;
    }

    static float Dot32(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var s = Vector<float>.Zero;
        for (int i = 0; i < 32; i += Vector<float>.Count) s += new Vector<float>(a[i..]) * new Vector<float>(b[i..]);
        return Vector.Sum(s);
    }

    static void Combine(ReadOnlySpan<float> x, float a, ReadOnlySpan<float> y, float b, Span<float> o)
    {
        int w = Vector<float>.Count, i = 0;
        var va = new Vector<float>(a); var vb = new Vector<float>(b);
        for (; i <= o.Length - w; i += w) (new Vector<float>(x[i..]) * va + new Vector<float>(y[i..]) * vb).CopyTo(o[i..]);
        for (; i < o.Length; i++) o[i] = x[i] * a + y[i] * b;
    }

    /// <summary>o = suma de las 18 filas de fold por sus 18 coeficientes.</summary>
    static void Mix18(float[] fold, int pos, float[] m, int mi, Span<float> o)
    {
        int w = Vector<float>.Count, i = 0;
        ref float f = ref fold[0]; ref float c = ref m[mi];
        for (; i <= pos - w; i += w)
        {
            var v0 = Vector.LoadUnsafe(ref f, (nuint)i) * c;
            var v1 = Vector.LoadUnsafe(ref f, (nuint)(pos + i)) * Unsafe.Add(ref c, 1);
            for (int k = 2; k < 18; k += 2)
            {
                v0 = Vector.MultiplyAddEstimate(Vector.LoadUnsafe(ref f, (nuint)(k * pos + i)), new Vector<float>(Unsafe.Add(ref c, k)), v0);
                v1 = Vector.MultiplyAddEstimate(Vector.LoadUnsafe(ref f, (nuint)((k + 1) * pos + i)), new Vector<float>(Unsafe.Add(ref c, k + 1)), v1);
            }
            (v0 + v1).CopyTo(o[i..]);
        }
        for (; i < pos; i++) { float s = 0; for (int k = 0; k < 18; k++) s += fold[k * pos + i] * m[mi + k]; o[i] = s; }
    }

    static void Butterfly(Span<float> u, Span<float> d, float cs, float ca)
    {
        int w = Vector<float>.Count, i = 0;
        var vs = new Vector<float>(cs); var va = new Vector<float>(ca);
        for (; i <= u.Length - w; i += w)
        {
            var a = new Vector<float>(u[i..]); var b = new Vector<float>(d[i..]);
            (a * vs + b * va).CopyTo(u[i..]); (b * vs - a * va).CopyTo(d[i..]);
        }
        for (; i < u.Length; i++) { float a = u[i], b = d[i]; u[i] = a * cs + b * ca; d[i] = b * cs - a * ca; }
    }

    static float[] BuildWindow()
    {
        var h = Prototype();
        var w = new float[512];
        for (int n = 0; n < 512; n++) w[511 - n] = (float)(h[n] * (((n >> 6) & 1) == 0 ? 1 : -1) / 18);
        return w;
    }

    static float[] BuildCos()
    {
        var c = new float[Bands * 32];
        for (int b = 0; b < Bands; b++)
            for (int i = 0; i < 32; i++) c[b * 32 + i] = (float)Math.Cos((2 * (b + BandLo) + 1) * i * Math.PI / 64);
        return c;
    }

    static float[] BuildMdct()
    {
        // cos(pi/72 (2i+19)(2l+1)): antisimétrico en la primera mitad (i, 17-i) y simétrico en la segunda (18+i, 35-i).
        var m = new float[18 * 18];
        for (int l = 0; l < 18; l++)
            for (int i = 0; i < 9; i++)
            {
                m[l * 18 + i] = (float)Math.Cos(Math.PI / 72 * (2 * i + 19) * (2 * l + 1));
                m[l * 18 + 9 + i] = (float)Math.Cos(Math.PI / 72 * (2 * (18 + i) + 19) * (2 * l + 1));
            }
        return m;
    }

    sealed class Workspace(int pos, int slots)
    {
        public readonly int Pos = pos;
        public readonly float[] Sub = new float[Bands * slots], Mdct = new float[2 * 18 * pos], Acc = new float[pos], Fold = new float[18 * pos];
    }
    [ThreadStatic] static Workspace? _ws;

    /// <summary>Filtro prototipo de la norma ISO 11172-3 (512 coeficientes).</summary>
    public static double[] Prototype()
    {
        var h = new double[512];
        for (int i = 0; i <= 256; i++) h[i] = IsoWindow.Half[i];
        for (int i = 1; i < 256; i++) h[512 - i] = (i & 63) == 0 ? IsoWindow.Half[i] : -IsoWindow.Half[i];
        for (int i = 0; i < 512; i++) h[i] *= (((i >> 6) & 1) == 1 ? -1.0 : 1.0) / 75038;
        return h;
    }
}

/// <summary>Media ventana de síntesis de la norma. En su propia clase para que esté lista antes que los demás campos estáticos.</summary>
static class IsoWindow
{
    public static readonly int[] Half =
    [
        0, -1, -1, -1, -1, -1, -1, -2, -2, -2, -2, -3, -3, -4, -4, -5,
        -5, -6, -7, -7, -8, -9, -10, -11, -13, -14, -16, -17, -19, -21, -24, -26,
        -29, -31, -35, -38, -41, -45, -49, -53, -58, -63, -68, -73, -79, -85, -91, -97,
        -104, -111, -117, -125, -132, -139, -146, -154, -161, -169, -176, -183, -190, -196, -202, -208,
        213, 218, 222, 225, 227, 228, 228, 227, 224, 221, 215, 208, 200, 189, 177, 163,
        146, 127, 106, 83, 57, 29, -2, -36, -72, -111, -153, -197, -244, -294, -347, -401,
        -459, -519, -581, -645, -711, -779, -848, -919, -991, -1064, -1137, -1210, -1283, -1356, -1428, -1498,
        -1567, -1634, -1698, -1759, -1817, -1870, -1919, -1962, -2001, -2032, -2057, -2075, -2085, -2087, -2080, -2063,
        2037, 2000, 1952, 1893, 1822, 1739, 1644, 1535, 1414, 1280, 1131, 970, 794, 605, 402, 185,
        -45, -288, -545, -814, -1095, -1388, -1692, -2006, -2330, -2663, -3004, -3351, -3705, -4063, -4425, -4788,
        -5153, -5517, -5879, -6237, -6589, -6935, -7271, -7597, -7910, -8209, -8491, -8755, -8998, -9219, -9416, -9585,
        -9727, -9838, -9916, -9959, -9966, -9935, -9863, -9750, -9592, -9389, -9139, -8840, -8492, -8092, -7640, -7134,
        6574, 5959, 5288, 4561, 3776, 2935, 2037, 1082, 70, -998, -2122, -3300, -4533, -5818, -7154, -8540,
        -9975, -11455, -12980, -14548, -16155, -17799, -19478, -21189, -22929, -24694, -26482, -28289, -30112, -31947, -33791, -35640,
        -37489, -39336, -41176, -43006, -44821, -46617, -48390, -50137, -51853, -53534, -55178, -56778, -58333, -59838, -61289, -62684,
        -64019, -65290, -66494, -67629, -68692, -69679, -70590, -71420, -72169, -72835, -73415, -73908, -74313, -74630, -74856, -74992,
        75038
    ];
}

/// <summary>
/// Huella de AAC (y de códecs con el mismo bloque de 2048, como Ogg Vorbis): MDCT larga en sus 1024 alineaciones.
/// </summary>
public static class AacTrace
{
    public const int Grid = 1024;
    const int M = 1024, LineLo = 140, LineHi = 600;
    static readonly Fft F = new(M / 2);
    static readonly float[] TwR = new float[M / 2], TwI = new float[M / 2];
    public static readonly float[] Sine = MakeSine(), Kbd = MakeKbd(), Vorbis = MakeVorbis();

    static AacTrace()
    {
        for (int n = 0; n < M / 2; n++)
        {
            TwR[n] = (float)(1 / Math.Sqrt(32) * Math.Cos(-Math.PI * (n + .125) / M));
            TwI[n] = (float)(1 / Math.Sqrt(32) * Math.Sin(-Math.PI * (n + .125) / M));
        }
    }

    [ThreadStatic] static (Vector<float>[], Vector<float>[], Vector<float>[], Vector<float>[])? _ws;

    public static int SamplesFor(int frames) => Grid + M * (frames + 1) + 16;

    /// <summary>
    /// Suma en <paramref name="curve"/> (1024) la energía logarítmica media de cada alineación.
    /// Calcula a la vez tantas alineaciones consecutivas como caben en un registro del procesador.
    /// </summary>
    public static void Accumulate(ReadOnlySpan<float> x, long start, int frames, float[] window, double[] curve)
    {
        int w = Vector<float>.Count;
        var (coef, u, re, im) = _ws ??= (new Vector<float>[M], new Vector<float>[M], new Vector<float>[M / 2], new Vector<float>[M / 2]);
        var eps = new Vector<float>(1e-6f); var k = new Vector<float>(1f / (1 << 23));
        for (int o = 0; o < Grid; o += w)
        {
            var acc = Vector<float>.Zero;
            for (int g = 0; g < frames; g++)
            {
                Mdct(x.Slice(o + g * M, 2 * M + w - 1), window, coef, u, re, im);
                var s = Vector<float>.Zero;
                for (int l = LineLo; l < LineHi; l++)
                    s += Vector.ConvertToSingle(Vector.AsVectorInt32(Vector.Abs(coef[l]) + eps)) * k;
                acc += s;
            }
            for (int i = 0; i < w; i++)
                curve[(int)((start + o + i) % Grid)] += acc[i] / (frames * (LineHi - LineLo)) - 127;
        }
    }

    /// <summary>MDCT de 1024 líneas mediante una FFT compleja de 512. El carril i del resultado corresponde a empezar en x[i].</summary>
    public static void Mdct(ReadOnlySpan<float> x, float[] win, Vector<float>[] output, Vector<float>[] u, Vector<float>[] re, Vector<float>[] im)
    {
        const int H = M / 2, H3 = 3 * M / 2;
        ref float x0 = ref MemoryMarshal.GetReference(x);
        for (int n = 0; n < H; n++)
        {
            u[n] = Vector.LoadUnsafe(ref x0, (nuint)(H3 - 1 - n)) * -win[H3 - 1 - n] - Vector.LoadUnsafe(ref x0, (nuint)(H3 + n)) * win[H3 + n];
            u[H + n] = Vector.LoadUnsafe(ref x0, (nuint)n) * win[n] - Vector.LoadUnsafe(ref x0, (nuint)(M - 1 - n)) * win[M - 1 - n];
        }
        var ord = F.Order;
        for (int n = 0; n < H; n++)
        {
            var a = u[2 * n]; var b = u[M - 1 - 2 * n]; int k = ord[n];
            re[k] = a * TwR[n] - b * TwI[n];
            im[k] = a * TwI[n] + b * TwR[n];
        }
        F.RunReordered(re, im);
        for (int k = 0; k < H; k++)
        {
            output[2 * k] = re[k] * TwR[k] - im[k] * TwI[k];
            output[M - 1 - 2 * k] = -(re[k] * TwI[k] + im[k] * TwR[k]);
        }
    }

    static float[] MakeSine()
    {
        var w = new float[2 * M];
        for (int i = 0; i < w.Length; i++) w[i] = (float)Math.Sin(Math.PI / (2 * M) * (i + .5));
        return w;
    }

    static float[] MakeVorbis()
    {
        var w = new float[2 * M];
        for (int i = 0; i < w.Length; i++) { double s = Math.Sin(Math.PI / (2 * M) * (i + .5)); w[i] = (float)Math.Sin(Math.PI / 2 * s * s); }
        return w;
    }

    static float[] MakeKbd()
    {
        static double I0(double x) { double s = 1, t = 1; for (int k = 1; k < 60; k++) { t *= x / (2 * k) * (x / (2 * k)); s += t; } return s; }
        var c = new double[M + 1]; double sum = 0;
        for (int i = 0; i <= M; i++) { double r = 2.0 * i / M - 1; sum += I0(4 * Math.PI * Math.Sqrt(Math.Max(0, 1 - r * r))); c[i] = sum; }
        var w = new float[2 * M];
        for (int i = 0; i < M; i++) w[i] = w[2 * M - 1 - i] = (float)Math.Sqrt(c[i] / sum);
        return w;
    }
}
