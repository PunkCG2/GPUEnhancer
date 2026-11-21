# run_tests.ps1 - launcher tests: the library tests (launcher_tests.exe) and exe-level checks of RtxEnhancer.exe.
#
# Needs the built outputs: build\Release\launcher_tests.exe and build\Release\launcher\RtxEnhancer.exe.
# No internet: a local HTTP server on 127.0.0.1 serves the fixtures. The launcher's download URLs are fixed in
# pinned.h, so the exe-level checks never reach the download path (a .NET copy is always present for them).
# Everything created is under a temp folder that is removed at the end; no process is left running.

$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$buildDir = Join-Path $repo 'build\Release'
$testExe = Join-Path $buildDir 'launcher_tests.exe'
$launcherExe = Join-Path $buildDir 'launcher\RtxEnhancer.exe'
foreach ($f in @($testExe, $launcherExe)) {
    if (-not (Test-Path -LiteralPath $f)) {
        [Console]::Error.WriteLine("Missing $f. Build the launcher projects first.")
        exit 1
    }
}

$runId = [guid]::NewGuid().ToString('N')
$tempRoot = [IO.Path]::GetTempPath()
$work = Join-Path $tempRoot ('rtxenh-launcher-tests-' + $runId)
$fixtures = Join-Path $work 'fixtures'
$enye = [string][char]0x00F1
$emoji = [char]::ConvertFromUtf32(0x1F600)

$exePass = 0
$exeFail = 0
$notTested = New-Object System.Collections.Generic.List[string]
$server = $null
$libOutput = ''
$exitCode = 1  # stays 1 if the script stops early

function Write-Line([string]$text) {
    [Console]::WriteLine($text)
}

function Add-Check([string]$name, [bool]$ok, [string]$detail) {
    if ($ok) { $script:exePass++; $line = "PASS $name" } else { $script:exeFail++; $line = "FAIL $name" }
    if ($detail) { $line += "  ($detail)" }
    Write-Line $line
}

function Add-NotTested([string]$name, [string]$reason) {
    $script:notTested.Add("NOT TESTED $name : $reason")
    Write-Line ("NOT TESTED $name : $reason")
}

# Runs a program without a shell and returns its exit code, output and run time.
function Invoke-Tool([string]$exe, [string[]]$arguments, [hashtable]$envVars, [int]$timeoutMs) {
    $psi = [System.Diagnostics.ProcessStartInfo]::new($exe)
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    foreach ($a in $arguments) { [void]$psi.ArgumentList.Add($a) }
    foreach ($k in $envVars.Keys) {
        if ($null -eq $envVars[$k]) { [void]$psi.Environment.Remove($k) } else { $psi.Environment[$k] = [string]$envVars[$k] }
    }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $p = [System.Diagnostics.Process]::Start($psi)
    $outTask = $p.StandardOutput.ReadToEndAsync()
    $errTask = $p.StandardError.ReadToEndAsync()
    $exited = $p.WaitForExit($timeoutMs)
    if (-not $exited) {
        $p.Kill($true)
        $p.WaitForExit() | Out-Null
    }
    $watch.Stop()
    [pscustomobject]@{
        ExitCode = $(if ($exited) { $p.ExitCode } else { -999 })
        Out = $outTask.Result
        Err = $errTask.Result
        Ms = $watch.ElapsedMilliseconds
    }
}

# Waits until the fake app has written its complete record (it ends with end=1). Returns the text or $null.
function Wait-Record([string]$path, [int]$ms) {
    $until = [DateTime]::UtcNow.AddMilliseconds($ms)
    while ([DateTime]::UtcNow -lt $until) {
        if (Test-Path -LiteralPath $path) {
            try {
                $text = [IO.File]::ReadAllText($path, [Text.Encoding]::Unicode)
                if ($text.Contains('end=1')) { return $text }
            } catch {
                # still being written
            }
        }
        Start-Sleep -Milliseconds 20
    }
    return $null
}

function Get-RecordValue([string]$text, [string]$key) {
    foreach ($line in ($text -split "`n")) {
        if ($line.StartsWith($key + '=')) { return $line.Substring($key.Length + 1) }
    }
    return $null
}

