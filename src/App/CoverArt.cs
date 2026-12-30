using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace DJAudioCheck;

/// <summary>
/// Dibujo animado de la portada: a la izquierda un 320 auténtico, con agudos hasta arriba; a la derecha uno falso, cortado en 16 kHz.
/// Es decorativo, no mide nada. Solo gasta mientras se ve: se para al añadir canciones, al minimizar o si Windows tiene las animaciones quitadas.
/// </summary>
public sealed class CoverArt : FrameworkElement
{
    const double Cut = 0.66, Top = 34;
    static readonly Typeface Face = new(new FontFamily("Bahnschrift, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    static readonly Brush Real = Frozen("#2DD4A0"), Fake = Frozen("#FF6B6B"), Ghost = Frozen("#48FF6B6B"), Back = Frozen("#12141B");
    static readonly Pen Dash = MakeDash();
    readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
    readonly DrawingVisual _bars = new(), _fixed = new();
    LinearGradientBrush? _heat; int _n; double _column, _gap, _left;
    double _t = 1.3;

    public CoverArt()
    {
        ClipToBounds = true; IsHitTestVisible = false; AddVisualChild(_bars); AddVisualChild(_fixed);
        _timer.Tick += (_, _) => { if (Window.GetWindow(this)?.WindowState == WindowState.Minimized) return; _t += 0.05; DrawBars(); };
        IsVisibleChanged += (_, _) => { if (IsVisible && SystemParameters.ClientAreaAnimation) _timer.Start(); else _timer.Stop(); };
    }

    internal bool Running => _timer.IsEnabled;

    static Brush Frozen(string c) { var b = (Brush)new BrushConverter().ConvertFromString(c)!; b.Freeze(); return b; }
    static Pen MakeDash() { var p = new Pen(Fake, 2) { DashStyle = new DashStyle([5, 4], 0) }; p.Freeze(); return p; }

    /// <summary>Altura de una columna, de 0 a 1: ondas lentas más un golpe de bombo a 124 pulsaciones por minuto.</summary>
    double Level(int i)
    {
        double beat = Math.Exp(-3.2 * (_t * 124 / 60 % 1));
        double wave = 0.5 + 0.22 * Math.Sin(i * 0.31 + _t * 1.1) + 0.16 * Math.Sin(i * 0.83 - _t * 1.7) + 0.12 * Math.Sin(i * 2.1 + _t * 2.6);
        return Math.Clamp(0.55 + 0.46 * wave + 0.07 * beat, 0, 1);
    }

    // Dos capas: las columnas, que se redibujan en cada paso, y encima lo fijo (ranuras, línea y rótulos), que solo cambia con el tamaño.
    protected override int VisualChildrenCount => 2;
    protected override Visual GetVisualChild(int i) => i == 0 ? _bars : _fixed;

    protected override void OnRenderSizeChanged(SizeChangedInfo e) { base.OnRenderSizeChanged(e); Arrange(); DrawBars(); }

    void Arrange()
    {
        double w = ActualWidth, h = ActualHeight, full = h - Top;
        using var d = _fixed.RenderOpen();
        _n = 0; if (w < 60 || full < 60) return;
        _column = Math.Max(13, w / 120); _gap = Math.Round(_column * 0.3); _n = (int)((w + _gap) / _column); _left = (w - _n * _column + _gap) / 2;
        double split = _left + _n / 2 * _column - _gap / 2, line = h - full * Cut;
        // Los colores del espectrograma, fijos en altura.
        _heat = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new(0, h), EndPoint = new(0, Top) };
        foreach (var (c, o) in new[] { ("#FFB65C", 0.0), ("#F4685C", 0.28), ("#B5367A", 0.55), ("#7A309A", 0.8), ("#5B4BC4", 1.0) }) _heat.GradientStops.Add(new((Color)ColorConverter.ConvertFromString(c), o));
        _heat.Freeze();
        // Ranuras horizontales: hacen que las columnas parezcan luces de un medidor.
        var slots = new StreamGeometry(); using (var g = slots.Open()) for (double y = h - 9; y > Top - 9; y -= 9) Rect(g, 0, y, w, 3);
        slots.Freeze(); d.DrawGeometry(Back, null, slots);
        d.DrawLine(Dash, new(split + _gap, line), new(w, line));
        Label(d, "320 auténtico: agudos hasta arriba", Real, _left, 0, split - _left - 16);
        Label(d, "320 falso: cortado en 16 kHz", Fake, split + _gap, 0, w - split - _gap);
    }

    void DrawBars()
    {
        using var d = _bars.RenderOpen(); if (_n == 0) return;
        double h = ActualHeight, full = h - Top; StreamGeometry solid = new(), lost = new();
        using (var s = solid.Open()) using (var l = lost.Open())
            for (int i = 0; i < _n; i++)
            {
                double x = _left + i * _column, v = Level(i), shown = i < _n / 2 ? v : Math.Min(v, Cut);
                Rect(s, x, h - full * shown, _column - _gap, full * shown);
                if (v > shown) Rect(l, x, h - full * v, _column - _gap, full * (v - shown));
            }
        solid.Freeze(); lost.Freeze(); d.DrawGeometry(_heat, null, solid); d.DrawGeometry(Ghost, null, lost);
    }

    static void Rect(StreamGeometryContext g, double x, double y, double w, double h)
    {
        g.BeginFigure(new(x, y), true, true); g.LineTo(new(x + w, y), false, false); g.LineTo(new(x + w, y + h), false, false); g.LineTo(new(x, y + h), false, false);
    }

    void Label(DrawingContext d, string text, Brush brush, double x, double y, double max)
    {
        var f = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, 16, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip) { MaxTextWidth = Math.Max(40, max), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        d.DrawText(f, new(x, y));
    }
}
