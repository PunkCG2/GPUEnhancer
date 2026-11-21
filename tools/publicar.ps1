# Publica RTX Enhancer como carpeta portable (dist\RtxEnhancer) y ZIP.
# Uso: pwsh -File tools\publicar.ps1 [-SinFfmpeg]
param([switch]$SinFfmpeg)

$ErrorActionPreference = 'Stop'

# All paths come from the script location, so the folder it is run from does not matter.
$raiz      = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$dist      = Join-Path $raiz 'dist'
$salida    = Join-Path $dist 'RtxEnhancer'
$obj       = Join-Path $dist 'obj'
$appProj   = Join-Path $raiz 'src\RtxEnhancer.App\RtxEnhancer.App.csproj'
$nativo    = Join-Path $raiz 'src\core\rtxenh.vcxproj'
$ffOrigen  = Join-Path $raiz 'third_party\ffmpeg\bin'
$plantilla = Join-Path $raiz 'tools\LICENCIAS.plantilla.txt'

$avisos = [System.Collections.Generic.List[string]]::new()

function Stop-Publicacion([string]$mensaje) {
    Write-Host "ERROR: $mensaje" -ForegroundColor Red
    exit 1
}

function Aviso([string]$mensaje) {
    $avisos.Add($mensaje)
    Write-Host "AVISO: $mensaje" -ForegroundColor Yellow
}

# Deletes a folder only when its exact computed path ends with the expected suffix.
function Remove-Carpeta([string]$ruta, [string]$terminacion) {
    if (-not (Test-Path -LiteralPath $ruta)) { return }
    $completa = [System.IO.Path]::GetFullPath($ruta)
    if (-not $completa.EndsWith($terminacion, [StringComparison]::OrdinalIgnoreCase)) {
        Stop-Publicacion "Ruta inesperada, no se borra: $completa"
    }
    Remove-Item -LiteralPath $completa -Recurse -Force
}

# ffmpeg is checked before anything is built: without it the whole run would be wasted.
if (-not $SinFfmpeg) {
    foreach ($f in 'ffmpeg.exe', 'ffprobe.exe') {
        if (-not (Test-Path -LiteralPath (Join-Path $ffOrigen $f))) {
            Stop-Publicacion "Falta ffmpeg. Copie ffmpeg.exe y ffprobe.exe (con sus .dll) en '$ffOrigen', o ejecute el script con -SinFfmpeg."
        }
    }
}

# 1. Native core (Release x64) with MSBuild found by vswhere.
Write-Host 'Compilando el núcleo nativo (Release x64)...'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere)) {
    Stop-Publicacion "No se encuentra vswhere.exe en '$vswhere'. Instale Visual Studio con la carga de trabajo de C++."
}
$msbuild = & $vswhere -latest -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) { Stop-Publicacion 'vswhere no encontró MSBuild.exe. Instale Visual Studio con MSBuild.' }
& $msbuild $nativo -p:Configuration=Release -p:Platform=x64 -nologo -v:minimal
if ($LASTEXITCODE -ne 0) { Stop-Publicacion "La compilación del núcleo nativo falló (código $LASTEXITCODE)." }

# 2. Clean the two output folders this script owns, then publish.
Remove-Carpeta $salida '\dist\RtxEnhancer'
Remove-Carpeta $obj '\dist\obj'
Write-Host 'Publicando la aplicación (self-contained, win-x64)...'
dotnet publish $appProj -c Release -r win-x64 --self-contained true --artifacts-path $obj -o $salida
if ($LASTEXITCODE -ne 0) { Stop-Publicacion "dotnet publish falló (código $LASTEXITCODE)." }

# 3. Version from the published executable, without the +commit suffix.
$exe = Join-Path $salida 'RtxEnhancer.exe'
if (-not (Test-Path -LiteralPath $exe)) { Stop-Publicacion "No se generó RtxEnhancer.exe en '$salida'." }
$version = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion -replace '\+.*$', ''
Write-Host "Versión: $version"

