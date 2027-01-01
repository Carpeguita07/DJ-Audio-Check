namespace DJAudioCheck.Core;

public enum Verdict
{
    /// <summary>La calidad real corresponde a la que declara, y es buena.</summary>
    Real,
    /// <summary>Hay indicios, pero no bastan para asegurarlo.</summary>
    Doubtful,
    /// <summary>La calidad real es menor que la que declara.</summary>
    Fake,
    /// <summary>No engaña, pero su calidad declarada ya es baja.</summary>
    LowQuality,
    /// <summary>No se pudo analizar.</summary>
    Error
}

/// <param name="RealQuality">Calidad real estimada, en texto corto.</param>
/// <param name="Reason">Explicación principal.</param>
/// <param name="CutoffHz">Frecuencia en la que se cortan los agudos, o 0 si no hay un corte artificial.</param>
/// <param name="Notes">Otros avisos útiles.</param>
public sealed record Judgement(Verdict Verdict, string Confidence, string RealQuality, string Reason, double CutoffHz, IReadOnlyList<string> Notes)
{
    /// <summary>Calidad de origen cuando no se deduce del corte, en kbps de MP3. 0 = se deduce del corte; -1 = ni siquiera el corte es fiable.</summary>
    public int SourceKbps { get; init; }
}

/// <summary>Convierte las mediciones en un veredicto. Todos los umbrales salen del banco de pruebas (ver docs/ALGORITMO.md).</summary>
public static class Judge
{
    /// <summary>Huella MP3 segura por sí sola, y huella que solo cuenta si el corte de agudos la confirma.</summary>
    public const double TraceSure = 10, TraceHint = 7;
    /// <summary>
    /// Profundidad de huella que, dentro de un MP3, solo deja un MP3 anterior de 192 kbps o menos.
    /// Medido: 320 → 0,02-0,20 · 256 → 0,04-0,32 · 192 → 0,14-0,66 · 128 → 0,31-1,3.
    /// </summary>
    public const double DepthLow = 0.36;
    const double WeakTreble = -105;   // por debajo no hay agudos suficientes para fiarse del corte

    static string K(double hz) => (hz / 1000).ToString("0.0", System.Globalization.CultureInfo.GetCultureInfo("es-ES")) + " kHz";

    /// <summary>Tasa de MP3 que suele cortar a esa frecuencia.</summary>
    public static int KbpsFor(double hz) => hz switch
    {
        < 11600 => 64, < 15300 => 96, < 17150 => 128, < 18150 => 160, < 19200 => 192, < 19850 => 256, _ => 320
    };

    public static Judgement Decide(Measurements m)
    {
        var notes = new List<string>();
        var i = m.Info;
        if (m.DecodeErrors > 0) notes.Add($"El archivo tiene {m.DecodeErrors} {(m.DecodeErrors == 1 ? "error" : "errores")} de lectura: puede estar dañado o incompleto.");
        if (m.ClippedPercent > 0.05) notes.Add($"Saturación: el {m.ClippedPercent:0.00} % del audio está recortado.");
        if (m.Mono) notes.Add("Suena en mono.");
        if (m.PaddedTo24) notes.Add($"Dice ser de {i.BitsPerSample} bits, pero solo contiene 16.");
        if (m.Silent) return new(Verdict.Doubtful, "baja", "Sin sonido", "El archivo está en silencio, no hay nada que analizar.", 0, notes);

        if (i.Rebuilt) return new(Verdict.Doubtful, "alta", "Reconstruida con IA",
            "Los agudos que faltaban los ha creado la inteligencia artificial de esta aplicación. Se parecen mucho a los del disco, pero no son los del disco.", 0, notes) { SourceKbps = -1 };

        // Corte: el de los momentos con más agudos manda; el espectro medio sirve de respaldo.
        var e = m.High.Drop >= m.Mean.Drop - 12 ? m.High : m.Mean;
        // En MP3 variable, LAME deja a cero lo que pasa de 16 kHz si es débil: ahí hace falta más nivel para fiarse.
        bool strong = e.Before >= (i.IsMp3 && i.Vbr ? -90 : WeakTreble);
        return i.IsLossless ? Lossless(m, e, strong, notes) : Lossy(m, e, strong, notes);
    }

