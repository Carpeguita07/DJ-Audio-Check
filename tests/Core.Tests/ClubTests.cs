using DJAudioCheck.Core;
using Xunit;

public class ClubTests
{
    static ClubAdvice Rate(Verdict v, string codec, int kbps, double cut = 0, int source = 0, bool vbr = false, int errors = 0)
    {
        var m = new Measurements { Info = new SourceInfo { Codec = codec, Kbps = kbps, Vbr = vbr }, DecodeErrors = errors };
        return Club.Rate(m, new Judgement(v, "", "", "", cut, []) { SourceKbps = source }).Advice;
    }

    [Theory]
    [InlineData("mp3", 320, false, ClubAdvice.Good)]
    [InlineData("mp3", 256, false, ClubAdvice.Good)]
    [InlineData("mp3", 245, true, ClubAdvice.Good)]
    [InlineData("mp3", 192, false, ClubAdvice.ReplaceSoon)]
    [InlineData("mp3", 160, false, ClubAdvice.ReplaceNow)]
    [InlineData("mp3", 128, false, ClubAdvice.ReplaceNow)]
    [InlineData("aac", 256, false, ClubAdvice.Good)]
    [InlineData("aac", 96, false, ClubAdvice.ReplaceNow)]
    [InlineData("flac", 900, false, ClubAdvice.Good)]
    public void Honest(string codec, int kbps, bool vbr, ClubAdvice expected) =>
        Assert.Equal(expected, Rate(kbps < 224 ? Verdict.LowQuality : Verdict.Real, codec, kbps, vbr: vbr));

    [Theory]
    [InlineData(16800, 0, ClubAdvice.ReplaceNow)]
    [InlineData(18900, 0, ClubAdvice.ReplaceSoon)]
    [InlineData(20100, 0, ClubAdvice.Good)]        // WAV sacado de un MP3 320: falso, pero suena bien
    [InlineData(20100, 192, ClubAdvice.ReplaceSoon)]
    [InlineData(0, 0, ClubAdvice.Listen)]
    [InlineData(16800, -1, ClubAdvice.Listen)]     // agudos demasiado débiles para fiarse del corte
    public void Fakes(double cut, int source, ClubAdvice expected) => Assert.Equal(expected, Rate(Verdict.Fake, "mp3", 320, cut, source));

    [Fact]
    public void IssuesAreCombined()
    {
        var m = new Measurements { Info = new SourceInfo { Codec = "pcm_s24le" }, DecodeErrors = 1, ClippedPercent = 1, Mono = true, PaddedTo24 = true };
        Assert.Equal(Issues.Damaged | Issues.Clipped | Issues.Mono | Issues.Inflated, Club.IssuesOf(m, new Judgement(Verdict.Real, "", "", "", 0, [])));
        Assert.Equal(Issues.None, Club.IssuesOf(new Measurements(), new Judgement(Verdict.Real, "", "", "", 0, [])));
    }

    [Fact] public void DoubtfulIsNotCondemned() => Assert.Equal(ClubAdvice.Listen, Rate(Verdict.Doubtful, "mp3", 320, 16800));
    [Fact] public void DamagedNeedsListening() => Assert.Equal(ClubAdvice.Listen, Rate(Verdict.Real, "mp3", 320, errors: 20));
}
