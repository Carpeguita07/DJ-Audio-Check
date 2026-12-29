using Xunit;
using System.Diagnostics;
using System.Numerics;
using DJAudioCheck.Core;

namespace Core.Tests;

/// <summary>Crea una «canción» sintética con agudos hasta 22 kHz y la pasa por códecs de verdad.</summary>
public sealed class AudioFixture : IDisposable
{
    public readonly string Dir = Directory.CreateTempSubdirectory("djcheck").FullName;
    public string Ffmpeg { get; }
    public string Wav => P("original.wav");
    public string P(string n) => Path.Combine(Dir, n);

    public AudioFixture()
    {
        // La variable DJCHECK_FFMPEG manda; si no, el que descarga herramientas/preparar.ps1.
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "terceros", "ffmpeg.exe"))) d = d.Parent;
        Ffmpeg = Environment.GetEnvironmentVariable("DJCHECK_FFMPEG") ?? (d != null ? Path.Combine(d.FullName, "terceros", "ffmpeg.exe") : "ffmpeg");
        Decoder.FfmpegPath = Ffmpeg;
        WriteWav(Wav, 40);
    }

    public string Encode(string from, string to, params string[] args)
    {
        var psi = new ProcessStartInfo(Ffmpeg) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in (string[])["-v", "error", "-nostdin", "-y", "-i", P(from), .. args, P(to)]) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!; string err = p.StandardError.ReadToEnd(); p.WaitForExit();
        Assert.True(p.ExitCode == 0, err);
        return P(to);
    }

    public Judgement Judge(string file, out Measurements m) { m = Analyzer.Measure(file); return DJAudioCheck.Core.Judge.Decide(m); }

    static void WriteWav(string path, int seconds)
    {
        const int sr = 44100; int n = sr * seconds; var rnd = new Random(7);
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + n * 4); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2);
        w.Write(sr); w.Write(sr * 4); w.Write((short)4); w.Write((short)16); w.Write("data"u8); w.Write(n * 4);
        double lp = 0, hat = 0, hr = 0;
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / sr, beat = t * 2 % 1, half = t * 4 % 1;
            double kick = Math.Sin(2 * Math.PI * (50 * beat + 30 * (1 - Math.Exp(-beat * 20)) / 20)) * Math.Exp(-beat * 6) * .5;
            double white = rnd.NextDouble() * 2 - 1; lp += (white - lp) * .15; hat = white - lp; hr = rnd.NextDouble() * 2 - 1;
            double chord = 0; foreach (double f in (double[])[220, 277.2, 329.6, 440]) chord += Math.Sin(2 * Math.PI * f * (1 + (int)(t / 4) % 3 * .125) * t) * .05;
            double l = kick + chord + lp * .12 + hat * .10 * Math.Exp(-half * 9) + hat * .01, r = kick + chord + lp * .12 + hat * .08 * Math.Exp(-half * 9) + hr * .01;
            w.Write((short)Math.Clamp(l * 26000, -32767, 32767)); w.Write((short)Math.Clamp(r * 26000, -32767, 32767));
        }
    }

    public void Dispose() { try { Directory.Delete(Dir, true); } catch { } }
}

public class EngineTests(AudioFixture a) : IClassFixture<AudioFixture>
{
    static readonly string[] Lame = ["-c:a", "libmp3lame"];
    static string[] Mp3(string k) => [.. Lame, "-b:a", k];

    [Fact] public void Original_es_real() => Assert.Equal(Verdict.Real, a.Judge(a.Wav, out _).Verdict);

    [Theory, InlineData("flac", "flac"), InlineData("m4a", "alac"), InlineData("aiff", "pcm_s16be")]
    public void Sin_perdida_es_real(string ext, string codec) =>
        Assert.Equal(Verdict.Real, a.Judge(a.Encode("original.wav", $"sp_{codec}.{ext}", "-c:a", codec), out _).Verdict);

    [Fact]
    public void Mp3_320_es_real()
    {
        var j = a.Judge(a.Encode("original.wav", "r320.mp3", Mp3("320k")), out var m);
        Assert.Equal(Verdict.Real, j.Verdict); Assert.Equal(320, m.Info.Kbps); Assert.True(m.Info.Lame);
    }