    static Judgement Lossless(Measurements m, Edge e, bool strong, List<string> notes)
    {
        string kind = m.Info.Codec.StartsWith("pcm") ? "WAV/AIFF" : m.Info.Codec.ToUpperInvariant();
        bool cliff = e.Hz < 19850 && (e.Drop >= 25 && e.Width <= 290 || e.Drop >= 35 && e.Width <= 450);
        bool topCut = e.Hz is >= 19850 and < 20700 && (e.After < -118 && e.Drop >= 18 || e.Drop >= 26 && e.Width <= 290);
        if (m.Mp3.Score >= TraceSure || m.Mp3.Score >= TraceHint && (cliff || topCut))
        {
            int k = cliff || e.Drop >= 15 && e.After < -118 ? KbpsFor(e.Hz) : 0;
            return new(Verdict.Fake, "alta", k > 0 && strong ? $"MP3 ~{k} kbps" : "MP3",
                $"Es un MP3 convertido a {kind}: conserva la huella matemática de la compresión MP3" + (k > 0 ? $" y los agudos se cortan en {K(e.Hz)}." : "."), k > 0 ? e.Hz : 0, notes)
                { SourceKbps = strong ? 0 : -1 };     // con agudos tan débiles, el corte no dice de qué calidad venía
        }
        if (m.Info.SampleRate > 50000 && m.Ultra.Drop >= 15 && !cliff)
            return new(Verdict.Doubtful, "alta", "CD (44,1/48 kHz)",
                $"Alta resolución inflada: dice {m.Info.SampleRate / 1000.0:0.#} kHz, pero no hay nada por encima de {K(m.Ultra.Hz)}. Suena como un CD, así que sirve para pinchar.", m.Ultra.Hz, notes) { SourceKbps = 1411 };
        if (cliff && strong && e.Hz >= 15300)
            return new(Verdict.Fake, m.Aac.Score >= TraceSure || e.Drop >= 35 ? "alta" : "media", $"~{KbpsFor(e.Hz)} kbps",
                $"Viene de un archivo comprimido: los agudos se cortan en seco en {K(e.Hz)} y un {kind} auténtico llega a unos 20-22 kHz.", e.Hz, notes);
        if (cliff || (e.Hz < 19850 && e.Drop >= 15 && e.After < -118 && e.Before > -118))
            return new(Verdict.Doubtful, "media", $"Posible ~{KbpsFor(e.Hz)} kbps",
                $"Hay un corte brusco en {K(e.Hz)}, pero la canción tiene pocos agudos y no es concluyente.", e.Hz, notes);
        if (topCut)
            return new(Verdict.Doubtful, "media", "Posible 256-320 kbps",
                $"No queda nada por encima de {K(e.Hz)}, como en un audio de YouTube (Opus) o un MP3/AAC de calidad alta convertido a {kind}.", e.Hz, notes) { SourceKbps = 256 };
        if (m.Mp3.Score >= TraceHint)
            return new(Verdict.Doubtful, "baja", "Posible MP3 320", "Hay una huella débil de compresión MP3 anterior.", 0, notes);
        AacNote(m, notes);
        return new(Verdict.Real, m.Aac.Score >= TraceSure ? "media" : "alta", "Sin pérdida",
            "Sin cortes artificiales ni huella de MP3: es audio sin pérdida auténtico.", 0, notes);
    }

