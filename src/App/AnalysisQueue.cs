using System.Collections.Concurrent;
using DJAudioCheck.Core;

namespace DJAudioCheck;

/// <summary>Analiza muchas canciones a la vez, una por hilo del procesador, sin tocar la interfaz.</summary>
sealed class AnalysisQueue(ResultCache cache)
{
    readonly BlockingCollection<Track> _queue = [];
    readonly ManualResetEventSlim _go = new(true);
    CancellationTokenSource _cts = new();
    bool _started;

    /// <summary>Lo que va terminando o empezando. La ventana lo recoge por tandas para no saturarse.</summary>
    public readonly ConcurrentQueue<(Track Track, TrackResult? Result)> Updates = [];
    public static int Workers => Math.Max(1, Environment.ProcessorCount);

    public bool Paused { get => !_go.IsSet; set { if (value) _go.Reset(); else _go.Set(); } }

    public void Add(IEnumerable<Track> tracks)
    {
        foreach (var t in tracks) _queue.Add(t);
        if (_started) return;
        _started = true;
        for (int i = 0; i < Workers; i++)
            new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Análisis " + i }.Start();
    }

    /// <summary>Vacía la cola y corta lo que se esté analizando.</summary>
    public void Cancel()
    {
        while (_queue.TryTake(out _)) { }
        var old = Interlocked.Exchange(ref _cts, new CancellationTokenSource());
        old.Cancel();
        Paused = false;
    }

    void Work()
    {
        foreach (var t in _queue.GetConsumingEnumerable())
        {
            _go.Wait();
            var ct = _cts.Token;
            try
            {
                if (cache.Get(t.Path) is { } known) { Updates.Enqueue((t, known)); continue; }
                Updates.Enqueue((t, null));
                var m = Analyzer.Measure(t.Path, ct);
                var r = TrackResult.From(m, Judge.Decide(m));
                cache.Set(t.Path, r);
                Updates.Enqueue((t, r));
            }
            catch (OperationCanceledException) { }
            catch (DecodeException e) { Updates.Enqueue((t, TrackResult.Failed(e.Message))); }
            catch (Exception e) { Program.Log(e); Updates.Enqueue((t, TrackResult.Failed("No se pudo analizar: " + e.Message))); }
        }
    }
}
