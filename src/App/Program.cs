using System.IO;
using System.Runtime;
using Velopack;

namespace DJAudioCheck;

static class Program
{
    /// <summary>Datos del usuario. Fuera de la carpeta del programa, para que sobrevivan a las actualizaciones.</summary>
    public static readonly string DataDir = Environment.GetCommandLineArgs() is [_, "--probar", var dir, ..] ? Path.Combine(dir, "datos")   // las pruebas no tocan los datos reales
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DJ Audio Check");

    [STAThread]
    static void Main(string[] args)
    {
        // Tiene que ir lo primero: el instalador y el actualizador llaman al programa con órdenes propias.
        VelopackApp.Build().Run();
        Directory.CreateDirectory(DataDir);
        try { ProfileOptimization.SetProfileRoot(DataDir); ProfileOptimization.StartProfile("arranque.prof"); } catch { }
        var app = new App();
        app.InitializeComponent();
        app.DispatcherUnhandledException += (_, e) =>
        {
            Log(e.Exception);
            System.Windows.MessageBox.Show("Ha ocurrido un error inesperado:\n\n" + e.Exception.Message + "\n\nEl detalle está en " + LogFile, "DJ Audio Check");
            e.Handled = true;
        };
        app.Run(new MainWindow(args));
    }

    static string LogFile => Path.Combine(DataDir, "errores.log");
    public static void Log(Exception e) { try { File.AppendAllText(LogFile, $"{DateTime.Now:s} {e}\n\n"); } catch { } }
}
