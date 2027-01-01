using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using DJAudioCheck.Core;

namespace DJAudioCheck;

/// <summary>Reconstruir los agudos con IA y buscar el original en tiendas.</summary>
public partial class MainWindow
{
    const string RebuiltFolder = "Reconstruidas";
    readonly Rebuilder _rebuilder = new(Path.Combine(AppContext.BaseDirectory, "modelo", "reconstruir.onnx"));
    CancellationTokenSource? _rebuildCts; Task? _rebuildWork; string? _lastRebuilt;

    bool Rebuilding => _rebuildCts != null;

    /// <summary>Solo las que no son aptas y tienen un corte que reparar.</summary>
    static bool CanRebuild(Track t) => t.Result is { Rebuild.StartHz: > 0, Club: not ClubAdvice.Good } r && r.Duration <= Rebuilder.MaxMinutes * 60;

    /// <summary>Lleva el formato de origen en el nombre: en una carpeta puede haber «tema.mp3» y «tema.ogg».</summary>
    static string RebuiltPath(Track t) => Path.Combine(t.Folder, RebuiltFolder, $"{Path.GetFileNameWithoutExtension(t.Path)} (reconstruida de {Path.GetExtension(t.Path).TrimStart('.').ToUpperInvariant()}).aiff");

    /// <summary>Canciones que ya tienen su copia, para no contarlas en el botón.</summary>
    readonly HashSet<string> _rebuilt = new(StringComparer.OrdinalIgnoreCase);

    void RefreshRebuild()
    {
        int n = Rebuilding ? 0 : _tracks.Count(t => CanRebuild(t) && !_rebuilt.Contains(t.Path));
        RebuildButton.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed; RebuildButton.Content = $"Reconstruir con IA ({n:N0})";
    }

    /// <summary>Botones de la ficha de la canción elegida.</summary>
    void ShowFix(Track t)
    {
        DFix.Visibility = t.Club is not ClubAdvice.Good && !t.Result!.Issues.HasFlag(Issues.Rebuilt) ? Visibility.Visible : Visibility.Collapsed;
        DRebuild.Visibility = CanRebuild(t) ? Visibility.Visible : Visibility.Collapsed; DRebuild.IsEnabled = !Rebuilding;
    }

    async void RebuildAll_Click(object s, RoutedEventArgs e)
    {
        var all = _tracks.Where(CanRebuild).ToList(); var todo = await Task.Run(() => all.Where(t => !File.Exists(RebuiltPath(t))).ToList());
        if (Rebuilding) return;
        foreach (var t in all.Except(todo)) _rebuilt.Add(t.Path);
        RefreshRebuild();
        if (todo.Count == 0) { MessageBox.Show(this, "Todas estas canciones ya tienen su versión reconstruida en la carpeta «Reconstruidas», junto a la original.", Title); return; }
        string skip = todo.Count < all.Count ? $"\n\nSe saltan {all.Count - todo.Count} que ya estaban hechas." : "";
        if (Confirm(todo, skip)) await Rebuild(todo);
    }

    async void RebuildOne_Click(object s, RoutedEventArgs e)
    {
        if (List.SelectedItem is not Track t || !CanRebuild(t) || Rebuilding) return;
        if (File.Exists(RebuiltPath(t))) { MessageBox.Show(this, "Ya está reconstruida:\n" + RebuiltPath(t) + "\n\nSi quieres repetirla, borra antes ese archivo.", Title); return; }
        if (Confirm([t], "")) await Rebuild([t]);
    }

    bool Confirm(List<Track> todo, string extra) => MessageBox.Show(this,
        (todo.Count == 1 ? "Se va a reconstruir 1 canción." : $"Se van a reconstruir {todo.Count:N0} canciones ({TimeSpan.FromSeconds(todo.Sum(t => t.Duration)).TotalMinutes:0} minutos de música).") +
        "\n\nLa IA crea los agudos que faltan imitando cómo deberían sonar. Queda mucho mejor que la cortada, pero no es la grabación original: si puedes conseguirla, úsala." +
        "\n\nTus archivos no se tocan. Las nuevas se guardan en una carpeta «Reconstruidas» junto a cada original, en AIFF de 24 bits. Tarda: con tarjeta gráfica, algo menos de lo que dura la música; sin ella, varias veces más." + extra,
        Title, MessageBoxButton.OKCancel) == MessageBoxResult.OK;

