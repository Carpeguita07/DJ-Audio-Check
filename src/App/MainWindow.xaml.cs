using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DJAudioCheck.Core;
using Microsoft.Win32;

namespace DJAudioCheck;

/// <summary>Lista que admite añadir miles de elementos con un solo aviso a la interfaz.</summary>
sealed class BulkList : ObservableCollection<Track>
{
    public void AddRange(IEnumerable<Track> items) { foreach (var i in items) Items.Add(i); Reset(); }
    public void RemoveWhere(Func<Track, bool> f) { for (int i = Items.Count - 1; i >= 0; i--) if (f(Items[i])) Items.RemoveAt(i); Reset(); }
    void Reset() { OnPropertyChanged(new("Count")); OnCollectionChanged(new(NotifyCollectionChangedAction.Reset)); }
}

public partial class MainWindow : Window
{
    static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    { ".mp3", ".wav", ".wave", ".flac", ".aif", ".aiff", ".aifc", ".m4a", ".mp4", ".aac", ".alac", ".ogg", ".oga", ".opus", ".wma", ".ape", ".wv", ".mp2", ".tta", ".tak", ".dsf", ".dff", ".caf", ".mka", ".webm", ".ac3" };

    readonly BulkList _tracks = [];
    readonly HashSet<string> _paths = new(StringComparer.OrdinalIgnoreCase);
    readonly ResultCache _cache = new();
    readonly AnalysisQueue _queue;
    readonly Updater _updater = new();
    readonly ICollectionView _view;
    readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
    readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromHours(3) };
    readonly LinkedList<(string Path, Spectrogram S, BitmapSource B)> _pictures = [];
    readonly string[] _args;
    readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly bool _ready;
    CancellationTokenSource? _pictureCts;
    ContextMenu? _menu;
    Verdict? _filter; ClubAdvice? _club; bool _filtering;
    int _pending, _done, _batch; readonly Stopwatch _clock = new(); int _refresh;

    public MainWindow(string[] args)
    {
        InitializeComponent();
        _args = args;
        _queue = new(_cache);
        _view = CollectionViewSource.GetDefaultView(_tracks);
        List.ItemsSource = _view;
        _searchTimer.Tick += (_, _) => ApplyFilter();
        FillFilters(); _ready = true;
        Core.Decoder.FfmpegPath = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        VersionText.Text = "Versión " + _updater.CurrentVersion;
        _timer.Tick += (_, _) => Drain();
        _updateTimer.Tick += (_, _) => CheckUpdates();
        DragEnter += (_, e) => ShowDrop(e); DragOver += (_, e) => ShowDrop(e);
        DragLeave += (_, _) => DropOverlay.Visibility = Visibility.Collapsed;
        Drop += (_, e) => { DropOverlay.Visibility = Visibility.Collapsed; if (e.Data.GetData(DataFormats.FileDrop) is string[] f) AddPaths(f); };
        SourceInitialized += (_, _) => DarkTitleBar();
        Loaded += async (_, _) =>
        {
            await Task.Run(_cache.Load);
            if (_args is ["--probar", _, ..]) { SelfTest.Run(this, _args); return; }
            if (_args.Length > 0) AddPaths(_args);
            CheckUpdates(); _updateTimer.Start();
        };
        // Si falta altura, manda el espectrograma: es la prueba
        Charts.SizeChanged += (_, _) => (TraceChart.Height, TraceChart.Margin) = Charts.ActualHeight < 200 ? (0, new Thickness()) : (92, new Thickness(0, 6, 0, 0));
        Closing += (_, e) =>
        {
            if (Rebuilding && MessageBox.Show(this, "Todavía se están reconstruyendo canciones. ¿Cerrar y dejar las que faltan?", Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes) { e.Cancel = true; return; }
            StopRebuild(); _queue.Cancel(); _cache.Save(); _updater.ApplyOnExit();
        };
        Cover.SizeChanged += (_, e) => CoverTitle.FontSize = Math.Clamp(e.NewSize.Width / 24, 40, 76);
        ShowCover(true); SetStatus();
    }

    /// <summary>Sin canciones se ve la portada; con canciones, la lista y los filtros.</summary>
    void ShowCover(bool on)
    {
        Cover.Visibility = on ? Visibility.Visible : Visibility.Collapsed; HeadAdd.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        foreach (var p in new UIElement[] { FilterPanel, ListPanel, Splitter, DetailPanel }) p.Visibility = on ? Visibility.Hidden : Visibility.Visible;
    }

    // ---------- Añadir ----------

    static void ShowDrop(DragEventArgs e, Border overlay)
    {
        bool ok = e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true;
        overlay.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
    }
    void ShowDrop(DragEventArgs e) => ShowDrop(e, DropOverlay);

    void AddFiles_Click(object s, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Multiselect = true, Title = "Elige las canciones", Filter = "Audio|" + string.Join(';', Extensions.Select(x => "*" + x)) + "|Todos los archivos|*.*" };
        if (d.ShowDialog(this) == true) AddPaths(d.FileNames);
    }

    void AddFolder_Click(object s, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog { Multiselect = true, Title = "Elige las carpetas" };
        if (d.ShowDialog(this) == true) AddPaths(d.FolderNames);
    }

    /// <summary>Añade archivos y carpetas (con sus subcarpetas). Buscar y comparar se hace fuera del hilo de la ventana.</summary>
    public async void AddPaths(string[] paths)
    {
        StatusText.Text = "Buscando canciones…";
        var found = await Task.Run(() =>
        {
            var o = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            var l = new List<string>();
            foreach (var p in paths)
                if (Directory.Exists(p)) l.AddRange(Directory.EnumerateFiles(p, "*", o).Where(f => Extensions.Contains(Path.GetExtension(f)) && !Path.GetFileName(f).StartsWith("._")));
                else if (File.Exists(p) && (paths.Length == 1 || Extensions.Contains(Path.GetExtension(p)))) l.Add(p);
            return l;
        });
        var add = found.Where(_paths.Add).Select(f => new Track(f)).ToList();
        if (add.Count == 0) { SetStatus(); if (found.Count == 0) StatusText.Text = "No se han encontrado canciones ahí."; return; }
        if (_pending == 0) { _batch = _done = 0; _clock.Restart(); }
        _pending += add.Count; _batch += add.Count;
        _tracks.AddRange(add);
        ShowCover(false);
        _queue.Add(add); _timer.Start(); Counters();
    }

    // ---------- Resultados ----------

    void Drain()
    {
        bool any = false; var until = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 40;   // 25 ms por tanda como mucho
        while (Stopwatch.GetTimestamp() < until && _queue.Updates.TryDequeue(out var u))
        {
            if (!_paths.Contains(u.Track.Path) || u.Track.State == TrackState.Done) continue;
            if (u.Result == null) { u.Track.State = TrackState.Running; continue; }
            u.Track.Result = u.Result; _pending--; _done++; any = true;
            if (u.Track == List.SelectedItem) ShowTrack(u.Track);
        }
        if (any || _pending == 0) Counters();
        // Reordenar o filtrar miles de filas cuesta: como mucho una vez por segundo.
        if (any && (_filtering || _view.SortDescriptions.Count > 0) && ++_refresh >= 8 || _pending == 0 && _queue.Updates.IsEmpty) { _refresh = 0; if (_filtering || _view.SortDescriptions.Count > 0) RefreshView(); }
        if (_pending == 0 && _queue.Updates.IsEmpty) { _timer.Stop(); _clock.Stop(); _ = Task.Run(_cache.Save); }
        SetStatus();
    }

    void RefreshView() { var sel = List.SelectedItem; _view.Refresh(); if (sel != null && List.SelectedItem == null && List.Items.Contains(sel)) List.SelectedItem = sel; ShowMatches(); }

    void Counters()
    {
        int[] n = new int[5]; foreach (var t in _tracks) if (t.Verdict is { } v) n[(int)v]++;
        NAll.Text = _tracks.Count.ToString("N0"); NReal.Text = n[(int)Verdict.Real].ToString("N0"); NFake.Text = n[(int)Verdict.Fake].ToString("N0");
        NDoubt.Text = n[(int)Verdict.Doubtful].ToString("N0"); NLow.Text = n[(int)Verdict.LowQuality].ToString("N0"); NError.Text = n[(int)Verdict.Error].ToString("N0");
        UpdateFormats(); ShowMatches();
        int[] c = new int[4]; foreach (var t in _tracks) if (t.Club is { } a) c[(int)a]++;
        CAll.Text = NAll.Text; CNow.Text = c[0].ToString("N0"); CSoon.Text = c[1].ToString("N0"); CListen.Text = c[2].ToString("N0"); CGood.Text = c[3].ToString("N0");
        Conclusion.Visibility = c.Sum() > 0 ? Visibility.Visible : Visibility.Collapsed;
        Conclusion.Text = Conclude(c); Conclusion.Foreground = Paint.ClubBrush(c[0] > 0 ? ClubAdvice.ReplaceNow : c[1] > 0 ? ClubAdvice.ReplaceSoon : c[2] > 0 ? ClubAdvice.Listen : ClubAdvice.Good);
        RefreshRebuild();
        TileError.Visibility = n[(int)Verdict.Error] > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    static string Conclude(int[] c)
    {
        int bad = c[0] + c[1], all = c.Sum(); string listen = c[2] > 0 ? $" Escucha antes {c[2]:N0} que no {(c[2] == 1 ? "está clara" : "están claras")}." : "";
        if (bad == 0) return (c[2] == 0 ? "Conclusión: no hace falta sustituir ninguna." : "Conclusión: ninguna es claramente mala.") + listen;
        string detail = c[0] > 0 && c[1] > 0 ? $": {c[0]:N0} ya y {c[1]:N0} cuando puedas" : c[0] > 0 ? " ya" : " cuando puedas";
        return $"Conclusión: para discoteca conviene sustituir {bad:N0} de {all:N0}{detail}.{listen}";
    }

    void SetStatus()
    {
        bool run = _pending > 0;
        RunButtons.Visibility = Progress.Visibility = run ? Visibility.Visible : Visibility.Hidden;
        Progress.Maximum = Math.Max(1, _batch); Progress.Value = _done;
        if (run)
        {
            double per = _done > 0 ? _clock.Elapsed.TotalSeconds / _done : 0;
            var left = TimeSpan.FromSeconds(per * _pending);
            string eta = _queue.Paused ? " · En pausa" : _done < 8 ? "" : left.TotalSeconds < 60 ? " · Menos de un minuto" : $" · Quedan unos {Math.Ceiling(left.TotalMinutes):0} min";
            StatusText.Text = $"Analizando {_done:N0} de {_batch:N0}{eta}";
        }
        else if (_tracks.Count == 0) StatusText.Text = "Tus archivos no se modifican ni salen de tu ordenador.";
        else StatusText.Text = _done > 0 ? $"{_done:N0} {(_done == 1 ? "canción analizada" : "canciones analizadas")} en {(_clock.Elapsed.TotalSeconds < 90 ? $"{_clock.Elapsed.TotalSeconds:0.0} s" : $"{_clock.Elapsed.TotalMinutes:0.0} min")}" : "";
    }

    void Pause_Click(object s, RoutedEventArgs e)
    {
        _queue.Paused = !_queue.Paused; PauseButton.Content = _queue.Paused ? "Seguir" : "Pausar";
        if (_queue.Paused) _clock.Stop(); else _clock.Start();
        SetStatus();
    }

    void Stop_Click(object s, RoutedEventArgs e)
    {
        _queue.Cancel(); PauseButton.Content = "Pausar";
        Drain();
        // Lo que no se llegó a analizar sale de la lista; se puede volver a añadir.
        RemoveTracks(t => t.State != TrackState.Done);
        _pending = 0; _clock.Stop(); SetStatus();
    }

    void RemoveTracks(Func<Track, bool> f)
    {
        foreach (var t in _tracks.Where(f)) { _paths.Remove(t.Path); if (t.State != TrackState.Done) _pending--; }
        _tracks.RemoveWhere(f);
        ShowCover(_tracks.Count == 0);
        if (List.SelectedItem == null) ShowTrack(null);
        Counters(); SetStatus();
    }

    // ---------- Filtros y detalle ----------

    void Filter_Checked(object s, RoutedEventArgs e)
    {
        if (_view == null) return;
        _filter = s == TileFake ? Verdict.Fake : s == TileDoubt ? Verdict.Doubtful : s == TileReal ? Verdict.Real : s == TileLow ? Verdict.LowQuality : s == TileError ? Verdict.Error : null;
        ApplyFilter();
    }

    void Club_Checked(object s, RoutedEventArgs e)
    {
        if (_view == null) return;
        _club = s == ClubNow ? ClubAdvice.ReplaceNow : s == ClubSoon ? ClubAdvice.ReplaceSoon : s == ClubListen ? ClubAdvice.Listen : s == ClubGood ? ClubAdvice.Good : null;
        ApplyFilter();
    }

    /// <summary>Una opción de los desplegables. Sin condición = no filtra.</summary>
    internal sealed record Choice(string Text, Func<TrackResult, bool>? Test = null) { public override string ToString() => Text; }

    void FillFilters()
    {
        Choice Has(string text, Issues i) => new(text, r => r.Issues.HasFlag(i));
        Choice Rate(string text, Func<TrackResult, int> of, int min, int max) => new(text, r => of(r) >= min && of(r) <= max);
        FIssue.ItemsSource = (Choice[])[new("Problemas: todos"), Has("Dañadas o con errores", Issues.Damaged), Has("Con saturación", Issues.Clipped), Has("En mono", Issues.Mono),
            Has("24 bits o alta resolución falsos", Issues.Inflated), Has("En silencio", Issues.Silent), Has("Reconstruidas con IA", Issues.Rebuilt), new("Sin ningún problema", r => r.Issues == Issues.None)];
        static int D(TrackResult r) => r.Kbps; static int R(TrackResult r) => r.RealKbps;
        FKbps.ItemsSource = (Choice[])[new("Dice ser: todos"), Rate("Sin pérdida", D, 1411, 1411), Rate("320 kbps", D, 310, 1410), Rate("De 224 a 319 kbps", D, 224, 309),
            Rate("De 161 a 223 kbps", D, 161, 223), Rate("De 129 a 160 kbps", D, 129, 160), Rate("128 kbps o menos", D, 1, 128)];
        FReal.ItemsSource = (Choice[])[new("Calidad real: todas"), Rate("Sin pérdida", R, 1411, 1411), Rate("Unos 320 kbps", R, 310, 1410), Rate("De 224 a 319 kbps", R, 224, 309),
            Rate("De 161 a 223 kbps", R, 161, 223), Rate("De 129 a 160 kbps", R, 129, 160), Rate("128 kbps o menos", R, 1, 128), new("No se puede asegurar", r => r.RealKbps == 0)];
        FFormat.ItemsSource = (Choice[])[new("Formato: todos")];
        foreach (var c in Combos) c.SelectedIndex = 0;
    }

    ComboBox[] Combos => [FIssue, FFormat, FKbps, FReal];

    /// <summary>Ofrece solo los formatos que hay en la lista.</summary>
    void UpdateFormats()
    {
        var now = _tracks.Select(t => t.Result?.Format).Where(f => !string.IsNullOrEmpty(f)).Distinct().Order().ToList();
        if (now.SequenceEqual(FFormat.Items.Cast<Choice>().Skip(1).Select(c => c.Text))) return;
        string? old = (FFormat.SelectedItem as Choice)?.Text;
        var items = now.Select(f => new Choice(f!, r => r.Format == f)).Prepend(new("Formato: todos")).ToArray();
        FFormat.ItemsSource = items; FFormat.SelectedItem = items.FirstOrDefault(c => c.Text == old) ?? items[0];
    }

    void Filter_Changed(object s, SelectionChangedEventArgs e) { if (((ComboBox)s).SelectedItem != null) ApplyFilter(); }

    void Search_Changed(object s, TextChangedEventArgs e)
    {
        FTextHint.Visibility = FText.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        _searchTimer.Stop(); _searchTimer.Start();      // con miles de canciones, no filtrar en cada letra
    }

    void ClearFilters_Click(object s, RoutedEventArgs e)
    {
        TileAll.IsChecked = ClubAll.IsChecked = true; FText.Text = "";
        foreach (var c in Combos) c.SelectedIndex = 0;
        ApplyFilter();
    }

    /// <summary>Todos los filtros se combinan: solo se ven las canciones que los cumplen todos.</summary>
    void ApplyFilter()
    {
        if (_view == null || !_ready) return;
        _searchTimer.Stop();
        var tests = Combos.Select(c => (c.SelectedItem as Choice)?.Test).OfType<Func<TrackResult, bool>>().ToArray();
        foreach (var c in Combos) c.Tag = c.SelectedIndex > 0 ? "activo" : null;
        string[] words = FText.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries); var cmp = System.Globalization.CultureInfo.CurrentCulture.CompareInfo;
        const System.Globalization.CompareOptions Loose = System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace;
        bool needResult = _filter != null || _club != null || tests.Length > 0;
        _filtering = needResult || words.Length > 0;
        _view.Filter = !_filtering ? null : o => o is Track t && (!needResult || t.Result is { } r && (_filter == null || r.Verdict == _filter) && (_club == null || r.Club == _club) && tests.All(f => f(r)))
            && words.All(p => cmp.IndexOf(t.Path, p, Loose) >= 0);
        ClearFilters.IsEnabled = _filtering;
        ShowMatches();
    }

    void ShowMatches()
    {
        NoMatches.Visibility = _filtering && _tracks.Count > 0 && List.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearFilters.Content = _filtering ? $"Quitar filtros ({List.Items.Count:N0})" : "Quitar filtros";
        ClearFilters.ToolTip = _filtering ? $"Se ven {List.Items.Count:N0} de {_tracks.Count:N0}" : null;
    }

    void List_SelectionChanged(object s, SelectionChangedEventArgs e) => ShowTrack(List.SelectedItem as Track);

    public async void ShowTrack(Track? t)
    {
        _pictureCts?.Cancel();
        bool ok = t?.Result != null;
        Detail.Visibility = ok ? Visibility.Visible : Visibility.Hidden; DetailHint.Visibility = ok ? Visibility.Hidden : Visibility.Visible;
        DetailHint.Text = t == null ? "Selecciona una canción para ver su espectrograma" : "Esta canción todavía se está analizando…";
        Spectrum.Show(null, null, null); TraceChart.Show(null);
        if (!ok) return;
        var r = t!.Result!;
        DVerdict.Text = t.VerdictText; DVerdict.Foreground = Paint.VerdictBrush(r.Verdict); DName.Text = t.Name;
        DDeclared.Text = r.Declared == "" ? "—" : r.Declared; DReal.Text = r.RealQuality == "" ? "—" : r.RealQuality; DConfidence.Text = r.Confidence == "" ? "—" : char.ToUpper(r.Confidence[0]) + r.Confidence[1..];
        DClub.Text = "Discoteca: " + t.ClubText.ToLower(); DClub.Foreground = Paint.ClubBrush(r.Club); DClubReason.Text = r.ClubReason; ShowFix(t);
        DReason.Text = r.Reason; DNotes.Text = string.Join("\n\n", r.Notes);
        SpectrumBusy.Visibility = Visibility.Visible; SpectrumBusy.Text = "Dibujando el espectrograma…";
        if (r.Verdict == Verdict.Error) { SpectrumBusy.Text = "No hay espectrograma de este archivo"; return; }
        TraceChart.Show(r.Mp3Curve);
        var cts = _pictureCts = new CancellationTokenSource();
        try
        {
            var pic = await PictureAsync(t, cts.Token);
            if (cts.IsCancellationRequested) return;
            SpectrumBusy.Visibility = Visibility.Collapsed; Spectrum.Show(pic.S, pic.B, r);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!cts.IsCancellationRequested) SpectrumBusy.Text = File.Exists(t.Path) ? "No se pudo dibujar: " + e.Message : "El archivo ya no está en su sitio."; }
    }

    async Task<(Spectrogram S, BitmapSource B)> PictureAsync(Track t, CancellationToken ct)
    {
        foreach (var p in _pictures) if (p.Path == t.Path) return (p.S, p.B);
        await Task.Delay(60, ct);       // al pasar deprisa por la lista con las flechas no se dibuja cada una
        string path = t.Path; double dur = t.Result!.Duration;
        var (s, b) = await Task.Run(() => { var q = Spectrogram.Build(path, dur, ct: ct); return (q, Paint.ToBitmap(q)); }, ct);
        _pictures.AddFirst((path, s, b)); while (_pictures.Count > 24) _pictures.RemoveLast();
        return (s, b);
    }

    void List_KeyDown(object s, KeyEventArgs e)
    {
        if (e.Key != Key.Delete) return;
        var sel = List.SelectedItems.Cast<Track>().ToHashSet(); if (sel.Count > 0) RemoveTracks(sel.Contains);
        e.Handled = true;
    }

    void List_DoubleClick(object s, MouseButtonEventArgs e) { if (e.OriginalSource is FrameworkElement { DataContext: Track }) Reveal_Click(s, e); }

    void Reveal_Click(object s, RoutedEventArgs e)
    {
        if (List.SelectedItem is Track t && File.Exists(t.Path)) Process.Start("explorer.exe", $"/select,\"{t.Path}\"");
    }

    async void SaveImage_Click(object s, RoutedEventArgs e)
    {
        if (List.SelectedItem is not Track { Result: { Verdict: not Verdict.Error } } t) return;
        var d = new SaveFileDialog { FileName = Path.GetFileNameWithoutExtension(t.Path) + " - espectrograma.png", Filter = "Imagen PNG|*.png" };
        if (d.ShowDialog(this) != true) return;
        try { await SaveReport(t, d.FileName); StatusText.Text = "Imagen guardada."; }
        catch (Exception x) { MessageBox.Show(this, "No se pudo guardar la imagen: " + x.Message, Title); }
    }

    public async Task SaveReport(Track t, string file)
    {
        var (sp, b) = await PictureAsync(t, default); var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(Paint.Report(t, sp, b)));
        using var f = File.Create(file); enc.Save(f);
    }

    // ---------- Más opciones ----------

    void More_Click(object s, RoutedEventArgs e)
    {
        var m = _menu = new ContextMenu { PlacementTarget = (UIElement)s, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        int fakes = _tracks.Count(t => t.Verdict == Verdict.Fake); bool done = _tracks.Any(t => t.Result != null);
        void Item(string text, Action a, bool on = true) { var i = new MenuItem { Header = text, IsEnabled = on }; i.Click += (_, _) => a(); m.Items.Add(i); }
        Item($"Mover las falsas a una carpeta ({fakes})…", MoveFakes, fakes > 0 && _pending == 0);
        Item("Guardar informe para Excel…", ExportCsv, done);
        m.Items.Add(new Border { Height = 1, Margin = new(8, 4, 8, 4), Background = (Brush)FindResource("Line"), IsHitTestVisible = false });
        Item("Vaciar la lista", () => { _rebuildCts?.Cancel(); _queue.Cancel(); PauseButton.Content = "Pausar"; RemoveTracks(_ => true); _pending = 0; SetStatus(); }, _tracks.Count > 0);
        m.Items.Add(new Border { Height = 1, Margin = new(8, 4, 8, 4), Background = (Brush)FindResource("Line"), IsHitTestVisible = false });
        Item("Instrucciones y código en GitHub", () => Process.Start(new ProcessStartInfo(Updater.Repository) { UseShellExecute = true }));
        m.IsOpen = true;
    }

    void MoveFakes()
    {
        var fakes = _tracks.Where(t => t.Verdict == Verdict.Fake).ToList();
        var d = new OpenFolderDialog { Title = "Carpeta a la que mover las canciones falsas" };
        if (d.ShowDialog(this) != true) return;
        if (MessageBox.Show(this, $"Se van a mover {fakes.Count} {(fakes.Count == 1 ? "archivo" : "archivos")} a:\n{d.FolderName}\n\nSi están en rekordbox u otro programa, tendrás que volver a indicarle dónde están.", Title, MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        var (ok, errors) = MoveTo(fakes, d.FolderName);
        StatusText.Text = $"{ok} {(ok == 1 ? "movida" : "movidas")}.";
        if (errors.Count > 0) MessageBox.Show(this, "No se pudieron mover:\n\n" + string.Join("\n", errors.Take(12)), Title);
    }

    /// <summary>Mueve los archivos sin sobrescribir nunca: si ya hay uno con ese nombre, añade (2), (3)...</summary>
    internal (int Ok, List<string> Errors) MoveTo(IEnumerable<Track> tracks, string folder)
    {
        int ok = 0; var errors = new List<string>();
        foreach (var t in tracks)
            try
            {
                string to = Path.Combine(folder, t.Name);
                if (string.Equals(to, t.Path, StringComparison.OrdinalIgnoreCase)) continue;
                for (int i = 2; File.Exists(to); i++) to = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(t.Name)} ({i}){Path.GetExtension(t.Name)}");
                File.Move(t.Path, to); _paths.Remove(t.Path); _paths.Add(to); t.Path = to; _cache.Set(to, t.Result!); ok++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { errors.Add($"{t.Name}: {e.Message}"); }
        _cache.Save();
        return (ok, errors);
    }

    void ExportCsv()
    {
        var d = new SaveFileDialog { FileName = $"Informe DJ Audio Check {DateTime.Now:yyyy-MM-dd}.csv", Filter = "Excel (CSV)|*.csv" };
        if (d.ShowDialog(this) != true) return;
        try { File.WriteAllText(d.FileName, Report(), new UTF8Encoding(true)); StatusText.Text = "Informe guardado."; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { MessageBox.Show(this, "No se pudo guardar. ¿Lo tienes abierto en Excel?\n\n" + e.Message, Title); }
    }

    internal string Report()
    {
        static string Q(string v) => "\"" + (v.Length > 0 && "=+-@".Contains(v[0]) ? "'" + v : v).Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder("Discoteca;Consejo;Resultado;Canción;Dice ser;Es en realidad;Agudos hasta;Seguridad;Explicación;Avisos;Carpeta\r\n");
        foreach (var t in _tracks.Where(t => t.Result != null).OrderBy(t => t.ClubOrder).ThenBy(t => t.Severity).ThenBy(t => t.Name))
            sb.AppendJoin(';', ((string[])[t.ClubText, t.Result!.ClubReason, t.VerdictText, t.Name, t.Declared, t.RealQuality, t.CutoffText, t.Confidence, t.Reason, string.Join(" ", t.Result!.Notes), t.Folder]).Select(Q)).Append("\r\n");
        return sb.ToString();
    }

    // ---------- Actualizaciones ----------

    async void CheckUpdates()
    {
        if (await _updater.CheckAsync(t => Dispatcher.BeginInvoke(() => VersionText.Text = t)))
        {
            UpdateButton.Content = $"Versión {_updater.ReadyVersion} lista: reiniciar"; UpdateButton.Visibility = Visibility.Visible;
            UpdateButton.ToolTip = "También se instala sola al cerrar el programa";
        }
        VersionText.Text = "Versión " + _updater.CurrentVersion;
    }

    void Update_Click(object s, RoutedEventArgs e)
    {
        if ((_pending > 0 || Rebuilding) && MessageBox.Show(this, $"Todavía se están {(Rebuilding ? "reconstruyendo" : "analizando")} canciones. ¿Reiniciar ahora?", Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        StopRebuild(); _queue.Cancel(); _cache.Save(); _updater.RestartNow();
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint h, int attr, ref int v, int size);
    void DarkTitleBar() { int on = 1; _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, 4); }

    internal IReadOnlyList<Track> Tracks => _tracks;
    internal bool Busy => _pending > 0 || !_queue.Updates.IsEmpty;
    internal bool PictureReady => SpectrumBusy.Visibility != Visibility.Visible;
    internal int Pending => _pending;
    /// <summary>Prueba cada opción de los desplegables y devuelve cuántas canciones deja ver y cuántas debería.</summary>
    internal IEnumerable<(string Name, int Shown, int Expected)> TryFilters()
    {
        foreach (var c in Combos)
        {
            foreach (var o in c.Items.Cast<Choice>().ToArray())
            {
                c.SelectedItem = o;
                yield return (o.Text, List.Items.Count, _tracks.Count(t => o.Test == null || t.Result != null && o.Test(t.Result)));
            }
            c.SelectedIndex = 0;
        }
    }
    internal void SetFilters(int issue, int kbps, string text) { FIssue.SelectedIndex = issue; FKbps.SelectedIndex = kbps; FText.Text = text; ApplyFilter(); }
    internal FrameworkElement OpenIssues(bool open) { FIssue.IsDropDownOpen = open; return (FrameworkElement)((System.Windows.Controls.Primitives.Popup)FIssue.Template.FindName("PART_Popup", FIssue)).Child; }
    internal bool CoverShown => Cover.IsVisible;
    internal bool CoverAnimated => Art.Running;
    internal void ResetFilters() => ClearFilters_Click(this, new());
    internal void FilterReplace() => ClubNow.IsChecked = true;
    internal int Shown => List.Items.Count;
    internal void PressPause() => Pause_Click(PauseButton, new());
    internal void PressStop() => Stop_Click(this, new());
    internal ContextMenu OpenMenu() { More_Click(MoreButton, new()); return _menu!; }
    internal void Select(Track t) { List.SelectedItem = t; List.ScrollIntoView(t); }
}
