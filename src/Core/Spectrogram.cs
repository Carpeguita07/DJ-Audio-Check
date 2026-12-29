namespace DJAudioCheck.Core;

/// <summary>Espectrograma listo para dibujar: un nivel en dB por columna de tiempo y fila de frecuencia.</summary>
public sealed class Spectrogram
{
    public const float MinDb = -120, MaxDb = 0;
    public required int Width, Height, SampleRate;
    public required double Duration;
    /// <summary>[columna * Height + fila]; la fila 0 es 0 Hz. 0 = -120 dB o menos, 255 = 0 dB.</summary>
    public required byte[] Data;
    public double MaxHz => SampleRate / 2.0;

    public static Spectrogram Build(string path, double duration, int width = 1400, CancellationToken ct = default)
    {
        const int Rows = 1024;
        SpectrumBlock? b = null; float[] l = [], r = []; int fill = 0, ch = 2, n = 4096, hop = 4096; long pos = 0; double perCol = 1;
        double[] sum = []; int[] cnt = []; int rate = 0;
        Decoder.Decode(path, i =>
        {
            ch = i.Channels; rate = i.SampleRate; n = SpectrumAccumulator.SizeFor(rate); b = new SpectrumBlock(n); l = new float[n]; r = new float[n];
            perCol = Math.Max(1, duration * rate / width);
            hop = Math.Clamp((int)(perCol / 2), n / 8, n);       // al menos dos medidas por columna si la canción es larga
            sum = new double[width * Rows]; cnt = new int[width];
        }, pcm =>
        {
            ct.ThrowIfCancellationRequested();
            for (int i = 0; i + ch <= pcm.Length; i += ch)
            {
                l[fill] = pcm[i]; r[fill] = ch > 1 ? pcm[i + 1] : pcm[i];
                if (++fill < n) continue;
                var p = b!.Power(l, r);
                int c = Math.Clamp((int)((pos + n / 2) / perCol), 0, width - 1), per = p.Length / Rows, o = c * Rows;
                for (int k = 0; k < Rows; k++) { double s = 0; for (int q = 0; q < per; q++) s += p[k * per + q]; sum[o + k] += s / per; }
                cnt[c]++; pos += hop; fill = n - hop;
                if (fill > 0) { Array.Copy(l, hop, l, 0, fill); Array.Copy(r, hop, r, 0, fill); }
            }
        }, ct);
        if (b == null) throw new DecodeException("El archivo no contiene audio.");
        var data = new byte[width * Rows]; int last = -1;
        for (int c = 0; c < width; c++)
        {
            if (cnt[c] == 0) { if (last >= 0) Array.Copy(data, last * Rows, data, c * Rows, Rows); continue; }
            for (int k = 0; k < Rows; k++)
                data[c * Rows + k] = (byte)Math.Clamp((10 * Math.Log10(sum[c * Rows + k] / cnt[c] + 1e-20) - MinDb) * 255 / (MaxDb - MinDb), 0, 255);
            if (last < 0) for (int z = 0; z < c; z++) Array.Copy(data, c * Rows, data, z * Rows, Rows);
            last = c;
        }
        return new Spectrogram { Width = width, Height = Rows, SampleRate = rate, Duration = duration, Data = data };
    }
}

/// <summary>Espectro de potencia (suma de los dos canales) de un bloque.</summary>
sealed class SpectrumBlock
{
    readonly Fft _f; readonly float[] _w, _re, _im, _p; readonly int _n;
    public SpectrumBlock(int n)
    {
        _n = n; _f = new Fft(n); _w = new float[n]; _re = new float[n]; _im = new float[n]; _p = new float[n / 2];
        for (int i = 0; i < n; i++) _w[i] = (float)((0.5 - 0.5 * Math.Cos(2 * Math.PI * (i + .5) / n)) * 4 / n);
    }
    public float[] Power(float[] l, float[] r)
    {
        var o = _f.Order;
        for (int i = 0; i < _n; i++) { int k = o[i]; _re[k] = l[i] * _w[i]; _im[k] = r[i] * _w[i]; }
        _f.RunReordered(_re, _im);
        for (int k = 1; k < _n / 2; k++) _p[k] = (_re[k] * _re[k] + _im[k] * _im[k] + _re[_n - k] * _re[_n - k] + _im[_n - k] * _im[_n - k]) * .25f;
        return _p;
    }
}