    /// <summary>Reconstruye una detrás de otra. Las que salen bien se añaden a la lista ya analizadas.</summary>
    internal async Task<(int Ok, List<string> Errors)> Rebuild(List<Track> todo)
    {
        var cts = _rebuildCts = new(); int ok = 0; var errors = new List<string>(); var clock = Stopwatch.StartNew();
        double total = todo.Sum(t => t.Duration), before = 0;
        RebuildPanel.Visibility = RebuildCancel.Visibility = RebuildBar.Visibility = Visibility.Visible; RebuildOpen.Visibility = RebuildClose.Visibility = Visibility.Collapsed; RefreshRebuild();
        if (List.SelectedItem is Track { Result: not null } now) ShowFix(now);
        try
        {
            for (int i = 0; i < todo.Count; i++)
            {
                var t = todo[i]; string to = RebuiltPath(t); int k = i; double at = before; bool live = true;
                void Show(double p)
                {
                    if (!live || cts.IsCancellationRequested) return;
                    double f = (at + p * t.Duration) / total, left = f > 0.02 ? clock.Elapsed.TotalSeconds / f * (1 - f) : 0;
                    RebuildBar.Value = f * 100;
                    RebuildText.Text = $"Reconstruyendo {(todo.Count > 1 ? $"{k + 1} de {todo.Count}: " : "")}{t.Name}" + (p == 0 && k == 0 ? " · Preparando la IA…" : left == 0 ? "" : left < 60 ? " · Menos de un minuto" : $" · Quedan unos {Math.Ceiling(left / 60):0} min");
                    RebuildText.ToolTip = _rebuilder.Device == "" ? null : "Calculando con: " + _rebuilder.Device;
                }
                Show(0); var progress = new Progress<double>(Show);
                try
                {
                    var range = t.Result!.Rebuild; string path = t.Path;
                    var work = Task.Run(() => { Directory.CreateDirectory(Path.GetDirectoryName(to)!); _rebuilder.Run(path, range, to, progress, cts.Token); });
                    _rebuildWork = work; await work; ok++; _lastRebuilt = to; _rebuilt.Add(path); AddPaths([to]);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception e) { Program.Log(e); errors.Add($"{t.Name}: {e.Message}"); }
                live = false; before += t.Duration;
            }
        }
        finally { _rebuildCts = null; _rebuildWork = null; cts.Dispose(); await Task.Run(_rebuilder.Release); }
        RebuildBar.Visibility = RebuildCancel.Visibility = Visibility.Collapsed; RebuildClose.Visibility = Visibility.Visible; RebuildOpen.Visibility = ok > 0 ? Visibility.Visible : Visibility.Collapsed;
        RebuildText.Text = (ok == 0 ? "No se ha reconstruido ninguna." : ok == 1 ? "1 canción reconstruida. Escúchala antes de pincharla." : $"{ok:N0} canciones reconstruidas. Escúchalas antes de pincharlas.") + (errors.Count > 0 ? $" Han fallado {errors.Count}." : "");
        RebuildText.ToolTip = errors.Count > 0 ? string.Join("\n", errors.Take(15)) : null;
        RefreshRebuild(); if (List.SelectedItem is Track { Result: not null } sel) ShowFix(sel);
        return (ok, errors);
    }

    void RebuildCancel_Click(object s, RoutedEventArgs e) { _rebuildCts?.Cancel(); RebuildText.Text = "Cancelando…"; }
    void RebuildClose_Click(object s, RoutedEventArgs e) => RebuildPanel.Visibility = Visibility.Collapsed;
    void RebuildOpen_Click(object s, RoutedEventArgs e) { if (File.Exists(_lastRebuilt)) Process.Start("explorer.exe", $"/select,\"{_lastRebuilt}\""); }

    /// <summary>Al cerrar: se corta y se espera un poco, para que no quede ningún archivo a medias.</summary>
    void StopRebuild()
    {
        var work = _rebuildWork; _rebuildCts?.Cancel();
        try { work?.Wait(6000); } catch (AggregateException) { }
    }

    // ---------- Buscar el original ----------

    static readonly (string Name, string Url)[] Stores = [("Beatport", "https://www.beatport.com/search?q="), ("Bandcamp", "https://bandcamp.com/search?q="), ("Qobuz", "https://www.qobuz.com/es-es/search/tracks/")];

    [GeneratedRegex(@"[\(\[][^\)\]]*(kbps|\b(128|160|192|224|256|320)\b|official|lyric|video|audio|free|download|www\.|\.com)[^\)\]]*[\)\]]|\b\d{3} ?kbps\b|\b(320|256|192|128)\b$|^\d{1,3}\s*[.\-_)]\s+|^0\d\s+", RegexOptions.IgnoreCase)] private static partial Regex Noise();
    [GeneratedRegex(@"\s+-\s+|\s+")] private static partial Regex Gaps();

    /// <summary>El nombre del archivo, sin números de pista ni restos como «(320 kbps)» u «[Official Video]».</summary>
    internal static string SearchText(string file)
    {
        string raw = Path.GetFileNameWithoutExtension(file).Replace('_', ' '), t = Gaps().Replace(Noise().Replace(raw, " "), " ").Trim(' ', '-');
        return t.Length > 1 ? t : raw;
    }

    void SearchOriginal_Click(object s, RoutedEventArgs e)
    {
        if (List.SelectedItem is not Track t) return;
        string q = SearchText(t.Name); var m = _menu = new ContextMenu { PlacementTarget = (UIElement)s, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (name, url) in Stores)
        {
            var i = new MenuItem { Header = "Buscar en " + name, ToolTip = $"Abre el navegador y busca «{q}»" };
            i.Click += (_, _) => Process.Start(new ProcessStartInfo(url + Uri.EscapeDataString(q)) { UseShellExecute = true }); m.Items.Add(i);
        }
        m.IsOpen = true;
    }

    // Para la prueba automática
    internal List<Track> Rebuildable => [.. _tracks.Where(CanRebuild)];
    internal static string OutputOf(Track t) => RebuiltPath(t);
    internal void PressCancelRebuild() => RebuildCancel_Click(this, new());
    internal string RebuildStatus => RebuildText.Text;
    internal string RebuildDevice => _rebuilder.Device;
    internal ContextMenu OpenStores() { SearchOriginal_Click(DSearch, new()); return _menu!; }
}
