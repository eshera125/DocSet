param(
    [string]$Output = ('artifacts/phase-f/review-' + (Get-Date -Format 'yyyyMMdd-HHmmss')),
    [string]$Executable,
    [switch]$MeasureTable,
    [ValidateSet(100, 1000, 10000)][int]$Rows = 10000,
    [string]$Workspace
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$exe = if ($Executable) { [IO.Path]::GetFullPath($Executable, $repo) } else {
    Join-Path $repo 'src/DocSet.Desktop/bin/Release/net10.0-windows/DocSet.Desktop.exe'
}
if (-not (Test-Path -LiteralPath $exe)) {
    throw 'Сначала выполните dotnet build DocSet.sln -c Release --no-restore.'
}
$artifactDir = [IO.Path]::GetFullPath($Output, $repo)
New-Item -ItemType Directory -Path $artifactDir -Force | Out-Null
$testWorkspace = Join-Path $artifactDir ('workspace-' + [guid]::NewGuid().ToString('N'))
$report = Join-Path $artifactDir 'review.md'
$appArgs = @('--slice-bench', '--phase', 'ui-review', '--workspace', ('"{0}"' -f $testWorkspace), '--out', ('"{0}"' -f $report))
if ($MeasureTable) {
    $report = Join-Path $artifactDir "bench-$Rows.md"
    $appArgs = @('--bench', '--rows', "$Rows", '--measure-table', '--out', ('"{0}"' -f $report))
} elseif ($Workspace) {
    $testWorkspace = (Resolve-Path -LiteralPath $Workspace).Path
    $report = Join-Path $artifactDir "workspace-$Rows.md"
    $appArgs = @('--slice-bench', '--phase', 'foundation-g', '--workspace', ('"{0}"' -f $testWorkspace), '--out', ('"{0}"' -f $report))
}
$process = Start-Process -FilePath $exe -ArgumentList $appArgs -WindowStyle Hidden -PassThru -Environment @{
    DOCSET_AI_PROFILE_DIR = Join-Path $testWorkspace 'offline-ai'
}
$timeoutSeconds = if ($MeasureTable -or $Workspace) { 120 } else { 180 }
try {
    if (-not $process.WaitForExit($timeoutSeconds * 1000)) {
        throw "Проверка превысила $timeoutSeconds секунд. PID $($process.Id). Артефакты в $artifactDir."
    }
    if (!(Test-Path -LiteralPath $report -PathType Leaf)) {
        throw "Отчёт не создан. PID $($process.Id), код $($process.ExitCode). Артефакты в $artifactDir."
    }
    Get-Content -LiteralPath $report -Encoding UTF8
    exit $process.ExitCode
} finally {
    if (!$process.HasExited) {
        $process.Kill($true)
        if (!$process.WaitForExit(10000)) { throw "Не удалось завершить тестовый PID $($process.Id)." }
    }
    $process.Dispose()
}
