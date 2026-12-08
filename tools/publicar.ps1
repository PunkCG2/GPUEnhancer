# Publica RTX Enhancer como carpeta portable (dist\RtxEnhancer) y ZIP.
# Uso: pwsh -File tools\publicar.ps1
#
# El paquete no lleva .NET ni ffmpeg: el lanzador (RtxEnhancer.exe) usa el .NET del sistema o lo descarga, y la
# aplicación (app\RtxEnhancer.exe) usa el ffmpeg del sistema o lo descarga.

$ErrorActionPreference = 'Stop'

# All paths come from the script location, so the folder it is run from does not matter.
$raiz      = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$dist      = Join-Path $raiz 'dist'
$salida    = Join-Path $dist 'RtxEnhancer'
$appDir    = Join-Path $salida 'app'
$obj       = Join-Path $dist 'obj'
$appProj   = Join-Path $raiz 'src\RtxEnhancer.App\RtxEnhancer.App.csproj'
$nativo    = Join-Path $raiz 'src\core\rtxenh.vcxproj'
$lanzProj  = Join-Path $raiz 'src\launcher\launcher.vcxproj'
$lanzExe   = Join-Path $raiz 'build\Release\launcher\RtxEnhancer.exe'
$plantilla = Join-Path $raiz 'tools\LICENCIAS.plantilla.txt'
$eulaNvidia = Join-Path $raiz 'tools\NVIDIA-EULA.txt'
$frucSetup = Join-Path $raiz 'tools\FRUC-SETUP.txt'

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

# 1. Native core and launcher (Release x64) with MSBuild found by vswhere.
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere)) {
    Stop-Publicacion "No se encuentra vswhere.exe en '$vswhere'. Instale Visual Studio con la carga de trabajo de C++."
}
$msbuild = & $vswhere -latest -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) { Stop-Publicacion 'vswhere no encontró MSBuild.exe. Instale Visual Studio con MSBuild.' }

Write-Host 'Compilando el núcleo nativo (Release x64)...'
& $msbuild $nativo -p:Configuration=Release -p:Platform=x64 -nologo -v:minimal
if ($LASTEXITCODE -ne 0) { Stop-Publicacion "La compilación del núcleo nativo falló (código $LASTEXITCODE)." }

Write-Host 'Compilando el lanzador (Release x64)...'
& $msbuild $lanzProj -p:Configuration=Release -p:Platform=x64 -nologo -v:minimal
if ($LASTEXITCODE -ne 0) { Stop-Publicacion "La compilación del lanzador falló (código $LASTEXITCODE)." }
if (-not (Test-Path -LiteralPath $lanzExe)) { Stop-Publicacion "No se generó el lanzador en '$lanzExe'." }

# 2. Clean the two output folders this script owns, then publish the application into app\.
#    Framework-dependent: .NET comes from the system or from the launcher's download.
Remove-Carpeta $salida '\dist\RtxEnhancer'
Remove-Carpeta $obj '\dist\obj'
Write-Host 'Publicando la aplicación (dependiente del sistema, win-x64)...'
dotnet publish $appProj -c Release -r win-x64 --self-contained false --artifacts-path $obj -o $appDir
if ($LASTEXITCODE -ne 0) { Stop-Publicacion "dotnet publish falló (código $LASTEXITCODE)." }

# 3. Version from the published executable, without the +commit suffix.
$exe = Join-Path $appDir 'RtxEnhancer.exe'
if (-not (Test-Path -LiteralPath $exe)) { Stop-Publicacion "No se generó RtxEnhancer.exe en '$appDir'." }
$version = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion -replace '\+.*$', ''
Write-Host "Versión: $version"

# 4. The launcher goes to the root of the package.
$lanzDestino = Join-Path $salida 'RtxEnhancer.exe'
Copy-Item -LiteralPath $lanzExe -Destination $lanzDestino -Force

# 5. Generative model: optional. Missing files are a warning, not a failure.
$genEstado = 'no incluido'
$modeloDir = Join-Path $appDir 'models'
$modeloArchivos = 'real_esrgan_general_x4v3_fp16.onnx', 'real_esrgan_general_x4v3_fp16_2x.onnx',
                  'real_esrgan_general_x4v3_fp16_nv12.onnx', 'real_esrgan_general_x4v3_fp16_2x_nv12.onnx',
                  'real_esrgan_general_x4v3_fp16_nv12_any.onnx'
$faltan = @($modeloArchivos | Where-Object { -not (Test-Path -LiteralPath (Join-Path $modeloDir $_)) })
if ($faltan.Count -eq 0) {
    $genEstado = 'incluido'
} else {
    Aviso "Generativo: no incluido. Faltan en app\models\: $($faltan -join ', ')."
}

# 5b. HDR conversion (nvngx_truehdr.dll, next to the VSR library): optional too. Missing is a warning, not a failure.
$hdrEstado = 'no incluido'
if (Test-Path -LiteralPath (Join-Path $appDir 'nvngx_truehdr.dll')) {
    $hdrEstado = 'incluido'
} else {
    Aviso "HDR: no incluido. Falta app\nvngx_truehdr.dll."
}

