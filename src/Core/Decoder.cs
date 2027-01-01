using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace DJAudioCheck.Core;

/// <summary>Lo que el archivo dice de sí mismo.</summary>
public sealed class SourceInfo
{
    public string Codec = "";
    public string Container = "";
    public int SampleRate, Channels, BitsPerSample;
    /// <summary>kbps que declara el archivo (media si es variable). 0 si no se sabe.</summary>
    public int Kbps;
    public bool Vbr;
    public double Duration;
    public string? Encoder;
    /// <summary>Corte de agudos que el codificador dejó anotado en el MP3 (0 si no consta).</summary>
    public int LowpassHz;
    /// <summary>MP3 creado con LAME, que a 320 kbps siempre conserva los agudos hasta 20 kHz.</summary>
    public bool Lame;
    /// <summary>Creado por esta misma aplicación (ver <see cref="Rebuilder"/>).</summary>
    public bool Rebuilt;
    public bool HasCover;
    public bool IsLossless => Codec.StartsWith("pcm_") || Codec is "flac" or "alac" or "ape" or "wavpack" or "tta" or "tak" or "wmalossless" or "mlp" or "truehd" || Codec.StartsWith("dsd_");
    public bool IsMp3 => Codec is "mp3" or "mp2" or "mp1";
    public bool IsAac => Codec is "aac" or "aac_latm";
}

public sealed class DecodeException(string message) : Exception(message);

public delegate void PcmHandler(ReadOnlySpan<float> interleaved);

/// <summary>Descodifica cualquier formato con ffmpeg y entrega el audio por trozos, sin cargar la canción entera en memoria.</summary>
public static partial class Decoder
{
    /// <summary>Ruta de ffmpeg.exe. La aplicación la fija al arrancar.</summary>
    public static string FfmpegPath = "ffmpeg";

    [GeneratedRegex(@"Stream #\d+:\d+.*?: Audio: (?<c>[\w]+)(?<rest>.*)")] private static partial Regex AudioLine();
    [GeneratedRegex(@"Duration: (\d+):(\d+):(\d+(?:\.\d+)?)")] private static partial Regex DurationLine();
    [GeneratedRegex(@"bitrate: (\d+) kb/s")] private static partial Regex ContainerRate();
    [GeneratedRegex(@", (\d+) kb/s")] private static partial Regex StreamRate();
    [GeneratedRegex(@"\((\d+) bit\)")] private static partial Regex Bits();
    [GeneratedRegex(@"^Input #0, ([^,]+)")] private static partial Regex InputLine();

    /// <param name="onStart">Se llama una vez con la frecuencia y los canales reales, antes del primer trozo.</param>
    /// <param name="filter">Opciones de ffmpeg para convertir el audio. Con ellas sí se recorta el retardo del MP3, como al reproducirlo.</param>
    /// <returns>Datos del archivo y número de errores que dio al leerlo.</returns>
    public static (SourceInfo Info, int Errors) Decode(string path, Action<SourceInfo> onStart, PcmHandler onPcm, CancellationToken ct, string[]? filter = null)
    {
        // skip_manual: sin recortar el retardo del MP3, así la rejilla propia cae siempre en el mismo sitio.
        var psi = new ProcessStartInfo(FfmpegPath)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in (string[])["-hide_banner", "-nostdin", "-nostats", "-threads", "1", .. filter == null ? (string[])["-flags2", "+skip_manual"] : [], "-i", "file:" + path,
                     "-map", "0:a:0", .. filter ?? [], "-vn", "-sn", "-dn", "-map_metadata", "-1", "-c:a", "pcm_f32le", "-f", "wav", "-"]) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new DecodeException("No se pudo iniciar el descodificador.");
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { /* ya terminó */ }
        using var reg = ct.Register(() => { try { p.Kill(); } catch { } });

        var log = new List<string>();
        int errors = 0; bool pastInput = false; string? firstError = null;
        var errTask = Task.Run(() =>
        {
            while (p.StandardError.ReadLine() is { } line)
            {
                if (line.StartsWith("Output #0")) pastInput = true;
                if (!pastInput) { if (log.Count < 400) log.Add(line); }
                if (IsError(line)) { errors++; firstError ??= line; }
            }
        });

