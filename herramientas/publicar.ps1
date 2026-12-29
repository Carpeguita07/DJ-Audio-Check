# Crea el instalador en Releases\. Lo usan tanto GitHub Actions como quien quiera compilar en su ordenador.
#   powershell -ExecutionPolicy Bypass -File herramientas\publicar.ps1 [-SinPruebas]
param([switch]$SinPruebas)
$ErrorActionPreference = 'Stop'
$raiz = Split-Path $PSScriptRoot; Set-Location $raiz
$version = (Get-Content version.txt -Raw).Trim()
function Invoke-Paso([string]$nombre, [scriptblock]$que) {
    Write-Host "== $nombre"; & $que
    if ($LASTEXITCODE -ne 0) { throw "Ha fallado: $nombre" }
}
Invoke-Paso 'ffmpeg' { & powershell -NoProfile -ExecutionPolicy Bypass -File herramientas\preparar.ps1 }
if (-not $SinPruebas) { Invoke-Paso 'Pruebas del motor' { dotnet test tests\Core.Tests -c Release --nologo } }
if (Test-Path publicado) { Remove-Item publicado -Recurse -Force }
Invoke-Paso "Compilar la version $version" { dotnet publish src\App -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true -p:DebugType=none -o publicado }
Invoke-Paso 'Herramienta vpk' { dotnet tool restore }
Invoke-Paso 'Instalador' {
    dotnet vpk pack --runtime win-x64 --packId DJAudioCheck --packVersion $version --packDir publicado --mainExe 'DJ Audio Check.exe' `
        --packTitle 'DJ Audio Check' --packAuthors 'DJ Audio Check' --icon src\App\Assets\icono.ico --outputDir Releases
}
Write-Host "Listo: Releases\DJAudioCheck-win-Setup.exe ($version)"