# 4. ffmpeg: copy from third_party and check the copy.
$ffEstado = 'no incluido'
$ffLinea  = '   No incluido en este paquete.'
$ffBuild  = ''
if ($SinFfmpeg) {
    $ffEstado = 'omitido (-SinFfmpeg)'
    Aviso 'ffmpeg omitido por -SinFfmpeg: el paquete no lo incluye.'
} else {
    $ffFuentes = 'ffmpeg.exe', 'ffprobe.exe' | ForEach-Object { Join-Path $ffOrigen $_ }
    if (-not (Test-Path -LiteralPath $ffFuentes[0]) -or -not (Test-Path -LiteralPath $ffFuentes[1])) {
        Stop-Publicacion "Falta ffmpeg. Copie ffmpeg.exe y ffprobe.exe (con sus .dll) en '$ffOrigen', o ejecute el script con -SinFfmpeg."
    }
    $ffDestino = Join-Path $salida 'ffmpeg'
    New-Item -ItemType Directory -Force -Path $ffDestino | Out-Null
    Copy-Item -LiteralPath $ffFuentes -Destination $ffDestino -Force
    Get-ChildItem -LiteralPath $ffOrigen -Filter '*.dll' -File | Copy-Item -Destination $ffDestino -Force

    $ffExe = Join-Path $ffDestino 'ffmpeg.exe'
    $encoders = (& $ffExe -hide_banner -encoders 2>&1 | Out-String)
    if ($LASTEXITCODE -ne 0) { Stop-Publicacion "La ffmpeg copiada no se ejecuta (código $LASTEXITCODE)." }
    foreach ($necesario in 'h264_nvenc', 'hevc_nvenc', '\saac\s') {
        if ($encoders -notmatch $necesario) {
            Stop-Publicacion "La ffmpeg aportada no tiene el codificador '$necesario'. Use una compilación con NVENC y AAC."
        }
    }
    $buildconf = (& $ffExe -hide_banner -buildconf 2>&1 | Out-String)
    if ($buildconf -match '--enable-nonfree') {
        Stop-Publicacion 'La ffmpeg aportada se compiló con --enable-nonfree: no puede redistribuirse. Use otra compilación.'
    }
    if ($buildconf -match '--enable-gpl') {
        $ffBuild = 'GPL'
        Aviso 'La ffmpeg aportada se compiló con --enable-gpl: su licencia es GPL, no LGPL. Revise LICENCIAS.txt.'
    } else {
        $ffBuild = 'LGPL (sin --enable-gpl)'
    }
    $ffEstado = "incluido, $ffBuild"
    $ffLinea  = "   Publicador: FFmpeg Project.`n   Licencia: LGPL o GPL, según la compilación incluida. Esta compilación: $ffBuild.`n   Enlace: https://ffmpeg.org/legal.html"
}

# 5. Generative model: optional. Missing files are a warning, not a failure.
$genEstado = 'no incluido'
$modeloDir = Join-Path $salida 'models'
$modeloArchivos = 'real_esrgan_general_x4v3.onnx', 'real_esrgan_general_x4v3.data'
$faltan = @($modeloArchivos | Where-Object { -not (Test-Path -LiteralPath (Join-Path $modeloDir $_)) })
if ($faltan.Count -eq 0) {
    $genEstado = 'incluido'
} else {
    Aviso "Generativo: no incluido. Faltan en models\: $($faltan -join ', ')."
    Write-Host 'Generativo: no incluido' -ForegroundColor Yellow
}

# 6. Licences: text from the template, plus the licence files of the NuGet packages.
if (-not (Test-Path -LiteralPath $plantilla)) { Stop-Publicacion "Falta la plantilla de licencias: '$plantilla'." }
$texto = (Get-Content -LiteralPath $plantilla -Raw -Encoding utf8).Replace('{{FFMPEG}}', $ffLinea)
$texto = $texto -replace "`r?`n", "`r`n"
Set-Content -LiteralPath (Join-Path $salida 'LICENCIAS.txt') -Value $texto -Encoding utf8

# Package versions come from the restore of the publish (project.assets.json under dist\obj).
$assetsFile = Get-ChildItem -LiteralPath $obj -Recurse -Filter project.assets.json -File -ErrorAction SilentlyContinue |
    Where-Object { (Get-Content -LiteralPath $_.FullName -Raw) -match 'Microsoft\.AI\.DirectML/' } |
    Select-Object -First 1
