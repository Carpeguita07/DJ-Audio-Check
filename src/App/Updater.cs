using Velopack;
using Velopack.Sources;

namespace DJAudioCheck;

/// <summary>Busca versiones nuevas en GitHub, las descarga sola y las instala al cerrar (o al momento si se pide).</summary>
sealed class Updater
{
    public const string Repository = "https://github.com/Carpeguita07/DJ-Audio-Check";
    readonly UpdateManager _mgr = new(new GithubSource(Repository, null, false));
    UpdateInfo? _ready;

    public string? ReadyVersion => _ready?.TargetFullRelease.Version.ToString();
    public string CurrentVersion => _mgr.CurrentVersion?.ToString() ?? typeof(Updater).Assembly.GetName().Version!.ToString(3);

    /// <returns>True si hay una versión nueva ya descargada.</returns>
    public async Task<bool> CheckAsync(Action<string> status)
    {
        if (!_mgr.IsInstalled) return false;     // ejecutado sin instalar (desarrollo)
        if (_ready != null) return true;
        try
        {
            var info = await _mgr.CheckForUpdatesAsync();
            if (info == null) return false;
            await _mgr.DownloadUpdatesAsync(info, p => status($"Descargando la versión {info.TargetFullRelease.Version}… {p} %"));
            _ready = info;
            return true;
        }
        catch (Exception e) { Program.Log(e); return false; }     // sin internet: se intenta más tarde
    }

    public void RestartNow() { if (_ready != null) _mgr.ApplyUpdatesAndRestart(_ready); }

    /// <summary>Al cerrar: se instala en segundo plano y la próxima vez ya abre la versión nueva.</summary>
    public void ApplyOnExit()
    {
        if (_ready == null) return;
        try { _mgr.WaitExitThenApplyUpdates(_ready, silent: true, restart: false); } catch (Exception e) { Program.Log(e); }
    }
}
