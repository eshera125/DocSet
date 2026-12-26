param([Parameter(Mandatory)][string]$Executable,
      [Parameter(Mandatory)][string]$Workspace,
      [Parameter(Mandatory)][string]$Report)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$exe = (Resolve-Path -LiteralPath $Executable).Path
$area = (Resolve-Path -LiteralPath $Workspace).Path
$document = Get-ChildItem -LiteralPath (Join-Path $area 'Previous workspace/generated/acts') -Recurse -File -Filter '*.docx' | Select-Object -First 1
if (!$document) { throw 'The previous kit is missing.' }
$before = (Get-FileHash -LiteralPath $document.FullName).Hash
$dll = Join-Path (Split-Path -Parent $exe) 'DocSet.Desktop.dll'
$version = (Get-Item -LiteralPath $dll).VersionInfo.ProductVersion
$env:DOCSET_AI_PROFILE_DIR = Join-Path $area 'offline-ai'
$process = Start-Process -FilePath $exe -ArgumentList ('--workspace "{0}"' -f $area) -WindowStyle Hidden -PassThru

function Wait-For([string]$Label, [scriptblock]$Condition) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalSeconds -lt 30) {
        if ($process.HasExited) { throw "Previous Release exited $($process.ExitCode) before $Label." }
        $value = & $Condition
        if ($value) { return $value }
        Start-Sleep -Milliseconds 100
    }
    throw "Timeout: $Label"
}

function AutomationCondition($Property, $Value) {
    [System.Windows.Automation.PropertyCondition]::new($Property, $Value)
}

try {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $children = [System.Windows.Automation.TreeScope]::Children
    $descendants = [System.Windows.Automation.TreeScope]::Descendants
    $main = Wait-For 'previous Release window' {
        $root.FindAll($children, (AutomationCondition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty) $process.Id)) |
            Where-Object { $_.Current.ClassName -eq 'Window' -and $_.Current.Name -eq 'DocSet' } |
            Select-Object -First 1
    }
    $button = Wait-For 'synthetic object in previous Release' {
        $main.FindAll($descendants, (AutomationCondition ([System.Windows.Automation.AutomationElement]::NameProperty) 'Previous workspace')) |
            Where-Object { $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button } |
            Select-Object -First 1
    }
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $null = Wait-For 'saved work name in previous Release' {
        $main.FindFirst($descendants, (AutomationCondition ([System.Windows.Automation.AutomationElement]::NameProperty) 'Previous installation'))
    }
    $main.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    if (!$process.WaitForExit(15000) -or $process.ExitCode -ne 0) { throw 'Previous Release failed to close normally.' }
    if ((Get-FileHash -LiteralPath $document.FullName).Hash -ne $before) { throw 'The previous kit hash changed.' }
    @("PASS previous Release $version", "PID $($process.Id)", "Workspace $area", "Kit SHA-256 $before") |
        Tee-Object -FilePath $Report
} finally {
    if (!$process.HasExited) {
        $process.Kill()
        $null = $process.WaitForExit(10000)
    }
    $process.Dispose()
}