        byte[] buf = ArrayPool<byte>.Shared.Rent(1 << 18);
        SourceInfo? info = null;
        try
        {
            var o = p.StandardOutput.BaseStream;
            if (ReadHeader(o, buf) is { } hd)
            {
                info = Parse(log, path);              // la cabecera sale después de los datos de entrada
                info.SampleRate = hd.Rate; info.Channels = hd.Channels;
                onStart(info);
                int frame = hd.Channels * 4, have = 0, chunk = buf.Length / frame * frame;
                while (true)
                {
                    int n = o.Read(buf, have, chunk - have);
                    if (n <= 0) break;
                    have += n;
                    if (have < chunk) continue;
                    onPcm(MemoryMarshal.Cast<byte, float>(buf.AsSpan(0, have)));
                    have = 0;
                }
                have = have / frame * frame;
                if (have > 0) onPcm(MemoryMarshal.Cast<byte, float>(buf.AsSpan(0, have)));
            }
            p.WaitForExit();
            errTask.Wait(CancellationToken.None);
            ct.ThrowIfCancellationRequested();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
            if (!p.HasExited) try { p.Kill(); } catch { }
        }
        if (info == null)
            throw new DecodeException(log.Any(l => l.Contains("matches no streams")) || firstError?.Contains("matches no streams") == true
                ? "El archivo no contiene audio." : "No se puede leer: el archivo está dañado o no es de audio.");
        // Los datos de la entrada se releen: ahora el registro está completo seguro.
        var full = Parse(log, path);
        full.SampleRate = info.SampleRate; full.Channels = info.Channels;
        return (full, errors);
    }

    static bool IsError(string l) =>
        l.Contains("Error while decoding") || l.Contains("Error submitting packet") || l.Contains("Header missing") || l.Contains("invalid new backstep") ||
        l.Contains("Invalid data found") || l.Contains("overread") || l.Contains("matches no streams") || l.Contains("invalid residual") ||
        l.Contains("decode_frame() failed") || l.Contains("invalid sync code") || l.Contains("Truncat", StringComparison.OrdinalIgnoreCase);

    static (int Rate, int Channels)? ReadHeader(Stream s, byte[] b)
    {
        if (!Fill(s, b, 0, 12)) return null;
        int rate = 0, ch = 0;
        while (Fill(s, b, 0, 8))
        {
            uint id = BitConverter.ToUInt32(b, 0); int size = BitConverter.ToInt32(b, 4);
            if (id == 0x61746164) return ch > 0 ? (rate, ch) : null;   // "data"
            if (size < 0 || size > 1 << 16 || !Fill(s, b, 0, size + (size & 1))) return null;
            if (id == 0x20746d66) { ch = BitConverter.ToInt16(b, 2); rate = BitConverter.ToInt32(b, 4); } // "fmt "
        }
        return null;
    }

    static bool Fill(Stream s, byte[] b, int off, int n)
    {
        while (n > 0) { int r = s.Read(b, off, n); if (r <= 0) return false; off += r; n -= r; }
        return true;
    }

    static SourceInfo Parse(List<string> log, string path)
    {
        var i = new SourceInfo();
        int container = 0;
        foreach (var l in log.ToArray())
        {
            Match m;
            if (l.Contains(Rebuilder.Tag)) i.Rebuilt = true;
            if (l.Contains("(attached pic)")) i.HasCover = true;
            if ((m = InputLine().Match(l)).Success) i.Container = m.Groups[1].Value;
            else if ((m = DurationLine().Match(l)).Success)
            {
                i.Duration = int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                if ((m = ContainerRate().Match(l)).Success) container = int.Parse(m.Groups[1].Value);
            }
            else if (i.Codec == "" && (m = AudioLine().Match(l)).Success)
            {
                i.Codec = m.Groups["c"].Value;
                string rest = m.Groups["rest"].Value;
                if (StreamRate().Match(rest) is { Success: true } r) i.Kbps = int.Parse(r.Groups[1].Value);
                if (Bits().Match(rest) is { Success: true } q) i.BitsPerSample = int.Parse(q.Groups[1].Value);
                else if (rest.Contains(", s16")) i.BitsPerSample = 16;
                else if (rest.Contains(", s32")) i.BitsPerSample = 32;
            }
        }
        if (i.Kbps == 0) i.Kbps = container;
        if (i.IsMp3 && Mp3Header.Read(path) is { } h)
        {
            i.Vbr = h.Vbr; i.Encoder = h.Encoder; i.LowpassHz = h.LowpassHz; i.Lame = h.Lame;
            if (h.Kbps > 0) i.Kbps = h.Kbps;
        }
        return i;
    }
}

/// <summary>Lee la cabecera del MP3 directamente: tasa declarada, si es variable y con qué programa se codificó.</summary>
public static class Mp3Header
{
    public readonly record struct Result(int Kbps, bool Vbr, string? Encoder, int LowpassHz, bool Lame);

