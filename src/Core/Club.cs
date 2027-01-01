namespace DJAudioCheck.Core;

/// <summary>Conclusión práctica: si la canción sirve para un equipo de discoteca. De peor a mejor.</summary>
public enum ClubAdvice
{
    /// <summary>Se notará en un equipo grande: menos de 170 kbps reales, o no se puede leer.</summary>
    ReplaceNow,
    /// <summary>Se puede usar en un apuro: unos 192 kbps reales.</summary>
    ReplaceSoon,
    /// <summary>No hay datos suficientes: toca escucharla.</summary>
    Listen,
    /// <summary>Calidad de sobra, aunque el archivo no sea lo que dice.</summary>
    Good
}

/// <summary>Problemas del archivo por los que se puede filtrar. Una canción puede tener varios.</summary>
[Flags]
public enum Issues
{
    None = 0,
    /// <summary>Errores de lectura, o no se puede abrir.</summary>
    Damaged = 1,
    /// <summary>Picos recortados.</summary>
    Clipped = 2,
    Mono = 4,
    /// <summary>Dice ser de 24 bits o de alta resolución y no lo es.</summary>
    Inflated = 8,
    Silent = 16,
    /// <summary>Creada por la reconstrucción de esta aplicación.</summary>
    Rebuilt = 32
}

/// <summary>Valora cómo va a sonar, no si el archivo engaña: un WAV sacado de un MP3 320 es falso, pero suena bien.</summary>
public static class Club
{
    /// <summary>Límites en kbps equivalentes a un MP3 de tasa fija.</summary>
    public const double MinSoon = 170, MinGood = 200;

    public static Issues IssuesOf(Measurements m, Judgement j) =>
        (m.DecodeErrors > 0 ? Issues.Damaged : 0) | (m.ClippedPercent > 0.05 ? Issues.Clipped : 0) | (m.Mono ? Issues.Mono : 0) | (m.Silent ? Issues.Silent : 0) | (m.Info.Rebuilt ? Issues.Rebuilt : 0)
        | (m.PaddedTo24 || j.Verdict == Verdict.Doubtful && j.SourceKbps == 1411 ? Issues.Inflated : 0);

    /// <summary>Calidad real en kbps: 1411 si es sin pérdida, 0 si no se puede asegurar.</summary>
    public static int RealKbps(Measurements m, Judgement j) => Math.Max(0, j.Verdict switch
    {
        Verdict.Real or Verdict.LowQuality => m.Info.IsLossless ? 1411 : m.Info.Kbps,
        Verdict.Fake when j.SourceKbps == 0 => j.CutoffHz > 0 ? Judge.KbpsFor(j.CutoffHz) : 0,
        _ => j.SourceKbps
    });

    public static (ClubAdvice Advice, string Reason) Rate(Measurements m, Judgement j)
    {
        if (m.Silent) return (ClubAdvice.Listen, "Está en silencio.");
        var i = m.Info;
        if (i.Rebuilt) return (ClubAdvice.Listen, "Ha recuperado el brillo, pero es una imitación. Escúchala entera antes de pincharla y compárala con la de antes.");
        double kbps = j.Verdict switch
        {
            // Lo que declara es verdad. AAC, OGG y Opus rinden más que un MP3 de la misma tasa, y un MP3 variable algo más que uno fijo.
            Verdict.Real or Verdict.LowQuality when !i.IsLossless => i.Kbps * (!i.IsMp3 ? 1.3 : i.Vbr ? 1.15 : 1),
            _ => RealKbps(m, j)
        };
        bool fake = j.Verdict == Verdict.Fake;
        if (kbps <= 0) return (ClubAdvice.Listen, "No se puede asegurar su calidad real. Escúchala en un buen equipo antes de pincharla.");
        if (kbps < MinSoon) return (ClubAdvice.ReplaceNow, "En un equipo de discoteca se notará: agudos apagados y platos sucios. Busca una versión en WAV, FLAC o MP3 320.");
        if (kbps < MinGood) return (ClubAdvice.ReplaceSoon, "Vale para un apuro, pero en un equipo grande pierde brillo. Cámbiala cuando puedas por WAV, FLAC o MP3 320.");
        if (m.DecodeErrors > 3) return (ClubAdvice.Listen, "La calidad es buena, pero el archivo tiene errores y podría dar saltos. Escúchala entera antes de pincharla.");
        return (ClubAdvice.Good, fake ? "El archivo no es lo que dice, pero el sonido conserva calidad suficiente para pinchar." : "Tiene calidad suficiente para un equipo grande.");
    }
}