$gpLinea = (dotnet nuget locals global-packages --list 2>&1 | Out-String)
$gp = if ($gpLinea -match 'global-packages:\s*(.+)') { $matches[1].Trim() } else { $null }

$paquetes = @(
    @{ Nombre = 'Microsoft.ML.OnnxRuntime.DirectML'; Carpeta = 'microsoft.ml.onnxruntime.directml' },
    @{ Nombre = 'Microsoft.AI.DirectML';             Carpeta = 'microsoft.ai.directml' }
)
foreach ($paquete in $paquetes) {
    $verPaquete = $null
    if ($assetsFile) {
        $contenido = Get-Content -LiteralPath $assetsFile.FullName -Raw
        if ($contenido -match ('"' + [regex]::Escape($paquete.Nombre) + '/([^"]+)"')) { $verPaquete = $matches[1] }
    }
    if (-not $verPaquete -or -not $gp) {
        Aviso "Licencias de $($paquete.Nombre): no se pudo determinar la versión o la carpeta de paquetes NuGet."
        continue
    }
    $origen = Join-Path $gp (Join-Path $paquete.Carpeta $verPaquete)
    $ficheros = @()
    if (Test-Path -LiteralPath $origen) {
        $ficheros = @(Get-ChildItem -LiteralPath $origen -File | Where-Object { $_.Name -match '^(LICEN[SC]E|ThirdPartyNotices|NOTICE)' })
    }
    if ($ficheros.Count -eq 0) {
        Aviso "Licencias de $($paquete.Nombre) ${verPaquete}: no se encontraron archivos de licencia en '$origen'."
        continue
    }
    $destino = Join-Path $salida (Join-Path 'licencias' $paquete.Carpeta)
    New-Item -ItemType Directory -Force -Path $destino | Out-Null
    Copy-Item -LiteralPath $ficheros.FullName -Destination $destino -Force
}

# 7. Clean debug files and check the folder.
Get-ChildItem -LiteralPath $salida -Recurse -File |
    Where-Object { $_.Extension -eq '.pdb' -or $_.Name -eq 'DirectML.Debug.dll' -or $_.Name -eq 'onnxruntime.lib' } |
    Remove-Item -Force

$requeridos = 'RtxEnhancer.exe', 'rtxenh.dll', 'nvngx_vsr.dll', 'NvOFFRUC.dll', 'cudart64_110.dll', 'onnxruntime.dll', 'DirectML.dll'
foreach ($f in $requeridos) {
    if (-not (Test-Path -LiteralPath (Join-Path $salida $f))) { Stop-Publicacion "Falta $f en el paquete." }
}

# The worker mode of the application must run: exit code 0 expected.
$probe = Start-Process -FilePath $exe -ArgumentList 'fruc-worker', '--probe' -Wait -PassThru -NoNewWindow
if ($probe.ExitCode -ne 0) { Stop-Publicacion "RtxEnhancer.exe fruc-worker --probe devolvió $($probe.ExitCode)." }
Write-Host 'Comprobación fruc-worker --probe: correcta.'

# 8. ZIP with the top-level folder RtxEnhancer\.
$zip = Join-Path $dist "RtxEnhancer-$version-win-x64.zip"
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($salida, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $true)

# 9. Summary.
$archivos = @(Get-ChildItem -LiteralPath $salida -Recurse -File)
$mbCarpeta = [math]::Round((($archivos | Measure-Object -Property Length -Sum).Sum) / 1MB, 1)
$mbZip = [math]::Round((Get-Item -LiteralPath $zip).Length / 1MB, 1)

# Remove the intermediate folder created by this script.
Remove-Carpeta $obj '\dist\obj'

Write-Host ''
Write-Host '===== RESUMEN ====='
Write-Host "Versión: $version"
Write-Host "Carpeta: $salida ($mbCarpeta MB, $($archivos.Count) archivos)"
Write-Host "ZIP: $zip ($mbZip MB)"
Write-Host "ffmpeg: $ffEstado"
Write-Host "Generativo: $genEstado"
if ($avisos.Count -gt 0) {
    Write-Host 'Avisos:'
    $avisos | ForEach-Object { Write-Host "  - $_" -ForegroundColor Yellow }
} else {
    Write-Host 'Avisos: ninguno'
}
