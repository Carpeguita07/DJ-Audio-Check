using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;

namespace DJAudioCheck;

/// <summary>Recuerda los resultados: si se vuelve a añadir un archivo que no ha cambiado, sale al instante.</summary>
sealed class ResultCache
{
    /// <summary>Subir este número cuando cambie el motor, para que no se usen veredictos antiguos.</summary>
    const int EngineVersion = 1;
    const int MaxEntries = 50000;
    static readonly string File_ = Path.Combine(Program.DataDir, "resultados.json");
    sealed record Stored(int Engine, Dictionary<string, TrackResult> Items);

    readonly ConcurrentDictionary<string, TrackResult> _items = new(StringComparer.OrdinalIgnoreCase);
    volatile bool _dirty;

    public void Load()
    {
        try
        {
            using var f = File.OpenRead(File_);
            if (JsonSerializer.Deserialize<Stored>(f) is { Engine: EngineVersion } s) foreach (var (k, v) in s.Items) _items[k] = v;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
    }

    public void Save()
    {
        if (!_dirty) return;
        _dirty = false;
        try
        {
            string tmp = File_ + ".tmp";
            using (var f = File.Create(tmp)) JsonSerializer.Serialize(f, new Stored(EngineVersion, _items.Take(MaxEntries).ToDictionary()));
            File.Move(tmp, File_, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static string? Key(string path)
    {
        try { var i = new FileInfo(path); return $"{path}|{i.Length}|{i.LastWriteTimeUtc.Ticks}"; } catch { return null; }
    }

    public TrackResult? Get(string path) => Key(path) is { } k && _items.TryGetValue(k, out var r) ? r : null;
    public void Set(string path, TrackResult r) { if (Key(path) is { } k) { _items[k] = r; _dirty = true; } }
}