# 6. Licences: text from the template, plus the licence files of the NuGet packages.
if (-not (Test-Path -LiteralPath $plantilla)) { Stop-Publicacion "Falta la plantilla de licencias: '$plantilla'." }
$texto = (Get-Content -LiteralPath $plantilla -Raw -Encoding utf8) -replace "`r?`n", "`r`n"
Set-Content -LiteralPath (Join-Path $salida 'LICENCIAS.txt') -Value $texto -Encoding utf8

# NVIDIA end-user terms for the bundled NVIDIA DLLs: root of the package, next to LICENCIAS.txt.
if (-not (Test-Path -LiteralPath $eulaNvidia)) { Stop-Publicacion "Falta el archivo de términos de NVIDIA: '$eulaNvidia'." }
$textoEula = (Get-Content -LiteralPath $eulaNvidia -Raw -Encoding utf8) -replace "`r?`n", "`r`n"
Set-Content -LiteralPath (Join-Path $salida 'NVIDIA-EULA.txt') -Value $textoEula -Encoding utf8

# FRUC instructions: root of the package. They tell the user how to add the FRUC DLLs that this package leaves out.
if (-not (Test-Path -LiteralPath $frucSetup)) { Stop-Publicacion "Falta el archivo de instrucciones FRUC: '$frucSetup'." }
$textoFruc = (Get-Content -LiteralPath $frucSetup -Raw -Encoding utf8) -replace "`r?`n", "`r`n"
Set-Content -LiteralPath (Join-Path $salida 'FRUC-SETUP.txt') -Value $textoFruc -Encoding utf8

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

$requeridos = 'RtxEnhancer.exe', 'RtxEnhancer.dll', 'RtxEnhancer.runtimeconfig.json', 'rtxenh.dll', 'nvngx_vsr.dll',
              'onnxruntime.dll', 'DirectML.dll'
foreach ($f in $requeridos) {
    if (-not (Test-Path -LiteralPath (Join-Path $appDir $f))) { Stop-Publicacion "Falta app\$f en el paquete." }
}
foreach ($f in 'LICENCIAS.txt', 'NVIDIA-EULA.txt', 'FRUC-SETUP.txt') {
    if (-not (Test-Path -LiteralPath (Join-Path $salida $f))) { Stop-Publicacion "Falta $f en la raíz del paquete." }
}
# A self-contained publish would carry the runtime: this package must not.
if (Test-Path -LiteralPath (Join-Path $appDir 'coreclr.dll')) {
    Stop-Publicacion 'El paquete lleva .NET dentro (coreclr.dll): debía publicarse dependiente del sistema.'
}
if (Test-Path -LiteralPath (Join-Path $appDir 'ffmpeg')) {
    Stop-Publicacion 'El paquete lleva una carpeta ffmpeg: no debe incluirlo.'
}

# The worker mode of the application must run: exit code 0 expected.
$probe = Start-Process -FilePath $exe -ArgumentList 'fruc-worker', '--probe' -Wait -PassThru -NoNewWindow
if ($probe.ExitCode -ne 0) { Stop-Publicacion "app\RtxEnhancer.exe fruc-worker --probe devolvió $($probe.ExitCode)." }
Write-Host 'Comprobación fruc-worker --probe: correcta.'

# NVIDIA's Optical Flow licence does not allow shipping these: the probe used them, the package leaves them out. FRUC-SETUP.txt tells the user how to add them.
$frucDlls = 'NvOFFRUC.dll', 'cudart64_110.dll'
foreach ($f in $frucDlls) {
    Remove-Item -LiteralPath (Join-Path $appDir $f) -Force -ErrorAction SilentlyContinue
}
foreach ($f in $frucDlls) {
    $restos = @(Get-ChildItem -LiteralPath $salida -Recurse -File -Filter $f -ErrorAction SilentlyContinue)
    if ($restos.Count -gt 0) { Stop-Publicacion "El paquete no debe incluir $f." }
}

# The launcher must find .NET and the application. NO_START: it does everything but open the window.
$env:RTXENH_LAUNCHER_NO_START = '1'
try {
    $lanz = Start-Process -FilePath $lanzDestino -Wait -PassThru -NoNewWindow
} finally {
    Remove-Item Env:\RTXENH_LAUNCHER_NO_START -ErrorAction SilentlyContinue
}
if ($lanz.ExitCode -ne 0) { Stop-Publicacion "El lanzador devolvió $($lanz.ExitCode) (se esperaba 0)." }
Write-Host 'Comprobación del lanzador: correcta.'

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
Write-Host '.NET y ffmpeg: no incluidos (sistema o descarga en la primera ejecución)'
Write-Host "Generativo: $genEstado"
Write-Host "HDR: $hdrEstado"
Write-Host 'FRUC DLLs: no incluidas (ver FRUC-SETUP.txt)'
if ($avisos.Count -gt 0) {
    Write-Host 'Avisos:'
    $avisos | ForEach-Object { Write-Host "  - $_" -ForegroundColor Yellow }
} else {
    Write-Host 'Avisos: ninguno'
}
