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

/// <summary>Valora cómo va a sonar, no si el archivo engaña: un WAV sacado de un MP3 320 es falso, pero suena bien.</summary>
public static class Club
{
    /// <summary>Límites en kbps equivalentes a un MP3 de tasa fija.</summary>
    public const double MinSoon = 170, MinGood = 200;

    public static (ClubAdvice Advice, string Reason) Rate(Measurements m, Judgement j)
    {
        if (m.Silent) return (ClubAdvice.Listen, "Está en silencio.");
        var i = m.Info;
        double kbps = j.Verdict switch
        {
            // Lo que declara es verdad. AAC, OGG y Opus rinden más que un MP3 de la misma tasa, y un MP3 variable algo más que uno fijo.
            Verdict.Real or Verdict.LowQuality => i.IsLossless ? 1411 : i.Kbps * (!i.IsMp3 ? 1.3 : i.Vbr ? 1.15 : 1),
            Verdict.Fake => j.SourceKbps != 0 ? j.SourceKbps : j.CutoffHz > 0 ? Judge.KbpsFor(j.CutoffHz) : 0,
            _ => j.SourceKbps
        };
        bool fake = j.Verdict == Verdict.Fake;
        if (kbps <= 0) return (ClubAdvice.Listen, "No se puede asegurar su calidad real. Escúchala en un buen equipo antes de pincharla.");
        if (kbps < MinSoon) return (ClubAdvice.ReplaceNow, "En un equipo de discoteca se notará: agudos apagados y platos sucios. Busca una versión en WAV, FLAC o MP3 320.");
        if (kbps < MinGood) return (ClubAdvice.ReplaceSoon, "Vale para un apuro, pero en un equipo grande pierde brillo. Cámbiala cuando puedas por WAV, FLAC o MP3 320.");
        if (m.DecodeErrors > 3) return (ClubAdvice.Listen, "La calidad es buena, pero el archivo tiene errores y podría dar saltos. Escúchala entera antes de pincharla.");
        return (ClubAdvice.Good, fake ? "El archivo no es lo que dice, pero el sonido conserva calidad suficiente para pinchar." : "Tiene calidad suficiente para un equipo grande.");
    }
}