function Get-RecordArgs([string]$text) {
    $list = New-Object System.Collections.Generic.List[string]
    foreach ($line in ($text -split "`n")) {
        if ($line.StartsWith('arg=')) { $list.Add($line.Substring(4)) }
    }
    return , $list.ToArray()
}

function Test-SameArgs([string[]]$got, [string[]]$expected) {
    if ($got.Length -ne $expected.Length) { return $false }
    for ($i = 0; $i -lt $got.Length; $i++) {
        if ($got[$i] -cne $expected[$i]) { return $false }
    }
    return $true
}

function Test-SamePath([string]$a, [string]$b) {
    return [string]::Equals($a, $b, [StringComparison]::OrdinalIgnoreCase)
}

function New-FakeDotnet([string]$root) {
    $files = @(
        'dotnet.exe',
        'host\fxr\10.0.15\hostfxr.dll',
        'shared\Microsoft.NETCore.App\10.0.15\x.dll',
        'shared\Microsoft.WindowsDesktop.App\10.0.15\y.dll')
    foreach ($f in $files) {
        $p = Join-Path $root $f
        New-Item -ItemType Directory -Path (Split-Path -Parent $p) -Force | Out-Null
        New-Item -ItemType File -Path $p -Force | Out-Null
    }
}

# A launcher folder: RtxEnhancer.exe (the real launcher), app\RtxEnhancer.exe (this test program acting as the
# app, see launcher_tests.cpp), and optionally a dotnet folder beside the launcher.
function New-LauncherFolder([string]$folder, [bool]$withApp, [bool]$withBesideDotnet) {
    New-Item -ItemType Directory -Path $folder -Force | Out-Null
    Copy-Item -LiteralPath $launcherExe -Destination (Join-Path $folder 'RtxEnhancer.exe')
    if ($withApp) {
        $app = Join-Path $folder 'app'
        New-Item -ItemType Directory -Path $app -Force | Out-Null
        Copy-Item -LiteralPath $testExe -Destination (Join-Path $app 'RtxEnhancer.exe')
    }
    if ($withBesideDotnet) { New-FakeDotnet (Join-Path $folder 'dotnet') }
}

function New-TestZip([string]$path, $entries) {
    $fs = [IO.File]::Open($path, [IO.FileMode]::CreateNew)
    try {
        $zip = [IO.Compression.ZipArchive]::new($fs, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($e in $entries) {
                $entry = $zip.CreateEntry($e.Name)
                if ($e.Link) { $entry.ExternalAttributes = (0xA1FF -shl 16) }  # Unix symlink mode
                $bytes = [Text.Encoding]::UTF8.GetBytes([string]$e.Text)
                $s = $entry.Open()
                try {
                    if ($bytes.Length -gt 0) { $s.Write($bytes, 0, $bytes.Length) }
                } finally {
                    $s.Dispose()
                }
            }
        } finally {
            $zip.Dispose()
        }
    } finally {
        $fs.Dispose()
    }
}

function Get-Crc32([byte[]]$data) {
    # 64-bit arithmetic with decimal constants: every value stays within 32 bits, and PowerShell's
    # 0xFFFFFFFF literal would be read as -1.
    [long]$poly = 3988292384
    [long]$all = 4294967295
    [long]$crc = $all
    foreach ($b in $data) {
        $crc = $crc -bxor [long]$b
        for ($k = 0; $k -lt 8; $k++) {
            if ($crc -band 1) { $crc = ($crc -shr 1) -bxor $poly } else { $crc = $crc -shr 1 }
        }
    }
    return [uint32]($crc -bxor $all)
}

