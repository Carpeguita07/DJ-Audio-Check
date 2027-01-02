using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace DJAudioCheck.Core;

/// <summary>
/// La red Apollo en piezas que se ejecutan en cadena: entra, seis veces (bandas, tiempo) y sale. Las seis capas usan las mismas dos piezas con distintos pesos.
/// Va así por la tarjeta gráfica: si pasa más de 2 segundos en un solo encargo, Windows cree que se ha colgado y la reinicia (con la red entera
/// ocurría en portátiles con batería), y cada pieza abierta reserva su propia memoria. Las crea herramientas/convertir_modelo.py.
/// </summary>
sealed class Network : IDisposable
{
    const int Layers = 6;
    readonly List<(InferenceSession Session, string[] Names, OrtValue[] Weights)> _steps = [];
    readonly List<IDisposable> _all = [];

    /// <summary>Lo que ha tardado la pieza más lenta de la última vuelta, en segundos.</summary>
    public double Slowest { get; private set; }

    public Network(string folder, SessionOptions options)
    {
        try
        {
            InferenceSession Open(string name) { var s = new InferenceSession(Path.Combine(folder, name + ".onnx"), options); _all.Add(s); return s; }
            InferenceSession start = Open("entra"), bands = Open("bandas"), time = Open("tiempo"), end = Open("sale");
            _steps.Add((start, ["entrada"], []));
            for (int l = 1; l <= Layers; l++)
            {
                var file = File.ReadAllBytes(Path.Combine(folder, $"capa{l}.pesos")); int p = 0;
                foreach (var s in (InferenceSession[])[bands, time])
                {
                    // Los pesos van en el orden de las entradas p00, p01...
                    string[] names = [.. s.InputMetadata.Keys.Where(k => k != "entrada").Order(StringComparer.Ordinal)]; var w = new OrtValue[names.Length];
                    for (int i = 0; i < names.Length; i++)
                    {
                        long[] shape = [.. s.InputMetadata[names[i]].Dimensions.Select(d => (long)d)]; var v = new float[shape.Aggregate(1L, (a, b) => a * b)];
                        var half = MemoryMarshal.Cast<byte, Half>(file.AsSpan(p, v.Length * 2)); for (int k = 0; k < v.Length; k++) v[k] = (float)half[k];
                        p += v.Length * 2; _all.Add(w[i] = OrtValue.CreateTensorValueFromMemory(v, shape));
                    }
                    _steps.Add((s, ["entrada", .. names], w));
                }
                if (p != file.Length) throw new InvalidDataException("Los pesos del modelo no encajan.");
            }
            _steps.Add((end, ["entrada"], []));
        }
        catch { Dispose(); throw; }
    }

    public float[] Run(float[] samples, CancellationToken ct)
    {
        using var run = new RunOptions(); using var reg = ct.Register(() => run.Terminate = true); var h = OrtValue.CreateTensorValueFromMemory(samples, [1, samples.Length]); Slowest = 0;
        try
        {
            foreach (var (session, names, weights) in _steps)
            {
                ct.ThrowIfCancellationRequested(); var t = Stopwatch.StartNew();
                var next = session.Run(run, names, [h, .. weights], ["salida"])[0];
                h.Dispose(); h = next; Slowest = Math.Max(Slowest, t.Elapsed.TotalSeconds);
            }
            var o = h.GetTensorDataAsSpan<float>().ToArray();
            return o.All(float.IsFinite) ? o : throw new InvalidDataException("La red ha devuelto un resultado no válido.");
        }
        catch (OnnxRuntimeException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        finally { h.Dispose(); }
    }

    public void Dispose()
    {
        foreach (var d in Enumerable.Reverse(_all)) try { d.Dispose(); } catch (OnnxRuntimeException) { }
        _all.Clear(); _steps.Clear();
    }
}
