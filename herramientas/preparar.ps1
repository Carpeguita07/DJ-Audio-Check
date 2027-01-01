# Descarga ffmpeg.exe en terceros\ (no esta en el repositorio porque GitHub no admite archivos de mas de 100 MB).
# Sale del paquete imageio-ffmpeg de PyPI, con version y huella SHA-256 fijas.
$ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue'
$raiz = Split-Path $PSScriptRoot; $destino = Join-Path $raiz 'terceros\ffmpeg.exe'

# El modelo de reconstruccion esta en el repositorio partido en trozos: aqui se juntan.
$modelo = Join-Path $raiz 'terceros\modelo\reconstruir.onnx'; $shaModelo = 'D72E22916007CFBEC3A08635D9D0233B98EE12632F535173B2051598AD7BCB3A'
if (-not (Test-Path $modelo) -or (Get-FileHash $modelo).Hash -ne $shaModelo) {
    $s = [IO.File]::Create($modelo)
    try { foreach ($p in Get-ChildItem "$modelo.parte*" | Sort-Object Name) { $b = [IO.File]::ReadAllBytes($p.FullName); $s.Write($b, 0, $b.Length) } } finally { $s.Dispose() }
    if ((Get-FileHash $modelo).Hash -ne $shaModelo) { Remove-Item $modelo; throw 'El modelo de reconstruccion no coincide con el esperado.' }
    Write-Host 'Modelo de reconstruccion listo.'
}

$sha = '3256173F3F8BFFD7DF12227C68ADF68025EDB1832273A9530688A7BB1ED8EDEC'
if ((Test-Path $destino) -and (Get-FileHash $destino).Hash -eq $sha) { Write-Host 'ffmpeg ya esta listo.'; exit 0 }
$url = 'https://files.pythonhosted.org/packages/d9/07/73b19acba7237928a8199c5526d9370b842bf51db457c4cbe835d7d2b9cd/imageio_ffmpeg-0.8.2-py3-none-win_amd64.whl'
$shaPaquete = 'C5D528E1DAA9C17C71D7A600C31E1A0983CA739A20DD014159B2B7431B0B1EA7'
$zip = Join-Path ([IO.Path]::GetTempPath()) ('ffmpeg-' + [Guid]::NewGuid() + '.zip')
try {
    [Net.ServicePointManager]::SecurityProtocol = 'Tls12'
    Invoke-WebRequest $url -OutFile $zip -UseBasicParsing
    if ((Get-FileHash $zip).Hash -ne $shaPaquete) { throw 'La descarga de ffmpeg no coincide con la esperada.' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $z = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $e = $z.Entries | Where-Object { $_.FullName -like 'imageio_ffmpeg/binaries/ffmpeg*.exe' } | Select-Object -First 1
        [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $destino, $true)
    } finally { $z.Dispose() }
    if ((Get-FileHash $destino).Hash -ne $sha) { Remove-Item $destino; throw 'ffmpeg.exe no coincide con el esperado.' }
    Write-Host 'ffmpeg descargado y comprobado.'
} finally { if (Test-Path $zip) { Remove-Item $zip } }
