using System.IO;
using System.Text.Json;

namespace DJAudioCheck;

/// <summary>Formato en el que se guardan las canciones reconstruidas.</summary>
/// <param name="MbPerMinute">Aproximado, para avisar de lo que va a ocupar.</param>
public sealed record SaveFormat(string Ext, string Name, string Short, string About, double MbPerMinute)
{
    public static readonly SaveFormat[] All =
    [
        new("mp3", "MP3 320", "Ocupa poco", "La mejor calidad de MP3. Ocupa poco, lleva portada y vale en cualquier equipo.", 2.4),
        new("wav", "WAV", "Sin pérdida", "24 bits. Vale en casi cualquier equipo, pero ocupa mucho y no guarda la portada.", 15.9),
        new("flac", "FLAC", "Sin pérdida", "24 bits, con portada. Ocupa menos que el WAV, pero algunos equipos antiguos no lo leen.", 11),
        new("aiff", "AIFF", "Sin pérdida", "24 bits, con portada. Suena y ocupa igual que el WAV.", 15.9)
    ];
    public static SaveFormat Of(string? ext) => All.FirstOrDefault(f => f.Ext == ext) ?? All[0];
}

/// <summary>Dónde y cómo se guardan las reconstruidas. Se recuerda de una vez para otra.</summary>
public sealed class RebuildSettings
{
    public string Format { get; set; } = "mp3";
    /// <summary>Carpeta elegida. Se conserva aunque se vuelva a guardar junto a cada original.</summary>
    public string? Folder { get; set; }
    public bool UseFolder { get; set; }
    /// <summary>De qué canción salió cada copia. En una carpeta común puede haber dos «01.mp3» de discos distintos.</summary>
    public Dictionary<string, string> Made { get; set; } = [];

    const int MaxMade = 20000;
    static readonly string File_ = Path.Combine(Program.DataDir, "ajustes.json");

    public static RebuildSettings Load()
    {
        try { using var f = File.OpenRead(File_); return JsonSerializer.Deserialize<RebuildSettings>(f) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        try
        {
            if (Made.Count > MaxMade) Made = Made.Where(m => File.Exists(m.Key)).TakeLast(MaxMade / 2).ToDictionary();
            string tmp = File_ + ".tmp"; using (var f = File.Create(tmp)) JsonSerializer.Serialize(f, this);
            File.Move(tmp, File_, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Program.Log(e); }
    }

    /// <summary>Reparte los nombres de las copias, sin repetir ninguno ni pisar archivos de otra canción. <c>Done</c> indica que esa copia ya existe.</summary>
    public List<Job> Plan(IEnumerable<Track> tracks)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var jobs = new List<Job>(); bool shared = UseFolder && Folder != null;
        foreach (var t in tracks)
        {
            // El nombre lleva el formato de origen: en una carpeta puede haber «tema.mp3» y «tema.ogg»
            string name = $"{Path.GetFileNameWithoutExtension(t.Path)} (reconstruida de {Path.GetExtension(t.Path).TrimStart('.').ToUpperInvariant()})";
            string dir = shared ? Folder! : Path.Combine(t.Folder, "Reconstruidas");
            for (int k = 1; ; k++)
            {
                string to = Path.Combine(dir, name + (k > 1 ? $" {k}" : "") + "." + Format); if (used.Contains(to)) continue;
                bool exists = File.Exists(to);
                if (exists && shared && !(Made.TryGetValue(to, out var source) && source.Equals(t.Path, StringComparison.OrdinalIgnoreCase))) continue;
                used.Add(to); jobs.Add(new(t, to, exists)); break;
            }
        }
        return jobs;
    }
}

public sealed record Job(Track Track, string To, bool Done);