    static Judgement Lossy(Measurements m, Edge e, bool strong, List<string> notes)
    {
        var i = m.Info; int d = i.Kbps;
        string name = i.IsMp3 ? "MP3" : i.IsAac ? "AAC" : i.Codec.ToUpperInvariant();
        string own = $"{name} {d} kbps" + (i.Vbr ? " (variable)" : "");
        bool cliff = e.Drop >= 20 && e.After < -112;
        int est = cliff ? KbpsFor(e.Hz) : 320;
        double cut = cliff ? e.Hz : 0;

        if (!i.IsMp3 && m.Mp3.Score >= TraceSure)
            return new(Verdict.Fake, "alta", cliff ? $"MP3 ~{est} kbps" : "MP3",
                $"Es un MP3 convertido a {name}: conserva la huella matemática de la compresión MP3" + (cliff ? $" y los agudos se cortan en {K(e.Hz)}." : "."), cut, notes);

        // Corte mínimo que tiene un archivo auténtico de esa tasa, y el que ya no deja dudas.
        var (expect, sure) = i.IsMp3
            ? i.Vbr ? d >= 220 ? (19200, 18400) : d >= 170 ? (18000, 17150) : d >= 140 ? (16900, 15600) : (0, 0)
                    : d >= 300 ? (19850, 19200) : d >= 224 ? (19100, 18400) : d >= 190 ? (18300, 17200) : d >= 160 ? (17100, 16300) : (0, 0)
            : i.Codec is "opus" ? d >= 90 ? (19000, 17800) : (0, 0)
            : d >= 240 ? (18600, 17900) : d >= 180 ? (17000, 15900) : (0, 0);

        if (cliff && e.Hz < expect)
        {
            string why = $"Dice {d} kbps, pero los agudos se cortan en seco en {K(e.Hz)}, lo típico de unos {est} kbps.";
            bool other = m.Mp3.Score >= TraceSure;
            // LAME a 320 fijo siempre conserva hasta 20 kHz: si faltan, ya venían cortados del archivo de origen.
            bool tag = i.Lame && e.Hz < 19850 && (i.LowpassHz >= 19900 || i.LowpassHz == 0 && !i.Vbr && d >= 300);
            // Otros codificadores (Fraunhofer, Microsoft) recortan agudos débiles por su cuenta, incluso a 320.
            bool loud = i.IsMp3 && !i.Lame ? Math.Min(e.Before, m.Mean.Before) >= -82 : strong;
            if (other) why += " Además, conserva la huella de otra compresión MP3 anterior.";
            else if (tag) why += " El programa que creó el MP3 conserva hasta unos 20 kHz: los agudos ya venían cortados del archivo de origen.";
            if (other || strong && tag || loud && e.Hz < sure)
                return new(Verdict.Fake, other || tag || e.Drop >= 35 ? "alta" : "media", $"~{est} kbps", why, cut, notes);
            if (i.IsMp3 && !i.Lame && e.Hz >= 19200)
                return new(Verdict.Real, "media", own, $"Los agudos llegan a {K(e.Hz)}, normal en {own} con un codificador distinto de LAME.", cut, notes);
            why = $"Los agudos acaban en {K(e.Hz)}, lo típico de unos {est} kbps, pero " + (strong ? "algunos codificadores también hacen eso con archivos auténticos." : "la canción tiene tan pocos agudos que no es concluyente.");
            return new(Verdict.Doubtful, "media", $"Posible ~{est} kbps", why, cut, notes);
        }
        // MP3 a 48 kHz: el codificador deja pasar hasta 20,5 kHz; un corte en 20,0-20,3 es el tope de Opus (YouTube).
        if (i.IsMp3 && i.SampleRate == 48000 && d >= 300 && cliff && e.Hz < 20300)
            return new(Verdict.Doubtful, "media", "Posible YouTube (Opus)",
                $"Los agudos acaban en {K(e.Hz)} en un MP3 a 48 kHz: es el tope de Opus, el formato de YouTube. Un 320 auténtico llegaría a 20,5 kHz.", cut, notes);
        if (m.Mp3.Score >= TraceSure && m.Mp3.Depth >= DepthLow && d >= 224)
            return new(Verdict.Fake, "alta", "MP3 de 192 kbps o menos", $"Dice {d} kbps, pero es una recompresión: conserva una huella muy marcada de un MP3 anterior de unos 192 kbps o menos.", cut, notes) { SourceKbps = 192 };
        if (m.Mp3.Score >= TraceSure && d >= 224)
            return new(Verdict.Doubtful, "media", "Recomprimido", $"Ya había sido MP3 antes y se ha vuelto a comprimir. Los agudos llegan a {K(e.Hz)}, así que el original era de calidad alta.", cut, notes);

        if (i.IsMp3 && d >= 224 && m.Aac.Score >= 12 && !strong)
            return new(Verdict.Doubtful, "media", "Posible AAC/YouTube", "Hay huella de una compresión AAC anterior, y la canción tiene muy pocos agudos para confirmarlo por el corte.", cut, notes);

        AacNote(m, notes);
        bool low = i.Vbr ? d < 170 : i.IsMp3 ? d < 224 : d < 160;
        if (low) return new(Verdict.LowQuality, "alta", own, $"No engaña: declara {d} kbps y es lo que contiene, pero es poca calidad para un equipo grande.", cut, notes);
        return new(Verdict.Real, m.Aac.Score >= TraceSure ? "media" : "alta", own,
            cliff ? $"Los agudos llegan a {K(e.Hz)}, lo que corresponde a {own}." : $"Sin cortes artificiales: corresponde a {own}.", cut, notes);
    }

    static void AacNote(Measurements m, List<string> notes)
    {
        if (m.Aac.Score >= TraceSure)
            notes.Add("Hay una huella parecida a la de AAC u OGG. No es una prueba: también la dejan algunos efectos de estudio.");
    }
}
