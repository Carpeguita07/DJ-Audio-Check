using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DJAudioCheck.Core;

namespace DJAudioCheck;

/// <summary>Dibuja el espectrograma y sus marcas. Sirve igual para la pantalla y para la imagen que se guarda.</summary>
static class Paint
{
    static readonly Typeface Face = new("Segoe UI"), Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    public static readonly Brush Text = B("#E8EBF2"), Dim = B("#8E97AB"), Red = B("#FF6B6B"), Yellow = B("#FFD76E"), Green = B("#2DD4A0"), Back = B("#0B0D12");
    static readonly Pen GridPen = P("#26FFFFFF", 1), CutPen = Dashed(Yellow, 2), RefPen = P("#8E97AB", 1);
    static readonly Brush Hatch = MakeHatch();
    static readonly uint[] Palette = MakePalette();
    static readonly (double Hz, string Label)[] Marks = [(16800, "128"), (17450, "160"), (18850, "192"), (19600, "256"), (20300, "320")];

    static Brush B(string c) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)); b.Freeze(); return b; }
    static Pen P(string c, double w) { var p = new Pen(B(c), w); p.Freeze(); return p; }
    static Pen Dashed(Brush b, double w) { var p = new Pen(b, w) { DashStyle = new DashStyle([5, 3], 0) }; p.Freeze(); return p; }

    static Brush MakeHatch()
    {
        var g = new GeometryDrawing(null, P("#5AFF6B6B", 1.5), new LineGeometry(new(0, 12), new(12, 0)));
        var b = new DrawingBrush(g) { TileMode = TileMode.Tile, Viewport = new(0, 0, 12, 12), ViewportUnits = BrushMappingMode.Absolute, Viewbox = new(0, 0, 12, 12), ViewboxUnits = BrushMappingMode.Absolute };
        b.Freeze(); return b;
    }

    static uint[] MakePalette()
    {
        (double T, int R, int G, int B)[] s = [(0, 6, 7, 11), (.18, 20, 14, 52), (.36, 74, 18, 110), (.54, 168, 34, 104), (.70, 236, 84, 52), (.85, 253, 178, 46), (1, 255, 255, 214)];
        var p = new uint[256];
        for (int i = 0; i < 256; i++)
        {
            double t = i / 255.0; int k = 0; while (k < s.Length - 2 && t > s[k + 1].T) k++;
            double u = (t - s[k].T) / (s[k + 1].T - s[k].T);
            uint C(int a, int b) => (uint)Math.Round(a + (b - a) * u);
            p[i] = 0xFF000000 | C(s[k].R, s[k + 1].R) << 16 | C(s[k].G, s[k + 1].G) << 8 | C(s[k].B, s[k + 1].B);
        }
        return p;
    }

    public static BitmapSource ToBitmap(Spectrogram s)
    {
        var px = new uint[s.Width * s.Height];
        for (int y = 0; y < s.Height; y++)
        {
            int f = s.Height - 1 - y;
            for (int x = 0; x < s.Width; x++) px[y * s.Width + x] = Palette[s.Data[x * s.Height + f]];
        }
        var b = BitmapSource.Create(s.Width, s.Height, 96, 96, PixelFormats.Bgr32, null, px, s.Width * 4);
        b.Freeze(); return b;
    }

    public static FormattedText T(string t, double size, Brush b, double dpi, bool bold = false, double max = 0)
    {
        var f = new FormattedText(t, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? Bold : Face, size, b, dpi);
        if (max > 0) f.MaxTextWidth = max;
        return f;
    }

    /// <param name="r">Rectángulo total, con sitio para los ejes.</param>
    public static void Spectrum(DrawingContext d, Rect r, Spectrogram s, BitmapSource bmp, TrackResult? res, double dpi, double font = 11)
    {
        double left = font * 4.6, right = font * 4.6, bottom = font * 2, top = font * 1.7;
        var a = new Rect(r.X + left, r.Y + top, Math.Max(1, r.Width - left - right), Math.Max(1, r.Height - top - bottom));
        double max = s.MaxHz; double Y(double hz) => a.Bottom - hz / max * a.Height;
        d.DrawImage(bmp, a);
        double step = max > 60000 ? 20000 : max > 30000 ? 5000 : a.Height < font * 14 ? 5000 : 2000;
        for (double hz = 0; hz <= max; hz += step)
        {
            double y = Y(hz); d.DrawLine(GridPen, new(a.X, y), new(a.Right, y));
            var t = T($"{hz / 1000:0} kHz", font, Dim, dpi); d.DrawText(t, new(a.X - t.Width - 6, Math.Min(y - t.Height / 2, a.Bottom - t.Height * .7)));
        }
        double dur = Math.Max(1, s.Duration), ts = ((double[])[5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600]).FirstOrDefault(q => dur / q <= a.Width / (font * 7), 7200);
        for (double q = 0; q <= dur; q += ts)
        {
            double x = a.X + q / dur * a.Width; var t = T(TimeSpan.FromSeconds(q).ToString(dur >= 3600 ? @"h\:mm\:ss" : @"m\:ss"), font, Dim, dpi);
            if (x + t.Width / 2 < r.Right) d.DrawText(t, new(x - t.Width / 2, a.Bottom + 3));
        }
        // Referencia: dónde corta cada tasa de MP3.
        var head = T("Corte MP3", font * .85, Dim, dpi); d.DrawText(head, new(Math.Min(a.Right + 4, r.Right - head.Width), r.Y));
        double prev = r.Y + head.Height;     // de arriba abajo, sin que se monten
        foreach (var (hz, label) in Marks.Reverse())
        {
            if (hz >= max) continue;
            double y = Y(hz); d.DrawLine(RefPen, new(a.Right, y), new(a.Right + 6, y));
            var t = T(label, font * .9, Dim, dpi); double ty = Math.Max(y - t.Height / 2, prev);
            d.DrawText(t, new(a.Right + 9, ty)); prev = ty + t.Height * .9;
        }
        if (res is not { CutoffHz: > 0 }) return;
        double cy = Y(res.CutoffHz); bool bad = res.Verdict is Verdict.Fake or Verdict.Doubtful;
        double expected = res.Lossless ? Math.Min(max, 22050) : 20300;
        if (bad && expected - res.CutoffHz > 250)
        {
            var z = new Rect(new Point(a.X, Y(expected)), new Point(a.Right, cy)); d.DrawRectangle(Hatch, null, z);
            var t = T("ZONA VACÍA: aquí deberían estar los agudos", font * 1.1, Text, dpi, true);
            if (z.Height > t.Height + 4) Tag(d, t, new(a.X + (a.Width - t.Width) / 2, z.Y + (z.Height - t.Height) / 2));
        }
        d.DrawLine(CutPen, new(a.X, cy), new(a.Right, cy));
        var c = T($"Los agudos se acaban en {res.CutoffHz / 1000:0.0} kHz", font * 1.1, Yellow, dpi, true); Tag(d, c, new(a.X + 10, cy + 5));
    }

    static void Tag(DrawingContext d, FormattedText t, Point p)
    {
        d.DrawRoundedRectangle(B("#C80B0D12"), null, new(p.X - 6, p.Y - 2, t.Width + 12, t.Height + 4), 4, 4); d.DrawText(t, p);
    }

    /// <summary>Gráfica de la huella: un pico aislado demuestra que el audio ya pasó por un MP3.</summary>
    public static void Trace(DrawingContext d, Rect r, float[] v, double dpi, double font = 11)
    {
        double left = font * 4.6, right = font * 4.6;
        var a = new Rect(r.X + left, r.Y + font * 1.8, Math.Max(1, r.Width - left - right), Math.Max(1, r.Height - font * 2.2));
        int best = Array.IndexOf(v, v.Max()); double top = Math.Max(14, v[best] * 1.12);
        d.DrawText(T("Huella de un MP3 anterior: un pico aislado significa que este audio ya fue un MP3", font, Dim, dpi), new(a.X, r.Y));
        d.DrawRectangle(Back, null, a);
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new(a.X, a.Bottom), true, true);
            for (int i = 0; i < v.Length; i++) c.LineTo(new(a.X + (i + .5) / v.Length * a.Width, a.Bottom - Math.Clamp(v[i] / top, 0, 1) * a.Height), true, false);
            c.LineTo(new(a.Right, a.Bottom), true, false);
        }
        d.DrawGeometry(B("#553B82F6"), P("#6EA8FF", 1), g);
        double x = a.X + (best + .5) / v.Length * a.Width, y = a.Bottom - Math.Clamp(v[best] / top, 0, 1) * a.Height;
        d.DrawLine(new Pen(Red, 2.5), new(x, a.Bottom), new(x, y)); d.DrawEllipse(Red, null, new(x, y), 4, 4);
        var t = T($"{v[best]:0} veces por encima del ruido", font, Red, dpi, true);
        d.DrawText(t, new(x + 10 + t.Width > a.Right ? x - 10 - t.Width : x + 10, a.Y + 2));
    }

    /// <summary>Imagen con el espectrograma y el veredicto, para guardarla como prueba.</summary>
    public static BitmapSource Report(Track track, Spectrogram s, BitmapSource bmp)
    {
        var res = track.Result!; const int W = 1600; int h = res.Mp3Curve != null ? 1060 : 900;
        var v = new DrawingVisual();
        using (var d = v.RenderOpen())
        {
            d.DrawRectangle(B("#12141B"), null, new(0, 0, W, h));
            var name = T(track.Name, 26, Text, 1, true, W - 80); name.MaxLineCount = 1; name.Trimming = TextTrimming.CharacterEllipsis; d.DrawText(name, new(40, 26));
            var vt = T(Track.Label(res.Verdict).ToUpper(), 22, VerdictBrush(res.Verdict), 1, true); d.DrawText(vt, new(40, 68));
            d.DrawText(T($"Dice ser: {res.Declared}      Es en realidad: {res.RealQuality}      Discoteca: {Track.Label(res.Club)}", 20, Text, 1), new(60 + vt.Width, 70));
            d.DrawText(T(res.Reason, 17, Dim, 1, false, W - 80), new(40, 106));
            Spectrum(d, new(20, 170, W - 40, 680), s, bmp, res, 1, 16);
            if (res.Mp3Curve != null) Trace(d, new(20, 862, W - 40, 160), res.Mp3Curve, 1, 16);
            var f = T("DJ Audio Check", 14, Dim, 1); d.DrawText(f, new(W - f.Width - 40, h - 30));
        }
        var b = new RenderTargetBitmap(W, h, 96, 96, PixelFormats.Pbgra32); b.Render(v); b.Freeze(); return b;
    }

    public static Brush ClubBrush(ClubAdvice? c) => c switch { ClubAdvice.Good => Green, ClubAdvice.ReplaceNow => Red, ClubAdvice.ReplaceSoon => B("#FF9F5A"), ClubAdvice.Listen => Yellow, _ => Dim };
    public static Brush VerdictBrush(Verdict? v) => v switch { Verdict.Real => Green, Verdict.Fake => Red, Verdict.Doubtful => Yellow, Verdict.LowQuality => B("#FF9F5A"), _ => Dim };
}