    [Theory, InlineData("256k"), InlineData("320k")]
    public void Aac_bueno_es_real(string k) => Assert.Equal(Verdict.Real, a.Judge(a.Encode("original.wav", $"a{k}.m4a", "-c:a", "aac", "-b:a", k), out _).Verdict);

    [Fact] public void V0_es_real() => Assert.Equal(Verdict.Real, a.Judge(a.Encode("original.wav", "v0.mp3", [.. Lame, "-q:a", "0"]), out _).Verdict);

    [Fact] public void Mp3_128_honesto_es_baja_calidad() => Assert.Equal(Verdict.LowQuality, a.Judge(a.Encode("original.wav", "h128.mp3", Mp3("128k")), out _).Verdict);

    [Theory, InlineData("128k", "~128 kbps"), InlineData("160k", "~160 kbps"), InlineData("192k", "~192 kbps"), InlineData("256k", "~256 kbps")]
    public void Mp3_inflado_a_320_es_falso(string k, string quality)
    {
        a.Encode("original.wav", $"o{k}.mp3", Mp3(k));
        var j = a.Judge(a.Encode($"o{k}.mp3", $"f{k}.mp3", Mp3("320k")), out _);
        Assert.Equal(Verdict.Fake, j.Verdict); Assert.Equal(quality, j.RealQuality);
    }

    [Theory, InlineData("128k", "flac", "flac"), InlineData("192k", "wav", "pcm_s16le"), InlineData("320k", "wav", "pcm_s16le"), InlineData("320k", "aiff", "pcm_s16be"), InlineData("320k", "flac", "flac"), InlineData("192k", "m4a", "alac")]
    public void Mp3_convertido_a_sin_perdida_es_falso(string k, string ext, string codec)
    {
        a.Encode("original.wav", $"p{k}{ext}.mp3", Mp3(k));
        Assert.Equal(Verdict.Fake, a.Judge(a.Encode($"p{k}{ext}.mp3", $"q{k}.{ext}", "-c:a", codec), out _).Verdict);
    }

    [Fact]
    public void Mp3_128_convertido_a_aac_256_es_falso()
    {
        a.Encode("original.wav", "z.mp3", Mp3("128k"));
        Assert.Equal(Verdict.Fake, a.Judge(a.Encode("z.mp3", "z.m4a", "-c:a", "aac", "-b:a", "256k"), out _).Verdict);
    }

    [Fact]
    public void Mdct_rapida_igual_que_la_definicion()
    {
        var rnd = new Random(1); var x = new float[2100]; for (int i = 0; i < x.Length; i++) x[i] = rnd.NextSingle() - .5f;
        var o = new Vector<float>[1024];
        AacTrace.Mdct(x, AacTrace.Sine, o, new Vector<float>[1024], new Vector<float>[512], new Vector<float>[512]);
        for (int k = 0; k < 1024; k += 101)
        {
            double s = 0; for (int n = 0; n < 2048; n++) s += x[n + 1] * (double)AacTrace.Sine[n] * Math.Cos(Math.PI / 1024 * (n + .5 + 512) * (k + .5));
            Assert.Equal(s / 32, o[k][1], 5);
        }
    }

    [Fact]
    public void Filtro_mp3_reconstruye()
    {   // |H(w)|² + |H(pi/32 - w)|² constante: detecta cualquier errata en la tabla.
        var h = Mp3Trace.Prototype(); double min = double.MaxValue, max = 0;
        double P(double w) { Complex s = 0; for (int n = 0; n < 512; n++) s += h[n] * Complex.Exp(new Complex(0, -w * n)); return s.Magnitude * s.Magnitude; }
        for (int i = 0; i <= 20; i++) { double w = Math.PI / 64 * i / 20, p = P(w) + P(Math.PI / 32 - w); min = Math.Min(min, p); max = Math.Max(max, p); }
        Assert.InRange(max / min, 1, 1.001);
    }

    [Fact]
    public void Archivo_roto_da_error_claro()
    {
        File.WriteAllText(a.P("roto.mp3"), "esto no es audio");
        Assert.Throws<DecodeException>(() => Analyzer.Measure(a.P("roto.mp3")));
    }

    [Fact]
    public void Nombres_raros()
    {
        string n = a.P("Ñandú & 100% 'año' [mix] #1 – 音楽.wav"); File.Copy(a.Wav, n, true);
        Assert.Equal(Verdict.Real, a.Judge(n, out _).Verdict);
    }
}