    static readonly int[] V1L3 = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0];
    static readonly int[] V2L3 = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0];
    static readonly int[] Rates = [44100, 48000, 32000, 0];

    public static Result? Read(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            long len = f.Length;
            Span<byte> t = stackalloc byte[10];
            long pos = 0;
            while (true)     // puede haber varias etiquetas ID3 seguidas
            {
                f.Position = pos;
                if (f.ReadAtLeast(t, 10, false) < 10) return null;
                if (t[0] != 'I' || t[1] != 'D' || t[2] != '3') break;
                pos += 10 + ((t[6] & 127) << 21 | (t[7] & 127) << 14 | (t[8] & 127) << 7 | (t[9] & 127)) + ((t[5] & 16) != 0 ? 10 : 0);
            }
            var b = new byte[1 << 17];
            f.Position = pos;
            int n = f.ReadAtLeast(b, b.Length, false);
            // LAME firma también en el relleno de las tramas. Lo leído queda en la caché del disco para ffmpeg.
            bool lame = b.AsSpan(0, n).IndexOf("LAME3"u8) >= 0;
            var more = lame ? [] : new byte[b.Length];
            for (int k = 0; k < 16 && !lame; k++)
            {
                int r = f.ReadAtLeast(more, more.Length, false);
                if (r <= 0) break;
                lame = more.AsSpan(0, r).IndexOf("LAME3"u8) >= 0;
            }
            for (int i = 0; i + 200 < n; i++)
            {
                if (!Frame(b, i, out int size, out int kbps, out int rate, out int side, out int spf)) continue;
                if (i + size + 4 < n && !Frame(b, i + size, out _, out _, out _, out _, out _)) continue;
                int x = i + 4 + side;
                bool xing = Tag(b, x, "Xing"), inf = Tag(b, x, "Info");
                if (!xing && !inf)
                {
                    // Sin etiqueta: se miran las tramas siguientes por si la tasa cambia.
                    long sum = 0; int c = 0; bool vbr = false; int j = i;
                    while (j + 4 < n && Frame(b, j, out int s2, out int k2, out _, out _, out _)) { sum += k2; c++; vbr |= k2 != kbps && c > 1; j += s2; }
                    return new(vbr ? (int)(sum / c) : kbps, vbr, null, 0, lame);
                }
                int fl = Be(b, x + 4), q = x + 8; int frames = 0; long bytes = 0;
                if ((fl & 1) != 0) { frames = Be(b, q); q += 4; }
                if ((fl & 2) != 0) { bytes = (uint)Be(b, q); q += 4; }
                if ((fl & 4) != 0) q += 100;
                if ((fl & 8) != 0) q += 4;
                string enc = Encoding.ASCII.GetString(b, q, 9).TrimEnd('\0', ' ');
                if (enc.Length < 4 || enc.Any(ch => ch < 32 || ch > 126)) enc = "";
                int lp = enc.StartsWith("LAME") || enc.StartsWith("Lav") ? b[q + 10] * 100 : 0;
                if (xing && frames > 0) { if (bytes == 0) bytes = len - pos; kbps = (int)Math.Round(bytes * 8.0 / (frames * (double)spf / rate) / 1000); }
                return new(kbps, xing, enc == "" ? null : enc, lp, lame);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    static bool Frame(byte[] b, int i, out int size, out int kbps, out int rate, out int side, out int spf)
    {
        size = kbps = rate = side = spf = 0;
        if (i + 4 > b.Length || b[i] != 0xFF || (b[i + 1] & 0xE0) != 0xE0) return false;
        int ver = b[i + 1] >> 3 & 3, layer = b[i + 1] >> 1 & 3;
        if (ver == 1 || layer != 1) return false;
        kbps = (ver == 3 ? V1L3 : V2L3)[b[i + 2] >> 4]; rate = Rates[b[i + 2] >> 2 & 3] >> (ver == 3 ? 0 : ver == 2 ? 1 : 2);
        if (kbps == 0 || rate == 0) return false;
        bool mono = b[i + 3] >> 6 == 3;
        side = ver == 3 ? mono ? 17 : 32 : mono ? 9 : 17;
        spf = ver == 3 ? 1152 : 576;
        size = spf / 8 * kbps * 1000 / rate + (b[i + 2] >> 1 & 1);
        return true;
    }

    static bool Tag(byte[] b, int i, string s) => i + 160 < b.Length && b[i] == s[0] && b[i + 1] == s[1] && b[i + 2] == s[2] && b[i + 3] == s[3];
    static int Be(byte[] b, int i) => b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3];
}