public sealed class SpectrogramView : FrameworkElement
{
    Spectrogram? _s; BitmapSource? _b; TrackResult? _r;
    public void Show(Spectrogram? s, BitmapSource? b, TrackResult? r) { (_s, _b, _r) = (s, b, r); InvalidateVisual(); }
    protected override void OnRender(DrawingContext d)
    {
        if (_s == null || _b == null || ActualHeight < 60) return;
        Paint.Spectrum(d, new(0, 0, ActualWidth, ActualHeight), _s, _b, _r, VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }
}

public sealed class TraceView : FrameworkElement
{
    float[]? _v;
    public void Show(float[]? v) { _v = v; Visibility = v == null ? Visibility.Collapsed : Visibility.Visible; InvalidateVisual(); }
    protected override void OnRender(DrawingContext d) { if (_v != null && ActualHeight > 40) Paint.Trace(d, new(0, 0, ActualWidth, ActualHeight), _v, VisualTreeHelper.GetDpi(this).PixelsPerDip); }
}

/// <summary>Color según el veredicto, para la tabla.</summary>
public sealed class VerdictBrushConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object? value, Type t, object p, CultureInfo c) => value is ClubAdvice a ? Paint.ClubBrush(a) : Paint.VerdictBrush(value as Verdict?);
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}
