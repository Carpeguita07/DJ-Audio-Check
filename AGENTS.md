# Guía para continuar el proyecto

Para cualquier persona o IA que siga con DJ Audio Check. El dueño es DJ, no programador: háblale en español y sin tecnicismos.

## Lo que pidió el dueño (no romper)

1. Decir qué canciones son reales y cuáles falsas, en cualquier formato, con un análisis **muy fiable**.
2. El espectrograma tiene que servir de **prueba visual** de que el archivo está mal.
3. Analizar **muchas canciones a la vez**, lo más rápido posible.
4. Instalar = ejecutar un único `.exe`. Nada más.
5. Las actualizaciones se descargan y se instalan solas.
6. Una conclusión de qué canciones sustituir para que suenen bien en discoteca, con filtro propio.
7. Reconstruir con IA las canciones no aptas, con la mejor calidad posible, sin tocar los originales.
8. Este repositorio debe bastar para que otro continúe.

Regla del motor: **acusar a una canción auténtica es peor que dejar escapar una falsa.** Ante la duda, «Dudosa».

## Mapa

| Ruta | Qué es |
|---|---|
| `src/Core` | Motor, sin interfaz. `Decoder` (ffmpeg por tubería), `Spectrum` (corte de agudos), `Traces` (huellas MP3 y AAC), `Analyzer` (una pasada por canción), `Judge` (reglas del veredicto y textos), `Club` (si sirve para discoteca), `Spectrogram` (imagen), `Rebuilder` (reconstruye los agudos con IA), `Network` (ejecuta la red) |
| `src/App` | Ventana WPF. `AnalysisQueue` (un hilo por núcleo), `ResultCache` (resultados guardados), `Drawing` (espectrograma y marcas), `Updater` (Velopack), `MainWindow.Rebuild.cs` (reconstruir y buscar el original), `RebuildDialog` y `RebuildSettings` (formato y carpeta de las reconstruidas), `SelfTest` (prueba automática) |
| `src/Cli` | `djcheck`: el mismo motor en consola, con salida CSV. Con `-reconstruir terceros\modelo CARPETA archivos...` reconstruye |
| `tests/Core.Tests` | Pruebas automáticas |
| `herramientas` | `preparar.ps1` (baja ffmpeg), `convertir_modelo.py` (crea el modelo a partir de los pesos de Apollo), `publicar.ps1` (crea el instalador), `banco.py` (mide los aciertos) |
| `version.txt` | Número de versión. Cambiarlo en `main` publica una versión nueva |
| `terceros/modelo` | Modelo de reconstrucción en piezas. **No volver a juntarlo**: con la red entera, Windows reiniciaba la gráfica en portátiles con batería (ver `Network.cs`) |
| `docs/RECONSTRUCCION.md` | Cómo reconstruye, por qué este modelo y qué se ha medido |
| `docs/ALGORITMO.md` | Cómo decide, de dónde sale cada umbral y resultados |

## Compilar

Hace falta Windows y el [SDK de .NET 10](https://dotnet.microsoft.com/download).

```powershell
powershell -ExecutionPolicy Bypass -File herramientas\preparar.ps1   # solo la primera vez
dotnet test tests\Core.Tests -c Release
dotnet run --project src\App -c Release
```

Para crear el instalador en `Releases\`:

```powershell
powershell -ExecutionPolicy Bypass -File herramientas\publicar.ps1
```

## Publicar una versión

1. Sube el número de `version.txt` (por ejemplo, de `1.0.0` a `1.0.1`). Siempre hacia arriba.
2. Súbelo a `main`, junto con los cambios o después de ellos.
3. GitHub Actions (`.github/workflows/publicar.yml`) compila, pasa las pruebas y publica la Release en unos minutos. Si una prueba falla, no publica.
4. Los programas instalados la encuentran solos.

No borres de las Releases los archivos `releases.win.json` ni `.nupkg`: son los que lee el actualizador. No cambies `packId` (`DJAudioCheck`) ni el nombre del repositorio sin publicar antes una versión que apunte al sitio nuevo en `src/App/Updater.cs`. El repositorio tiene que seguir siendo **público**, porque el programa consulta las versiones sin contraseña.

## Al cambiar el motor

- Pasa `herramientas/banco.py` antes y después, y compara. Ninguna auténtica puede salir «Falsa».
- Sube `EngineVersion` en `src/App/ResultCache.cs`. Si no, seguirán saliendo los veredictos guardados.
- Actualiza `docs/ALGORITMO.md` si cambian los umbrales.
- No subas música con derechos de autor al repositorio.

## Probar la ventana sin manos

```powershell
& "src\App\bin\Release\net10.0-windows\DJ Audio Check.exe" --probar C:\salida C:\carpeta\con\canciones
```

Deja en `C:\salida` capturas de cada tipo de resultado y un `resumen.txt` con el tiempo y el mayor parón de la ventana.

Para probar pausar, seguir y detener, pon `--parar` antes de las canciones (al menos 40 que no estén ya analizadas). Con `--mover` prueba a apartar las falsas, sobre copias. Con `--reconstruir` cancela una reconstrucción a medias, las hace todas y luego repite una en cada formato y en una carpeta elegida, también sobre copias. Usa canciones de 5-10 segundos: se reconstruye unas diez veces. Las tres escriben `BIEN` o `FALLO` en cada comprobación.

## Detalles que cuestan de descubrir

- Un MP3 lleva siempre **su propia** huella. Al leerlo sin quitar el retardo (`-flags2 +skip_manual`) cae en la alineación 1, con un eco en la 289. `Analyzer` excluye las dos; lo que quede es de un MP3 anterior.
- La huella AAC no acusa nunca por sí sola: algunos efectos de estudio dejan una igual.
- Solo LAME garantiza agudos hasta 20 kHz a 320. Fraunhofer y Microsoft recortan más, por eso `Judge` mira qué programa creó el MP3.
- `VelopackApp.Build().Run()` tiene que ser lo primero de `Main`.
- Los datos del usuario están en `%AppData%\DJ Audio Check`, fuera de la carpeta del programa, que se sustituye al actualizar.
- `ffmpeg.exe` pesa más de 100 MB y GitHub no lo admite: lo baja `preparar.ps1` con versión y huella fijas.
- El instalador no está firmado; una firma digital quitaría el aviso de Windows, pero es de pago.

## Portada y arranque

- La app se abre maximizada. Sin canciones se ve la portada (`Cover` en `MainWindow.xaml`, `ShowCover` en el código); el dibujo animado es `src/App/CoverArt.cs`. Es decorativo y se para en cuanto hay canciones.
- `TieredCompilation` está en `false` en `App.csproj` a propósito: con ella activa, si la app llevaba unos segundos abierta el análisis empezaba unas 4 veces más lento. Antes de cambiarlo, medir con `--probar` sobre lo que genera `dotnet publish`.