# Stored (uncompressed) ZIP with "version made by" = Unix, so that an entry's Unix mode (symbolic link) counts.
function New-RawUnixZip([string]$path, $entries) {
    $ms = New-Object IO.MemoryStream
    $bw = New-Object IO.BinaryWriter($ms)
    $central = New-Object IO.MemoryStream
    $cw = New-Object IO.BinaryWriter($central)
    $count = 0
    foreach ($e in $entries) {
        $nameBytes = [Text.Encoding]::UTF8.GetBytes([string]$e.Name)
        $data = [Text.Encoding]::UTF8.GetBytes([string]$e.Text)
        $crc = Get-Crc32 $data
        $offset = [uint32]$ms.Position
        $bw.Write([uint32]0x04034b50); $bw.Write([uint16]20); $bw.Write([uint16]0); $bw.Write([uint16]0)
        $bw.Write([uint16]0); $bw.Write([uint16]0x21)
        $bw.Write([uint32]$crc); $bw.Write([uint32]$data.Length); $bw.Write([uint32]$data.Length)
        $bw.Write([uint16]$nameBytes.Length); $bw.Write([uint16]0)
        $bw.Write($nameBytes); $bw.Write($data)
        # Unix mode in the high 16 bits: symlink 0120777 (2717843456), regular file 0100644 (2175143936).
        $mode = if ($e.Link) { [uint32]2717843456 } else { [uint32]2175143936 }
        $cw.Write([uint32]0x02014b50); $cw.Write([uint16]0x031E); $cw.Write([uint16]20); $cw.Write([uint16]0)
        $cw.Write([uint16]0); $cw.Write([uint16]0); $cw.Write([uint16]0x21)
        $cw.Write([uint32]$crc); $cw.Write([uint32]$data.Length); $cw.Write([uint32]$data.Length)
        $cw.Write([uint16]$nameBytes.Length); $cw.Write([uint16]0); $cw.Write([uint16]0)
        $cw.Write([uint16]0); $cw.Write([uint16]0); $cw.Write([uint32]$mode); $cw.Write($offset); $cw.Write($nameBytes)
        $count++
    }
    $cw.Flush()
    $cdBytes = $central.ToArray()
    $cdOffset = [uint32]$ms.Position
    $bw.Write($cdBytes)
    $bw.Write([uint32]0x06054b50); $bw.Write([uint16]0); $bw.Write([uint16]0)
    $bw.Write([uint16]$count); $bw.Write([uint16]$count)
    $bw.Write([uint32]$cdBytes.Length); $bw.Write([uint32]$cdOffset); $bw.Write([uint16]0)
    $bw.Flush()
    [IO.File]::WriteAllBytes($path, $ms.ToArray())
}

# Server body, run in a background runspace. Raw TCP so that a cut body, a stall and a wrong length can be sent.
$serverBody = @'
param($listener, $root, $state)
$ErrorActionPreference = 'Stop'

function Send-Head([System.IO.Stream]$stream, [int]$code, [string]$reason, [string[]]$headers) {
    $text = "HTTP/1.1 $code $reason`r`n"
    foreach ($h in $headers) { $text += "$h`r`n" }
    $text += "Connection: close`r`n`r`n"
    $bytes = [Text.Encoding]::ASCII.GetBytes($text)
    $stream.Write($bytes, 0, $bytes.Length)
    $stream.Flush()
}

function Send-Body([System.IO.Stream]$stream, [byte[]]$bytes) {
    if ($bytes.Length -gt 0) { $stream.Write($bytes, 0, $bytes.Length) }
    $stream.Flush()
}

