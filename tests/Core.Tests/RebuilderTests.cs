using DJAudioCheck.Core;
using Xunit;

namespace Core.Tests;

public class RebuilderTests(AudioFixture audio) : IClassFixture<AudioFixture>
{
    string Model => Path.Combine(Path.GetDirectoryName(audio.Ffmpeg)!, "modelo", "reconstruir.onnx");

    static Judgement Cut(double hz, Verdict v = Verdict.Fake) => new(v, "", "", "", hz, []);

    [Fact]
    public void StartsWhereTheDamageStarts()
    {
        var mp3 = new Measurements { Info = new SourceInfo { Codec = "mp3" } }; var aac = new Measurements { Info = new SourceInfo { Codec = "aac" } };
        Assert.Equal(new(15600, 18550), Rebuilder.Plan(mp3, Cut(18900))); // la banda del MP3 desde 16 kHz puede no ser de fiar
        Assert.Equal(new(14500, 14500), Rebuilder.Plan(mp3, Cut(16000)));
        Assert.Equal(new(16650, 16650), Rebuilder.Plan(aac, Cut(17000)));
        Assert.Equal(default, Rebuilder.Plan(mp3, Cut(0)));                  // sin corte no hay nada que reparar
        Assert.Equal(default, Rebuilder.Plan(mp3, Cut(20100, Verdict.Real)));
        Assert.Equal(default, Rebuilder.Plan(new Measurements { Info = new SourceInfo { Codec = "pcm_s24be", Rebuilt = true } }, Cut(16000)));
    }

    /// <summary>Reconstruye una canción cortada en 16 kHz: lo de abajo debe quedar igual, arriba debe haber sonido y el archivo debe ir marcado.</summary>
    [Fact]
    public void RebuildsOnlyAboveTheCut()
    {
        string dir = Directory.CreateTempSubdirectory("djac").FullName, src = Path.Combine(dir, "a.wav"), dst = Path.Combine(dir, "b.aiff");
        try
        {
            audio.Encode("original.wav", src, "-t", "3", "-af", "firequalizer=gain='if(lt(f,16000),0,-120)':delay=0.05", "-c:a", "pcm_f32le");
            using (var r = new Rebuilder(Model)) r.Run(src, new(15600, 15600), dst, null, default);
            Assert.Equal([src, dst], Directory.GetFiles(dir).Order());    // nada a medias
            var (ia, a) = Read(src); var (ib, b) = Read(dst);
            Assert.False(ia.Rebuilt); Assert.True(ib.Rebuilt); Assert.Equal(a.Length, b.Length);
            Assert.True(Band(a, b, 1000, 14500, true) < -60, "ha cambiado lo que había por debajo del corte");
            Assert.True(Band(b, b, 16500, 19500, false) > Band(a, a, 16500, 19500, false) + 20, "no ha creado agudos");
            var m = Analyzer.Measure(dst); Assert.Equal("Reconstruida con IA", Judge.Decide(m).RealQuality); Assert.Equal(ClubAdvice.Listen, Club.Rate(m, Judge.Decide(m)).Advice);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void CancellingLeavesNothingBehind()
    {
        string dir = Directory.CreateTempSubdirectory("djac").FullName, src = Path.Combine(dir, "a.wav");
        try
        {
            audio.Encode("original.wav", src, "-t", "3");
            using var c = new CancellationTokenSource(); c.Cancel(); using var r = new Rebuilder(Model);
            Assert.ThrowsAny<OperationCanceledException>(() => r.Run(src, new(15600, 15600), Path.Combine(dir, "b.aiff"), null, c.Token));
            Assert.Single(Directory.GetFiles(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    static (SourceInfo, float[]) Read(string f)
    {
        var l = new List<float>(); int ch = 1; var (i, _) = Decoder.Decode(f, x => ch = x.Channels, p => { for (int k = 0; k < p.Length; k += ch) l.Add(p[k]); }, default); return (i, [.. l]);
    }

    /// <summary>Energía en dB de una banda de <paramref name="b"/>, o de la diferencia entre las dos respecto a <paramref name="a"/>.</summary>
    static double Band(float[] a, float[] b, double lo, double hi, bool diff)
    {
        const int n = 32768; var f = new Fft(n); double E(Func<int, float> v)
        {
            var re = new float[n]; var im = new float[n]; for (int i = 0; i < n; i++) re[f.Order[i]] = v(40000 + i) * (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n));
            f.RunReordered(re, im); double s = 1e-20; for (int k = (int)(lo * n / 44100); k < hi * n / 44100; k++) s += re[k] * re[k] + im[k] * im[k]; return 10 * Math.Log10(s);
        }
        return diff ? E(i => b[i] - a[i]) - E(i => a[i]) : E(i => b[i]);
    }
}
