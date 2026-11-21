# Time from starting the application to its window, and to the header showing the GPU as ready. Closes the window after.
param([string]$Exe)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
foreach ($run in 1..3) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process -FilePath $Exe -ArgumentList '--lang', 'es' -PassThru
    $window = $null; $ready = $null
    while ($sw.Elapsed.TotalSeconds -lt 30 -and -not $ready) {
        Start-Sleep -Milliseconds 50
        $p.Refresh()
        if ($p.HasExited) { break }
        if ($p.MainWindowHandle -eq 0) { continue }
        if (-not $window) { $window = $sw.Elapsed.TotalMilliseconds }
        $root = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
        $texts = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)))
        foreach ($t in $texts) { if ($t.Current.Name -match 'RTX.*VSR') { $ready = $sw.Elapsed.TotalMilliseconds; break } }
    }
    "run {0}: window at {1:0} ms, ready at {2:0} ms" -f $run, $window, $ready
    if (-not $p.HasExited) { $p.CloseMainWindow() | Out-Null; if (-not $p.WaitForExit(15000)) { $p.Kill() } }
    Start-Sleep -Milliseconds 500
}