while (-not $state.Stop) {
    if (-not $listener.Pending()) {
        Start-Sleep -Milliseconds 10
        continue
    }
    $client = $listener.AcceptTcpClient()
    try {
        $client.ReceiveTimeout = 20000
        $client.SendTimeout = 20000
        $stream = $client.GetStream()

        $head = [System.Collections.Generic.List[byte]]::new()
        $one = New-Object byte[] 1
        while ($head.Count -lt 16384) {
            if ($stream.Read($one, 0, 1) -eq 0) { break }
            $head.Add($one[0])
            $n = $head.Count
            if ($n -ge 4 -and $head[$n - 4] -eq 13 -and $head[$n - 3] -eq 10 -and $head[$n - 2] -eq 13 -and $head[$n - 1] -eq 10) { break }
        }
        $requestLine = ([Text.Encoding]::ASCII.GetString($head.ToArray()) -split "`r`n")[0]
        $path = ($requestLine -split ' ')[1]
        [void]$state.Log.Add($path)

        $parts = $path.TrimStart('/') -split '/', 2
        $kind = $parts[0]
        $name = if ($parts.Length -gt 1) { $parts[1] } else { '' }
        $file = Join-Path $root $name

        switch ($kind) {
            'ok' {
                $b = [IO.File]::ReadAllBytes($file)
                Send-Head $stream 200 'OK' @("Content-Length: $($b.Length)")
                Send-Body $stream $b
            }
            'cut' {
                # Announces the full length, sends half, then closes.
                $b = [IO.File]::ReadAllBytes($file)
                Send-Head $stream 200 'OK' @("Content-Length: $($b.Length)")
                Send-Body $stream ([byte[]]($b[0..([int][Math]::Floor($b.Length / 2) - 1)]))
            }
            'long' {
                # No Content-Length: the body is one byte longer than the file, read until close.
                $b = [IO.File]::ReadAllBytes($file)
                Send-Head $stream 200 'OK' @()
                Send-Body $stream ([byte[]]($b + [byte]65))
            }
            'long-cl' {
                # Content-Length one byte too large, body of that length.
                $b = [IO.File]::ReadAllBytes($file)
                Send-Head $stream 200 'OK' @("Content-Length: $($b.Length + 1)")
                Send-Body $stream ([byte[]]($b + [byte]65))
            }
            'stall' {
                # Headers and no body; waits until the client gives up (or 30 s).
                $b = [IO.File]::ReadAllBytes($file)
                Send-Head $stream 200 'OK' @("Content-Length: $($b.Length)")
                $until = (Get-Date).AddSeconds(30)
                while (-not $state.Stop -and (Get-Date) -lt $until) {
                    if ($client.Client.Poll(100000, [System.Net.Sockets.SelectMode]::SelectRead) -and $client.Client.Available -eq 0) { break }
                }
            }
            'notfound' {
                Send-Head $stream 404 'Not Found' @('Content-Length: 4')
                Send-Body $stream ([Text.Encoding]::ASCII.GetBytes('nope'))
            }
            'error' {
                Send-Head $stream 500 'Internal Server Error' @('Content-Length: 4')
                Send-Body $stream ([Text.Encoding]::ASCII.GetBytes('oops'))
            }
            'redir-local' {
                Send-Head $stream 302 'Found' @("Location: $($state.Base)/ok/$name")
            }
            'redir-remote' {
                Send-Head $stream 302 'Found' @("Location: http://example.invalid/$name")
            }
            default {
                Send-Head $stream 404 'Not Found' @('Content-Length: 0')
            }
        }
    } catch {
        [void]$state.Errors.Add($_.Exception.Message)
    } finally {
        $client.Close()
    }
}
'@

