using System.Numerics;

namespace DJAudioCheck.Core;

/// <summary>FFT compleja (tamaño potencia de 2) sobre arrays separados real/imaginario, vectorizada.</summary>
/// <remarks>Las tablas son de solo lectura: una misma instancia se puede usar desde varios hilos.</remarks>
public sealed class Fft
{
    public readonly int N;
    readonly int[] _rev;
    readonly float[] _cos, _sin; // por etapas: la etapa de mitad h ocupa [h, 2h)

    public Fft(int n)
    {
        if (n < 4 || !BitOperations.IsPow2(n)) throw new ArgumentException("El tamaño debe ser potencia de 2", nameof(n));
        N = n;
        int bits = BitOperations.Log2((uint)n);
        _rev = new int[n];
        for (int i = 0; i < n; i++)
        {
            int r = 0;
            for (int b = 0; b < bits; b++) if ((i & (1 << b)) != 0) r |= 1 << (bits - 1 - b);
            _rev[i] = r;
        }
        _cos = new float[n];
        _sin = new float[n];
        for (int h = 1; h < n; h <<= 1)
            for (int k = 0; k < h; k++)
            {
                _cos[h + k] = (float)Math.Cos(-Math.PI * k / h);
                _sin[h + k] = (float)Math.Sin(-Math.PI * k / h);
            }
    }

    /// <summary>Posición en la que hay que escribir la muestra i antes de llamar a <see cref="RunReordered"/>.</summary>
    public ReadOnlySpan<int> Order => _rev;

    /// <summary>Transformada en el sitio, con la entrada ya escrita en orden de bits invertidos.</summary>
    public void RunReordered(Span<float> re, Span<float> im)
    {
        int n = N;
        // Las dos primeras etapas juntas (radix 4), sin multiplicaciones.
        for (int i = 0; i < n; i += 4)
        {
            float ar = re[i] + re[i + 1], ai = im[i] + im[i + 1];
            float br = re[i] - re[i + 1], bi = im[i] - im[i + 1];
            float cr = re[i + 2] + re[i + 3], ci = im[i + 2] + im[i + 3];
            float dr = re[i + 2] - re[i + 3], di = im[i + 2] - im[i + 3];
            re[i] = ar + cr; im[i] = ai + ci;
            re[i + 2] = ar - cr; im[i + 2] = ai - ci;
            re[i + 1] = br + di; im[i + 1] = bi - dr;
            re[i + 3] = br - di; im[i + 3] = bi + dr;
        }
        int w = Vector<float>.Count;
        for (int h = 4; h < n; h <<= 1)
        {
            var c = _cos.AsSpan(h, h);
            var s = _sin.AsSpan(h, h);
            for (int b = 0; b < n; b += 2 * h)
            {
                var r0 = re.Slice(b, h); var i0 = im.Slice(b, h);
                var r1 = re.Slice(b + h, h); var i1 = im.Slice(b + h, h);
                int k = 0;
                for (; k <= h - w; k += w)
                {
                    var wr = new Vector<float>(c[k..]); var wi = new Vector<float>(s[k..]);
                    var xr = new Vector<float>(r1[k..]); var xi = new Vector<float>(i1[k..]);
                    var tr = xr * wr - xi * wi; var ti = xr * wi + xi * wr;
                    var ur = new Vector<float>(r0[k..]); var ui = new Vector<float>(i0[k..]);
                    (ur + tr).CopyTo(r0[k..]); (ui + ti).CopyTo(i0[k..]);
                    (ur - tr).CopyTo(r1[k..]); (ui - ti).CopyTo(i1[k..]);
                }
                for (; k < h; k++)
                {
                    float tr = r1[k] * c[k] - i1[k] * s[k], ti = r1[k] * s[k] + i1[k] * c[k];
                    r1[k] = r0[k] - tr; i1[k] = i0[k] - ti;
                    r0[k] += tr; i0[k] += ti;
                }
            }
        }
    }

    /// <summary>Igual que la anterior, pero hace una transformada distinta en cada carril del vector.</summary>
    public void RunReordered(Vector<float>[] re, Vector<float>[] im)
    {
        int n = N;
        if (re.Length < n || im.Length < n) throw new ArgumentException("Faltan muestras");
        for (int i = 0; i < n; i += 4)
        {
            Vector<float> a = re[i], b = re[i + 1], c = re[i + 2], d = re[i + 3], e = im[i], f = im[i + 1], g = im[i + 2], h = im[i + 3];
            var ar = a + b; var ai = e + f; var br = a - b; var bi = e - f;
            var cr = c + d; var ci = g + h; var dr = c - d; var di = g - h;
            re[i] = ar + cr; im[i] = ai + ci; re[i + 2] = ar - cr; im[i + 2] = ai - ci;
            re[i + 1] = br + di; im[i + 1] = bi - dr; re[i + 3] = br - di; im[i + 3] = bi + dr;
        }
        for (int h = 4; h < n; h <<= 1)
            for (int k = 0; k < h; k++)
            {
                var c = new Vector<float>(_cos[h + k]); var s = new Vector<float>(_sin[h + k]);
                for (int b = k; b < n; b += 2 * h)
                {
                    var xr = re[b + h]; var xi = im[b + h]; var ur = re[b]; var ui = im[b];
                    var tr = xr * c - xi * s; var ti = xr * s + xi * c;
                    re[b] = ur + tr; im[b] = ui + ti; re[b + h] = ur - tr; im[b + h] = ui - ti;
                }
            }
    }
}
