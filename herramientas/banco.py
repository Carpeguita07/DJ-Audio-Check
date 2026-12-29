"""Banco de pruebas del motor: crea archivos falsos a partir de originales y cuenta los aciertos.

  python herramientas/banco.py CARPETA_DE_ORIGINALES CARPETA_DE_TRABAJO

Los originales tienen que ser WAV/FLAC/AIFF de verdad (producciones propias, CD...). Usa 45 s de cada uno.
Solo necesita Python 3, el SDK de .NET 10 y terceros/ffmpeg.exe (herramientas/preparar.ps1).
"""
import collections, csv, io, os, subprocess, sys
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

RAIZ = Path(__file__).resolve().parent.parent
FF = RAIZ / "terceros" / "ffmpeg.exe"
L = ["-c:a", "libmp3lame"]
A320 = ["-ar", "44100", *L, "-b:a", "320k"]
WAV = ["-ar", "44100", "-c:a", "pcm_s16le"]
# nombre: (extensión, opciones, ¿es buena calidad?)
CODIFICAR = {
    "mp3_320": ("mp3", [*L, "-b:a", "320k"], True), "mp3_V0": ("mp3", [*L, "-q:a", "0"], True), "mp3_256": ("mp3", [*L, "-b:a", "256k"], True),
    "mp3_192": ("mp3", [*L, "-b:a", "192k"], False), "mp3_160": ("mp3", [*L, "-b:a", "160k"], False), "mp3_128": ("mp3", [*L, "-b:a", "128k"], False),
    "aac_256": ("m4a", ["-c:a", "aac", "-b:a", "256k"], True), "aac_128": ("m4a", ["-c:a", "aac", "-b:a", "128k"], False),
    "opus_160": ("opus", ["-c:a", "libopus", "-b:a", "160k"], True), "ogg_q5": ("ogg", ["-c:a", "libvorbis", "-q:a", "5"], True), "flac": ("flac", ["-c:a", "flac"], True),
}


def ff(*a):
    r = subprocess.run([FF, "-v", "error", "-nostdin", "-y", *map(str, a)], capture_output=True, text=True)
    if r.returncode:
        print("ffmpeg:", a[-1], r.stderr[:200], file=sys.stderr)


def main(origen, trabajo):
    trabajo = Path(trabajo); src, gen = trabajo / "originales", trabajo / "generados"
    src.mkdir(parents=True, exist_ok=True); gen.mkdir(exist_ok=True)
    lista = sorted(p for p in Path(origen).rglob("*") if p.suffix.lower() in (".wav", ".flac", ".aif", ".aiff"))
    if not lista:
        sys.exit("No hay originales en esa carpeta.")

    def crear(t):
        n, w = t; o = src / f"{n:03d}.wav"
        ff("-ss", "20", "-t", "45", "-i", w, "-vn", "-map_metadata", "-1", "-c:a", "pcm_s16le", o)
        if not o.exists() or o.stat().st_size < 1_000_000:
            ff("-t", "45", "-i", w, "-vn", "-map_metadata", "-1", "-c:a", "pcm_s16le", o)
        for k, (ext, op, _) in CODIFICAR.items():
            g = gen / f"{n:03d}__{k}.{ext}"; ff("-i", o, *op, g)
            if k == "flac":
                continue
            ff("-i", g, *WAV, gen / f"{n:03d}__{k}__a_WAV.wav")
            if k not in ("mp3_320", "mp3_V0"):
                ff("-i", g, *A320, gen / f"{n:03d}__{k}__a_320.mp3")
                ff("-ss", "0.7131", "-i", g, *A320, gen / f"{n:03d}__{k}__a_320_desplazado.mp3")

    with ThreadPoolExecutor(os.cpu_count() // 2 or 1) as p:
        list(p.map(crear, enumerate(lista)))
    r = subprocess.run(["dotnet", "run", "--project", RAIZ / "src" / "Cli", "-c", "Release", "--", "-ffmpeg", FF, src, gen], capture_output=True, text=True, encoding="utf-8")
    (trabajo / "resultados.csv").write_text(r.stdout, encoding="utf-8")
    t = collections.defaultdict(collections.Counter)
    for f in csv.DictReader(io.StringIO(r.stdout.lstrip("\ufeff")), delimiter=";"):
        t[Path(f["archivo"]).stem.partition("__")[2] or "ORIGINAL"][f.get("veredicto") or "Error"] += 1
    if not t:
        sys.exit("El motor no ha devuelto resultados:\n" + r.stderr[-2000:])
    cols = ["Real", "LowQuality", "Doubtful", "Fake", "Error"]
    print("tipo".ljust(32), *(c.rjust(10) for c in cols)); mal = 0
    for k in sorted(t):
        print(k.ljust(32), *(str(t[k][c]).rjust(10) for c in cols))
        if "__a_" not in k:
            mal += t[k]["Fake"]
    print(f"\nAuténticos acusados de falsos: {mal} (tiene que ser 0)")
    return 1 if mal else 0


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    sys.exit(main(*sys.argv[1:]))