try {
    New-Item -ItemType Directory -Path $work -Force | Out-Null
    New-Item -ItemType Directory -Path $fixtures -Force | Out-Null
    Add-Type -AssemblyName System.IO.Compression

    # Fixtures: a fake .NET layout split in two archives, as the real runtime archives are.
    New-TestZip (Join-Path $fixtures 'runtime.zip') @(
        @{ Name = 'dotnet.exe'; Text = '' },
        @{ Name = 'host/fxr/10.0.15/hostfxr.dll'; Text = '' },
        @{ Name = 'shared/Microsoft.NETCore.App/10.0.15/x.dll'; Text = '' })
    New-TestZip (Join-Path $fixtures 'desktop.zip') @(
        @{ Name = 'shared/Microsoft.WindowsDesktop.App/10.0.15/y.dll'; Text = '' })

    # Hostile archive: parent escape, drive path, absolute path, a symbolic link and a file through it.
    $drive = [IO.Path]::GetPathRoot($work)
    New-TestZip (Join-Path $fixtures 'hostile.zip') @(
        @{ Name = "..\rtxenh_escape_$runId.txt"; Text = 'escape' },
        @{ Name = "$($drive)rtxenh_drive_$runId.txt"; Text = 'drive' },
        @{ Name = "\rtxenh_abs_$runId.txt"; Text = 'absolute' },
        @{ Name = 'lnk'; Text = '..'; Link = $true },
        @{ Name = "lnk/rtxenh_link_$runId.txt"; Text = 'link' },
        @{ Name = 'ok.txt'; Text = 'ok' })

    # Link only, with no ".." in any name: passes the listing check, so tar.exe or the link check must stop it.
    # Written by hand: ZipArchive records Windows as the creator, and tar then ignores the Unix link mode.
    New-RawUnixZip (Join-Path $fixtures 'link.zip') @(
        @{ Name = 'lnk'; Text = '..'; Link = $true },
        @{ Name = "lnk/rtxenh_link_$runId.txt"; Text = 'link' })

    # Local server on 127.0.0.1, port chosen by the OS.
    $state = [hashtable]::Synchronized(@{
        Stop = $false
        Base = ''
        Log = [System.Collections.ArrayList]::Synchronized([System.Collections.ArrayList]::new())
        Errors = [System.Collections.ArrayList]::Synchronized([System.Collections.ArrayList]::new())
    })
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $port = $listener.LocalEndpoint.Port
    $state.Base = "http://127.0.0.1:$port"
    $rs = [runspacefactory]::CreateRunspace()
    $rs.Open()
    $ps = [powershell]::Create()
    $ps.Runspace = $rs
    [void]$ps.AddScript($serverBody).AddArgument($listener).AddArgument($fixtures).AddArgument($state)
    $serverHandle = $ps.BeginInvoke()

    # A port with nothing listening, for the "no server" test.
    $probe = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $probe.Start()
    $deadPort = $probe.LocalEndpoint.Port
    $probe.Stop()

    # ---- library tests -------------------------------------------------------------------------------
    $lib = Invoke-Tool $testExe @('--server', $state.Base, '--work', $work, '--id', $runId, '--dead', "$deadPort") @{} 900000
    $libOutput = $lib.Out
    foreach ($line in ($lib.Out -split "\r?\n")) {
        if ($line.Length -gt 0) { Write-Line $line }
    }
    if ($lib.Err.Trim().Length -gt 0) { Write-Line ('stderr of launcher_tests.exe: ' + $lib.Err.Trim()) }
    $libExit = $lib.ExitCode

    # ---- exe-level checks ----------------------------------------------------------------------------
    $sysRoot = Join-Path $work 'sysdotnet'
    New-FakeDotnet $sysRoot
    $argsE1 = @('--alpha', 'two words', 'say "hi"', 'C:\dir\', "$enye $emoji", '')

    # E1: .NET present in the system (DOTNET_ROOT): the app starts with the arguments, no download, within 200 ms.
    $L1 = Join-Path $work 'exe1'
    New-LauncherFolder $L1 $true $false
    $rec1 = Join-Path $work 'rec-e1.txt'
    $r1 = Invoke-Tool (Join-Path $L1 'RtxEnhancer.exe') $argsE1 @{
        DOTNET_ROOT = $sysRoot
        RTXENH_LAUNCHER_FORCE_PRIVATE = $null
        RTXENH_LAUNCHER_NO_START = $null
        RTXENH_TEST_RECORD = $rec1
    } 60000
    $text1 = Wait-Record $rec1 5000
    $ok1 = $false
    $detail1 = "exit $($r1.ExitCode)"
    if ($text1) {
        $got = Get-RecordArgs $text1
        $ok1 = ($r1.ExitCode -eq 0) -and (Test-SameArgs $got $argsE1) -and
               (Test-SamePath (Get-RecordValue $text1 'dotnet_root') $sysRoot)
        $detail1 += ", args " + $(if (Test-SameArgs $got $argsE1) { 'ok' } else { 'differ' })
        $detail1 += ", DOTNET_ROOT " + (Get-RecordValue $text1 'dotnet_root')
    } else {
        $detail1 += ', no record'
    }
    Add-Check 'exe_present_starts_app_with_arguments' $ok1 $detail1
    Add-Check 'exe_present_launcher_under_200ms' ($r1.ExitCode -eq 0 -and $r1.Ms -lt 200) "$($r1.Ms) ms"

    # E2: RTXENH_LAUNCHER_FORCE_PRIVATE=1 skips the system .NET and uses the copy beside the launcher.
    $L2 = Join-Path $work 'exe2'
    New-LauncherFolder $L2 $true $true
    $rec2 = Join-Path $work 'rec-e2.txt'
    $r2 = Invoke-Tool (Join-Path $L2 'RtxEnhancer.exe') @('--forced') @{
        DOTNET_ROOT = $sysRoot
        RTXENH_LAUNCHER_FORCE_PRIVATE = '1'
        RTXENH_LAUNCHER_NO_START = $null
        RTXENH_TEST_RECORD = $rec2
    } 60000
    $text2 = Wait-Record $rec2 5000
    $root2 = if ($text2) { Get-RecordValue $text2 'dotnet_root' } else { $null }
    Add-Check 'exe_force_private_uses_beside_copy' ($r2.ExitCode -eq 0 -and $root2 -and (Test-SamePath $root2 (Join-Path $L2 'dotnet'))) "exit $($r2.ExitCode), DOTNET_ROOT $root2"

    # E3: RTXENH_LAUNCHER_NO_START=1 does everything but start the app.
    $L3 = Join-Path $work 'exe3'
    New-LauncherFolder $L3 $true $false
    $rec3 = Join-Path $work 'rec-e3.txt'
    $r3 = Invoke-Tool (Join-Path $L3 'RtxEnhancer.exe') @('--nostart') @{
        DOTNET_ROOT = $sysRoot
        RTXENH_LAUNCHER_FORCE_PRIVATE = $null
        RTXENH_LAUNCHER_NO_START = '1'
        RTXENH_TEST_RECORD = $rec3
    } 60000
    Start-Sleep -Milliseconds 1000
    Add-Check 'exe_no_start_exit0_without_app' ($r3.ExitCode -eq 0 -and -not (Test-Path -LiteralPath $rec3)) "exit $($r3.ExitCode)"

    # E4: app\RtxEnhancer.exe missing: exit 3 and a message on the error output.
    $L4 = Join-Path $work 'exe4'
    New-LauncherFolder $L4 $false $false
    $r4 = Invoke-Tool (Join-Path $L4 'RtxEnhancer.exe') @() @{ DOTNET_ROOT = $sysRoot } 60000
    Add-Check 'exe_app_missing_exit3_with_message' ($r4.ExitCode -eq 3 -and $r4.Err -match 'RtxEnhancer\.exe') "exit $($r4.ExitCode)"

    # E5: launcher folder with spaces, a non-ASCII letter, an emoji and a path beyond 260 characters.
    $L5 = Join-Path $work "ex5 $enye carpeta $emoji"
    for ($i = 0; $i -lt 6; $i++) { $L5 = Join-Path $L5 'd_long_segment_0123456789abcdefghij' }
    New-LauncherFolder $L5 $true $true
    $rec5 = Join-Path $work 'rec-e5.txt'
    # .NET's Process.Start does not accept a plain path beyond MAX_PATH, so the \\?\ form is used to start it.
    $exe5 = '\\?\' + (Join-Path $L5 'RtxEnhancer.exe')
    try {
        $r5 = Invoke-Tool $exe5 $argsE1 @{
            DOTNET_ROOT = $sysRoot
            RTXENH_LAUNCHER_FORCE_PRIVATE = '1'
            RTXENH_LAUNCHER_NO_START = $null
            RTXENH_TEST_RECORD = $rec5
        } 60000
        $text5 = Wait-Record $rec5 5000
        $ok5 = $false
        if ($text5) {
            $ok5 = ($r5.ExitCode -eq 0) -and (Test-SameArgs (Get-RecordArgs $text5) $argsE1) -and
                   (Test-SamePath (Get-RecordValue $text5 'dotnet_root') (Join-Path $L5 'dotnet'))
        }
        Add-Check 'exe_long_unicode_folder_starts_app' $ok5 "path length $($L5.Length), exit $($r5.ExitCode)"
    } catch {
        Add-NotTested 'exe_long_unicode_folder_starts_app' ("cannot start the launcher from this path with .NET Process.Start: " + $_.Exception.Message.Split("`n")[0])
    }

    # E6: 50 consecutive runs with .NET present: every run succeeds and no process is left behind.
    $runsOk = 0
    $rec6 = Join-Path $work 'rec-e6.txt'
    for ($i = 1; $i -le 50; $i++) {
        Remove-Item -LiteralPath $rec6 -ErrorAction SilentlyContinue
        $r6 = Invoke-Tool (Join-Path $L1 'RtxEnhancer.exe') @('--loop', "$i") @{
            DOTNET_ROOT = $sysRoot
            RTXENH_LAUNCHER_FORCE_PRIVATE = $null
            RTXENH_LAUNCHER_NO_START = $null
            RTXENH_TEST_RECORD = $rec6
        } 60000
        if ($r6.ExitCode -eq 0 -and (Wait-Record $rec6 5000)) { $runsOk++ }
    }
    Add-Check 'exe_fifty_runs_all_succeed' ($runsOk -eq 50) "$runsOk of 50"
    Start-Sleep -Milliseconds 500
    $left = @(Get-Process -ErrorAction SilentlyContinue | Where-Object {
        try { $_.Path -and $_.Path.StartsWith($work, [StringComparison]::OrdinalIgnoreCase) } catch { $false }
    })
    Add-Check 'exe_fifty_runs_no_process_left' ($left.Count -eq 0) "$($left.Count) left"

    # E7: static imports. WinHTTP and BCrypt are delay-loaded, so they are not loaded from the launcher's folder.
    $dumpbin = Get-ChildItem -Path 'C:\Program Files\Microsoft Visual Studio\18\Community\VC\Tools\MSVC\*\bin\Hostx64\x64\dumpbin.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($dumpbin) {
        $d = Invoke-Tool $dumpbin.FullName @('/nologo', '/dependents', $launcherExe) @{} 60000
        # Only the section of normal (static) dependencies; the delay-load section lists WinHTTP and BCrypt.
        $imports = ($d.Out -split '(?i)Image has the following delay load dependencies')[0]
        $staticOk = ($imports -match '(?i)kernel32\.dll') -and ($imports -notmatch '(?i)winhttp\.dll') -and ($imports -notmatch '(?i)bcrypt\.dll')
        Add-Check 'exe_static_imports_no_winhttp_or_bcrypt' $staticOk 'dumpbin /dependents'
    } else {
        Add-NotTested 'exe_static_imports' 'dumpbin.exe not found under the Visual Studio 18 install'
    }

    Add-NotTested 'exe_download_path' 'the download URLs are fixed in pinned.h; the library tests cover the same code with a local server'
    Add-NotTested 'exe_dll_planting_at_run_time' 'a planted DLL is only loaded at start-up when imported statically; the import check above covers it, a run-time test would need a valid DLL built by a second project'
    Add-NotTested 'exe_no_window_when_present' 'the window is created only after LocateDotnet fails; not measured on screen'

    # Library result counts.
    $libPass = @([regex]::Matches($libOutput, '(?m)^PASS ')).Count
    $libFail = @([regex]::Matches($libOutput, '(?m)^FAIL ')).Count

    Write-Line ''
    Write-Line "Library tests: $libPass passed, $libFail failed (exit $libExit)"
    Write-Line "Exe-level checks: $exePass passed, $exeFail failed"
    Write-Line "Not tested: $($notTested.Count)"
    $totalFail = $libFail + $exeFail
    Write-Line ("TOTAL: {0} de {1} pruebas fallidas" -f $totalFail, ($libPass + $libFail + $exePass + $exeFail))
    $exitCode = $totalFail
} finally {
    # Stop the server first, then any process started from the work folder, then the folder itself.
    if ($state) { $state.Stop = $true }
    if ($serverHandle) { [void]$serverHandle.AsyncWaitHandle.WaitOne(5000) }
    if ($listener) { try { $listener.Stop() } catch { } }
    if ($ps) { try { $ps.Dispose() } catch { } }
    if ($rs) { try { $rs.Dispose() } catch { } }
    if ($state -and $state.Errors.Count -gt 0) { Write-Line ('server errors (informational): ' + $state.Errors.Count) }

    Get-Process -ErrorAction SilentlyContinue | Where-Object {
        try { $_.Path -and $_.Path.StartsWith($work, [StringComparison]::OrdinalIgnoreCase) } catch { $false }
    } | ForEach-Object { try { $_.Kill($true) } catch { } }

    if ($work.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $work)) {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}

exit $exitCode
