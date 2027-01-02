using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace DJAudioCheck;

/// <summary>Pregunta formato y carpeta antes de reconstruir, y avisa de lo que va a ocupar y de las que ya están hechas.</summary>
partial class RebuildDialog : Window
{
    readonly RebuildSettings _settings; readonly List<Track> _tracks; readonly bool _ready; int _turn;
    /// <summary>Lo que hay que hacer, con el sitio de cada copia.</summary>
    public List<Job> Todo { get; private set; } = [];

    public RebuildDialog(RebuildSettings settings, List<Track> tracks)
    {
        InitializeComponent(); _settings = settings; _tracks = tracks;
        Head.Text = tracks.Count == 1 ? "Reconstruir 1 canción" : $"Reconstruir {tracks.Count:N0} canciones";
        foreach (var f in SaveFormat.All)
        {
            var r = new RadioButton { Style = (Style)FindResource("Tile"), GroupName = "formato", Content = new TextBlock { Text = f.Name, FontSize = 16, FontWeight = FontWeights.Bold }, Tag = f.Short, IsChecked = f == SaveFormat.Of(settings.Format) };
            r.Checked += (_, _) => { _settings.Format = f.Ext; Refresh(); }; Formats.Children.Add(r);
        }
        (settings.UseFolder && settings.Folder != null ? Chosen : Beside).IsChecked = true; _ready = true; Refresh();
    }

    void Where_Checked(object s, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (s == Chosen && _settings.Folder == null && !Pick()) { Beside.IsChecked = true; return; }
        _settings.UseFolder = s == Chosen; Refresh();
    }

    void Browse_Click(object s, RoutedEventArgs e) { if (!Pick()) return; _settings.UseFolder = true; Chosen.IsChecked = true; Refresh(); }

    bool Pick()
    {
        var d = new OpenFolderDialog { Title = "Carpeta para las canciones reconstruidas" }; if (Directory.Exists(_settings.Folder)) d.InitialDirectory = _settings.Folder;
        if (d.ShowDialog(this) != true) return false;
        _settings.Folder = d.FolderName; return true;
    }

    internal async void Refresh()
    {
        int turn = ++_turn; FolderText.Text = _settings.Folder ?? "Otra carpeta, la que tú elijas"; FolderText.ToolTip = _settings.Folder; Browse.Content = _settings.Folder == null ? "Elegir…" : "Cambiar…";
        Go.IsEnabled = false; var f = SaveFormat.Of(_settings.Format); FormatInfo.Text = f.About; string? folder = _settings.UseFolder ? _settings.Folder : null;
        // El disco puede ser lento (USB, red): fuera del hilo de la ventana
        var (missing, jobs) = await Task.Run(() => folder != null && !Directory.Exists(folder) ? (true, []) : (false, _settings.Plan(_tracks)));
        if (turn != _turn) return;
        Todo = jobs.Where(j => !j.Done).ToList(); int done = jobs.Count - Todo.Count; double minutes = Todo.Sum(j => j.Track.Duration) / 60, mb = minutes * f.MbPerMinute;
        string? problem = missing ? "No encuentro esa carpeta. Si está en un USB, conéctalo; si no, elige otra."
            : Todo.Count == 0 ? (done == 1 ? "Ya está hecha en ese formato y en esa carpeta. Si quieres repetirla, borra antes la copia." : "Ya están todas hechas en ese formato y en esa carpeta. Si quieres repetir alguna, borra antes la copia.") : null;
        Info.Foreground = (Brush)FindResource(problem == null ? "Dim" : "Fg"); Go.IsEnabled = problem == null;
        Info.Text = problem ?? $"Son {(minutes < 1 ? "menos de 1 minuto" : $"unos {minutes:N0} min")} de música y ocuparán unos {(mb < 1000 ? $"{Math.Max(1, mb):N0} MB" : $"{mb / 1000:0.0} GB")}. Con tarjeta gráfica tarda algo menos de lo que dura la música; sin ella, o con el portátil sin enchufar, bastante más."
            + (done > 0 ? $" Se {(done == 1 ? "salta 1 que ya estaba hecha" : $"saltan {done:N0} que ya estaban hechas")}." : "");
    }

    void Go_Click(object s, RoutedEventArgs e)
    {
        if (_settings.UseFolder)
            try { string probe = Path.Combine(_settings.Folder!, Path.GetRandomFileName()); using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { } }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Info.Foreground = (Brush)FindResource("Fg"); Info.Text = "Windows no deja guardar en esa carpeta. Elige otra."; return; }
        DialogResult = true;
    }

    // Para la prueba automática
    internal string InfoText => Info.Text;
    internal bool CanGo => Go.IsEnabled;
}
