using System.ComponentModel;
using System.IO;
using DJAudioCheck.Core;

namespace DJAudioCheck;

public enum TrackState { Pending, Running, Done }

/// <summary>Resultado de una canción en la forma en que se enseña y se guarda.</summary>
public sealed record TrackResult(Verdict Verdict, string Confidence, string Declared, string RealQuality, string Reason, double CutoffHz,
    double Duration, int SampleRate, bool Lossless, string[] Notes, float[]? Mp3Curve,
    ClubAdvice Club, string ClubReason, string Format, int Kbps, int RealKbps, Issues Issues, RebuildRange Rebuild)
{
    public static TrackResult From(Measurements m, Judgement j)
    {
        var i = m.Info;
        string kind = i.Codec switch { var c when c.StartsWith("pcm") => i.Container.StartsWith("aiff") ? "AIFF" : "WAV", "mp3" => "MP3", "aac" => "AAC", "vorbis" => "OGG", _ => i.Codec.ToUpperInvariant() };
        string bits = i.BitsPerSample > 0 && i.IsLossless ? $" {i.BitsPerSample} bits" : "";
        string declared = i.IsLossless ? $"{kind}{bits} {i.SampleRate / 1000.0:0.#} kHz" : $"{kind} {i.Kbps} kbps{(i.Vbr ? " VBR" : "")}";
        var (club, why) = Core.Club.Rate(m, j);
        return new(j.Verdict, j.Confidence, declared, j.RealQuality, j.Reason, j.CutoffHz, m.Duration, i.SampleRate, i.IsLossless, [.. j.Notes], m.Mp3Curve, club, why,
            kind, i.IsLossless ? 1411 : i.Kbps, Core.Club.RealKbps(m, j), Core.Club.IssuesOf(m, j), Rebuilder.Plan(m, j));
    }

    public static TrackResult Failed(string message) => new(Verdict.Error, "", "", "", message, 0, 0, 0, false, [], null, ClubAdvice.ReplaceNow, "El archivo no se puede leer: descárgalo de nuevo.", "", 0, 0, Issues.Damaged, default);
}

public sealed class Track(string path) : INotifyPropertyChanged
{
    string _path = path; TrackState _state; TrackResult? _r;
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Path { get => _path; set { _path = value; PropertyChanged?.Invoke(this, new(null)); } }
    public string Name => System.IO.Path.GetFileName(_path);
    public string Folder => System.IO.Path.GetDirectoryName(_path) ?? "";
    public TrackState State { get => _state; set { _state = value; PropertyChanged?.Invoke(this, new(null)); } }
    public TrackResult? Result { get => _r; set { _r = value; _state = TrackState.Done; PropertyChanged?.Invoke(this, new(null)); } }

    public Verdict? Verdict => _r?.Verdict;
    public string VerdictText => _r == null ? _state == TrackState.Running ? "Analizando…" : "En cola" : Label(_r.Verdict);
    public ClubAdvice? Club => _r?.Club;
    public string ClubText => _r == null ? "" : Label(_r.Club);
    /// <summary>Primero lo más urgente; lo que falta por analizar, al final.</summary>
    public int ClubOrder => _r == null ? 9 : (int)_r.Club;
    /// <summary>1411 = sin pérdida; 0 = no se sabe.</summary>
    public int Kbps => _r?.Kbps ?? 0;
    public int RealKbps => _r?.RealKbps ?? 0;
    public string Declared => _r?.Declared ?? "";
    public string RealQuality => _r?.RealQuality ?? "";
    public string Reason => _r?.Reason ?? "";
    public string Confidence => _r?.Confidence ?? "";
    public double CutoffHz => _r?.CutoffHz ?? 0;
    public string CutoffText => _r is { CutoffHz: > 0 } ? $"{_r.CutoffHz / 1000:0.0} kHz" : _r is { Verdict: not Core.Verdict.Error } ? "Sin corte" : "";
    public string DurationText => _r is { Duration: > 0 } ? TimeSpan.FromSeconds(_r.Duration).ToString(_r.Duration >= 3600 ? @"h\:mm\:ss" : @"m\:ss") : "";
    public double Duration => _r?.Duration ?? 0;
    /// <summary>Orden por gravedad: primero lo que hay que mirar.</summary>
    public int Severity => _r == null ? 9 : _r.Verdict switch { Core.Verdict.Fake => 0, Core.Verdict.Doubtful => 1, Core.Verdict.LowQuality => 2, Core.Verdict.Error => 3, _ => 4 };

    public static string Label(ClubAdvice c) => c switch
    {
        ClubAdvice.ReplaceNow => "Sustituir ya", ClubAdvice.ReplaceSoon => "Mejor sustituir", ClubAdvice.Listen => "Escuchar antes", _ => "Apta"
    };

    public static string Label(Verdict v) => v switch
    {
        Core.Verdict.Real => "Auténtica", Core.Verdict.Fake => "Falsa", Core.Verdict.Doubtful => "Dudosa", Core.Verdict.LowQuality => "Baja calidad", _ => "Error"
    };
}
